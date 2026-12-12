using System;
using System.Collections.Generic;
using System.IO.Ports;
using System.Text;
using ArchivumU_v2.Models;
using ProtocolUtil = ArchivumU_v2.Services.Protocol;

namespace ArchivumU_v2.Services;

/// <summary>
/// 一条已打开的串口会话。所有命令串行执行（<see cref="SemaphoreSlim"/>），
/// 避免 V1 那种「回包被下一条命令读走」的错位。
///
/// 收包策略（V1 踩过三个坑，这里一次性解决）：
///  1. 波特率固定 115200 8N1（固件 <c>Uart1_Init</c>）；V1 曾写成 9600，收到全是乱码；
///  2. 必须等到「完整协议终止行」才算收完，不能收到半行就返回；
///  3. 绝不 <c>DiscardInBuffer</c> 后就当没收到——发命令前清一次，之后只累加。
/// </summary>
public sealed class DeviceSession : IDeviceLink, IDisposable
{
    public const int BaudRate = 115200;

    private readonly SerialPort _port;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private bool _disposed;
    private byte _seq;

    public string PortName { get; }
    public bool IsOpen => !_disposed && _port.IsOpen;

    /// <summary>是否已通过密码验证（设备未启用密码时天然为 true）。</summary>
    public bool IsAuthorized { get; set; }

    /// <summary>最近一次 AT+INFO 的结果。</summary>
    public DeviceInfo? Info { get; set; }

    /// <summary>是否使用 P2.0 二进制帧（固件 V2）。</summary>
    public bool IsBinary => Protocol is ProtocolV2;

    /// <summary>
    /// 用户输入的设备密码，**只保存在内存里**，用于上位机侧加解密。
    /// 绝不写入磁盘（磁盘只存可选「记住密码」的混淆串，与这里无关）。
    /// </summary>
    public string? Password { get; set; }

    /// <summary>设备配置区的 16 字节盐（由 INIT 写入，CONFIG_GET 读回）。</summary>
    public byte[]? Salt { get; set; }

    /// <summary>设备级加密算法（来自 INFO 的 enc 字段）。</summary>
    public LowCipher EncAlgo { get; set; }

    /// <summary>协议版本（AT+VERSION 的第二段，例如 P1.0）。</summary>
    public string ProtocolVersion { get; private set; } = "P1.0";

    public IDeviceProtocol Protocol { get; private set; } = ProtocolRegistry.Current;

    public DeviceSession(string portName)
    {
        PortName = portName;
        _port = new SerialPort(portName, BaudRate, Parity.None, 8, StopBits.One)
        {
            ReadTimeout = 25,
            WriteTimeout = 1000,
            Handshake = Handshake.None,
            DtrEnable = false,
            RtsEnable = false,
            Encoding = Encoding.UTF8
        };
        _port.Open();
        _port.DiscardInBuffer();
        _port.DiscardOutBuffer();
    }

