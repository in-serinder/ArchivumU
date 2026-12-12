using System.IO.Ports;

namespace ArchivumU_v2.Services;

/// <summary>
/// 串口热插拔监听 + 设备握手。
///
/// Windows 下 System.IO.Ports 没有设备变更事件，这里用 1.5 秒轮询端口列表：
///  * 出现新端口 → 后台握手（AT+VERSION + AT+INFO），确认是 ArchivumU 才上报；
///  * 端口消失 → 上报断开；
///  * 探测失败 → 12 秒后再试（设备可能正在重启 / 被 STC-ISP 占用）。
/// 轮询开销极小（GetPortNames 读注册表），且全程异步，不阻塞 UI。
/// </summary>
public sealed class DeviceMonitor : IDisposable
{
    private readonly ConfigStore _store;
    private readonly Dictionary<string, DeviceSession> _sessions = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _probing = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTime> _retryAfter = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();

    private System.Threading.Timer? _timer;
    private int _scanning;
    private bool _disposed;

    /// <summary>握手成功：新设备接入。</summary>
    public event Action<DeviceSession>? DeviceConnected;
    /// <summary>设备断开（拔线 / 端口消失 / 手工断开）。</summary>
    public event Action<DeviceSession, string>? DeviceDisconnected;
    /// <summary>握手失败（非 ArchivumU 设备 / 端口被占用）。</summary>
    public event Action<string, string>? ProbeFailed;

    public DeviceMonitor(ConfigStore store) => _store = store;

    public bool AutoConnect { get; set; } = true;

    public IReadOnlyCollection<DeviceSession> Sessions
    {
        get { lock (_gate) return _sessions.Values.ToList(); }
    }

    public DeviceSession? Find(string port)
    {
        lock (_gate) return _sessions.TryGetValue(port, out var s) ? s : null;
    }

    public static string[] ListPorts() => SerialPort.GetPortNames().OrderBy(p => p).ToArray();

    public void Start()
    {
        if (_timer != null) return;
        _timer = new System.Threading.Timer(_ => _ = ScanAsync(), null, 300, 1500);
    }

    public void Stop()
    {
        _timer?.Dispose();
        _timer = null;
    }

    /// <summary>手工触发一次扫描（用户点「刷新」时）。</summary>
    public Task ScanNowAsync() => ScanAsync();

    private Task ScanAsync()
    {
        if (_disposed) return Task.CompletedTask;
        if (Interlocked.Exchange(ref _scanning, 1) == 1) return Task.CompletedTask;
        try
        {
            var ports = ListPorts();

            // 1) 端口消失 → 断开
            List<DeviceSession> gone;
            lock (_gate)
            {
                gone = _sessions.Where(kv => !ports.Contains(kv.Key, StringComparer.OrdinalIgnoreCase))
                                .Select(kv => kv.Value).ToList();
            }
            foreach (var session in gone)
            {
                lock (_gate) _sessions.Remove(session.PortName);
                session.Dispose();
                DeviceDisconnected?.Invoke(session, "设备已拔出");
            }

            // 2) 新端口 → 握手
            if (!AutoConnect) return Task.CompletedTask;
            foreach (var port in ports)
            {
                lock (_gate)
                {
                    if (_sessions.ContainsKey(port) || _probing.Contains(port)) continue;
                    if (_retryAfter.TryGetValue(port, out var until) && until > DateTime.UtcNow) continue;
                }

                _ = ProbeAsync(port);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[DeviceMonitor] 扫描异常: {ex.Message}");
        }
        finally
        {
            Interlocked.Exchange(ref _scanning, 0);
        }
        return Task.CompletedTask;
    }

    private async Task ProbeAsync(string port)
    {
        lock (_gate)
        {
            if (_probing.Contains(port)) return;
            _probing.Add(port);
        }

        DeviceSession? session = null;
        try
        {
            session = await DeviceSession.HandshakeAsync(port).ConfigureAwait(false);

            // 期间用户可能已手工连上同一端口
            lock (_gate)
            {
                if (_sessions.ContainsKey(port))
                {
                    session.Dispose();
                    return;
                }
                _sessions[port] = session;
            }
            _retryAfter.Remove(port);

            // 记住这台设备（端口 + 名字），下次开机列表里能显示历史。
            // ★ 必须保留旧的 ObfuscatedPassword：自动发现每次都会重写记录，
            //   若不带原密码，就会把用户「记住的设备密码」抹掉，
            //   表现为每次插拔都要重新输一次密码。
            var info = session.Info;
            var existing = _store.Find(port);
            _store.Upsert(new DeviceRecord
            {
                Port = port,
                Name = info?.Name ?? "",
                Firmware = info?.Firmware ?? "",
                Encryption = info?.Encryption ?? "NON",
                PasswordEnabled = info?.PasswordEnabled ?? false,
                LastSeen = DateTime.Now.ToString("s"),
                ObfuscatedPassword = existing?.ObfuscatedPassword
            });

            DeviceConnected?.Invoke(session);
        }
        catch (Exception ex)
        {
            session?.Dispose();
            _retryAfter[port] = DateTime.UtcNow.AddSeconds(12);
            ProbeFailed?.Invoke(port, ex.Message);
        }
        finally
        {
            lock (_gate) _probing.Remove(port);
        }
    }

    /// <summary>把外部手工建立的会话纳入监听（避免同一端口被重复探测）。</summary>
    public void Adopt(DeviceSession session)
    {
        lock (_gate)
        {
            if (_sessions.ContainsKey(session.PortName))
            {
                session.Dispose();
                return;
            }
            _sessions[session.PortName] = session;
            _retryAfter.Remove(session.PortName);
        }
    }

    /// <summary>人工断开并让该端口 10 秒内不再被自动重连。</summary>
    public void Drop(string port, string reason, bool suppressReconnect = true)
    {
        DeviceSession? session;
        lock (_gate)
        {
            if (!_sessions.TryGetValue(port, out session)) return;
            _sessions.Remove(port);
            if (suppressReconnect) _retryAfter[port] = DateTime.UtcNow.AddSeconds(10);
        }
        session.Dispose();
        DeviceDisconnected?.Invoke(session, reason);
    }

    public void Dispose()
    {
        _disposed = true;
        Stop();
        List<DeviceSession> all;
        lock (_gate)
        {
            all = _sessions.Values.ToList();
            _sessions.Clear();
        }
        foreach (var s in all) s.Dispose();
    }
}