    /// <summary>打开并握手：确认是 ArchivumU 设备，返回会话；不是则抛异常。</summary>
    public static async Task<DeviceSession> HandshakeAsync(string portName, CancellationToken ct = default)
    {
        var session = new DeviceSession(portName);
        try
        {
            var ver = await session.SendAsync("AT+VERSION", 1500, ct).ConfigureAwait(false);
            var vline = ProtocolUtil.PickLine(ver, "VERSION+");
            if (vline != null)
            {
                var parts = vline.Split('+');
                if (parts.Length > 2) session.ProtocolVersion = parts[2];
                session.Protocol = ProtocolRegistry.Resolve(session.ProtocolVersion);
            }

            DeviceInfo? parsed;

            if (session.IsBinary)
            {
                // 固件 V2：文本 VERSION 只用来确认身份，真正的设备信息走二进制 INFO。
                parsed = await BinaryApi.ReadInfoAsync(session, ct).ConfigureAwait(false);
                if (parsed == null)
                {
                    var pong = await session.SendFrameAsync(P2Frame.CmdPing, null, 1500, ct)
                                              .ConfigureAwait(false);
                    if (pong.Status != P2Status.Ok)
                        throw new IOException("不是 ArchivumU 设备（VERSION 有应答但 PING 失败）");
                }
            }
            else
            {
                var info = await session.SendAsync(session.Protocol.BuildInfo(), 3000, ct).ConfigureAwait(false);
                parsed = session.Protocol.ParseInfo(info);
                if (parsed == null)
                {
                    var echo = await session.SendAsync("AT+ECHO", 1200, ct).ConfigureAwait(false);
                    if (ProtocolUtil.PickLine(echo, "RESULT+") == null)
                        throw new IOException("不是 ArchivumU 设备（AT+VERSION / AT+ECHO 均无有效应答）");
                }
            }

            session.Info = parsed;
            session.IsAuthorized = parsed == null || !parsed.PasswordEnabled;
            session.EncAlgo = parsed == null ? LowCipher.None : LowCrypto.Parse(parsed.Encryption);

            // 启用加密的设备需要盐才能解密：握手后补读一次配置区。
            if (session.IsBinary && session.EncAlgo != LowCipher.None)
            {
                var conf = await BinaryApi.ReadConfigAsync(session, ct).ConfigureAwait(false);
                if (conf != null) session.Salt = conf.Value.Salt;
            }

            return session;
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    public async Task<string> SendAsync(string command, int timeoutMs = 4000, CancellationToken ct = default)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(DeviceSession));
        if (!_port.IsOpen) throw new IOException($"串口 {PortName} 已关闭");

        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            try { _port.DiscardInBuffer(); } catch { /* 设备正在写，忽略 */ }

            _port.Write(command + "\r\n");

            var bytes = new StringBuilder();
            var started = Environment.TickCount64;
            var lastRx = started;

            while (true)
            {
                var now = Environment.TickCount64;
                int available;
                try { available = _port.BytesToRead; }
                catch (InvalidOperationException) { break; }

                if (available > 0)
                {
                    var buf = new byte[available];
                    int read;
                    try { read = _port.Read(buf, 0, available); }
                    catch (TimeoutException) { read = 0; }
                    if (read > 0)
                    {
                        bytes.Append(Encoding.UTF8.GetString(buf, 0, read));
                        lastRx = now;
                    }
                    continue;
                }

                var text = bytes.ToString();
                if (text.Length > 0)
                {
                    if (HasCompleteTerminal(text) && now - lastRx >= 90) break;
                    // 收到了东西但迟迟没有完整终止行：再等 800ms 就收工，交给上层判定失败
                    if (now - lastRx >= 800) break;
                }
                if (now - started >= timeoutMs) break;

                await Task.Delay(10, ct).ConfigureAwait(false);
            }

            return ProtocolUtil.Extract(bytes.ToString());
        }
        finally
        {
            _lock.Release();
        }
    }

    // ------------------------------------------------------------ 二进制帧（P2.0）
    /// <summary>
    /// 发一条二进制命令并等一帧应答。与文本通道共用同一把锁，
    /// 所以「文本握手 + 后续全二进制」也不会互相打断。
    ///
    /// 超时不抛异常，而是返回 <see cref="P2Status.Timeout"/> 的应答，
    /// 让上层统一按状态码处理（避免满屏 try/catch）。
    /// </summary>
    public async Task<FrameReply> SendFrameAsync(byte cmd, byte[]? payload = null,
        int timeoutMs = 4000, CancellationToken ct = default)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(DeviceSession));
        if (!_port.IsOpen) throw new IOException($"串口 {PortName} 已关闭");

        payload ??= Array.Empty<byte>();

        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            try { _port.DiscardInBuffer(); } catch { /* 设备正在写，忽略 */ }

            var seq = unchecked(++_seq);
            var frame = P2Frame.Build(seq, cmd, payload);
            _port.Write(frame, 0, frame.Length);

            return await ReadFrameAsync(seq, timeoutMs, ct).ConfigureAwait(false);
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// 在字节流里找一个 A5 5A 开头且 CRC 正确的帧；噪声字节（比如文本回包）自动跳过。
    /// 这也是 V2 相对 V1 的一个硬优势：坏帧靠 CRC 直接丢掉，不会像 V1 那样错位到下一命令。
    /// </summary>
    private async Task<FrameReply> ReadFrameAsync(byte seq, int timeoutMs, CancellationToken ct)
    {
        var acc = new List<byte>(300);
        var deadline = Environment.TickCount64 + timeoutMs;

        while (Environment.TickCount64 < deadline)
        {
            int available;
            try { available = _port.BytesToRead; }
            catch (InvalidOperationException) { break; }

            if (available > 0)
            {
                var chunk = new byte[available];
                int read;
                try { read = _port.Read(chunk, 0, available); }
                catch (TimeoutException) { read = 0; }
                catch (InvalidOperationException) { break; }

                for (var i = 0; i < read; i++) acc.Add(chunk[i]);

                while (true)
                {
                    var start = IndexOfHeader(acc);
                    if (start < 0)
                    {
                        // 只留「可能是半个帧头」的尾巴，其余丢弃
                        if (acc.Count >= 1 && acc[acc.Count - 1] == P2Frame.H1)
                            acc.RemoveRange(0, acc.Count - 1);
                        else
                            acc.Clear();
                        break;
                    }
                    if (start > 0) acc.RemoveRange(0, start);
                    if (acc.Count < 5) break;

                    var len = acc[2];
                    if (len < 2 || len > P2Frame.MaxPayload)
                    {
                        acc.RemoveRange(0, 2);
                        continue;
                    }

                    var total = 5 + (len - 2) + 2;
                    if (acc.Count < total) break;

                    var frame = acc.GetRange(0, total).ToArray();
                    var crcCalc = P2Frame.Crc(frame.AsSpan(0, total - 2));
                    var crcRx = (ushort)(frame[total - 2] | (frame[total - 1] << 8));
                    if (crcCalc != crcRx)
                    {
                        acc.RemoveRange(0, 2);
                        continue;
                    }

                    acc.RemoveRange(0, total);
                    var payload = new byte[len - 2];
                    Array.Copy(frame, 5, payload, 0, payload.Length);
                    return new FrameReply { Seq = frame[3], Status = frame[4], Payload = payload };
                }
                continue;
            }

            await Task.Delay(5, ct).ConfigureAwait(false);
        }

        return new FrameReply { Seq = seq, Status = P2Status.Timeout };
    }

    private static int IndexOfHeader(List<byte> buf)
    {
        for (var i = 0; i + 1 < buf.Count; i++)
            if (buf[i] == P2Frame.H1 && buf[i + 1] == P2Frame.H2) return i;
        return -1;
    }

    /// <summary>是否已经收到「以换行结尾」的协议终止行（半行不算）。</summary>
    private static bool HasCompleteTerminal(string text)
    {
        var normalized = text.Replace("\r\n", "\n");
        var idx = normalized.LastIndexOf('\n');
        if (idx < 0) return false;                      // 还没有任何完整行
        var head = normalized.Substring(0, idx);
        foreach (var line in head.Split('\n'))
        {
            var t = line.Trim('\0', ' ', '\t');
            if (t.Length > 0 && ProtocolUtil.IsTerminalLine(t)) return true;
        }
        return false;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            if (_port.IsOpen) _port.Close();
        }
        catch { /* 拔线时 Close 可能抛，忽略 */ }
        try { _port.Dispose(); } catch { }
        _lock.Dispose();
    }
}
