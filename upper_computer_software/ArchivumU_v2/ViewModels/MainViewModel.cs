using System.Collections.ObjectModel;
using System.Text;
using ArchivumU_v2.Models;
using ArchivumU_v2.Services;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;

namespace ArchivumU_v2.ViewModels;

/// <summary>
/// 主窗口 ViewModel。
///
/// 设计原则（针对 V1 的毛病）：
///  * 单一数据源：设备/分组的「内存集合」就是唯一真相，不再出现「json 写了但列表没刷新」；
///  * 所有串口操作 await，UI 不阻塞；每次操作后只做必要刷新（GET+ALL+BLOCK 现在 ~200ms）；
///  * 后台线程事件统一 Post 回 UI 线程，避免跨线程改集合。
/// </summary>
public sealed class MainViewModel : ObservableObject
{
    private readonly ConfigStore _store;
    private readonly DeviceMonitor _monitor;
    private readonly INotifier _notifier;

    private readonly Dictionary<int, BlockInfo> _blockData = new();

    /// <summary>当前分组下的凭据（未过滤）。搜索只是对这层的视图过滤。</summary>
    private readonly List<KeyValueItem> _currentKeys = new();

    private DeviceViewModel? _selectedDevice;
    private BlockViewModel? _selectedBlock;
    private string _searchText = "";
    private bool _isBusy;
    private string _statusText = I18n.T("Main.Status.Ready");
    private string _busyText = "";

    public ObservableCollection<DeviceViewModel> Devices { get; } = new();
    public ObservableCollection<BlockViewModel> Blocks { get; } = new();
    public ObservableCollection<KeyEntryViewModel> Keys { get; } = new();

    /// <summary>设备集合发生变化（托盘菜单需要重建）。</summary>
    public event Action? DevicesChanged;

    public MainViewModel(ConfigStore store, DeviceMonitor monitor, INotifier notifier)
    {
        _store = store;
        _monitor = monitor;
        _notifier = notifier;

        _monitor.DeviceConnected += s => Dispatcher.UIThread.Post(() => OnDeviceConnected(s));
        _monitor.DeviceDisconnected += (s, reason) => Dispatcher.UIThread.Post(() => OnDeviceDisconnected(s, reason));

        LoadKnownDevices();
    }

    public ConfigStore Store => _store;
    public AppSettings Settings => _store.Settings;

    public string AppVersion => "v" + (typeof(MainViewModel).Assembly.GetName().Version?.ToString(3) ?? "2.2.1");

    // ------------------------------------------------------------ 选择状态
    public DeviceViewModel? SelectedDevice
    {
        get => _selectedDevice;
        set
        {
            if (!SetProperty(ref _selectedDevice, value)) return;
            OnPropertyChanged(nameof(HasDevice));
            OnPropertyChanged(nameof(DeviceTitle));
            OnPropertyChanged(nameof(CanEdit));
            OnPropertyChanged(nameof(AuthBannerVisible));
            OnPropertyChanged(nameof(LockedVisible));
            OnPropertyChanged(nameof(EmptyHintVisible));
            OnPropertyChanged(nameof(NeedsInit));
            _ = HandleSelectionAsync(value);
        }
    }

    public BlockViewModel? SelectedBlock
    {
        get => _selectedBlock;
        set
        {
            if (!SetProperty(ref _selectedBlock, value)) return;
            OnPropertyChanged(nameof(SelectedBlockTitle));
            OnPropertyChanged(nameof(HasBlock));
            OnPropertyChanged(nameof(SelectedBlockSummary));
            OnPropertyChanged(nameof(LastOpenText));

            _currentKeys.Clear();
            Keys.Clear();
            OnPropertyChanged(nameof(HasKeys));
            OnPropertyChanged(nameof(NoKeysVisible));

            _ = LoadKeysForSelectedAsync(value);
        }
    }

    public string SearchText
    {
        get => _searchText;
        set { if (SetProperty(ref _searchText, value)) ApplyKeyFilter(); }
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set { if (SetProperty(ref _isBusy, value)) OnPropertyChanged(nameof(CanEdit)); }
    }

    public string BusyText
    {
        get => _busyText;
        private set => SetProperty(ref _busyText, value);
    }

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public bool HasDevice => _selectedDevice != null;
    public bool HasBlock => _selectedBlock != null;
    public bool HasKeys => Keys.Count > 0;
    public bool NoKeysVisible => !LockedVisible && _selectedBlock != null && Keys.Count == 0;
    public bool NoBlocksVisible => !LockedVisible && _selectedDevice?.IsConnected == true && Blocks.Count == 0;

    public bool CanEdit => !IsBusy && _selectedDevice?.IsConnected == true && _selectedDevice.IsAuthorized;

    public bool AuthBannerVisible =>
        _selectedDevice?.IsConnected == true && _selectedDevice?.IsAuthorized == false;

    /// <summary>锁定遮罩：设备在线但未通过密码验证时，盖住分组/凭据区域。</summary>
    public bool LockedVisible => AuthBannerVisible;

    public bool EmptyHintVisible => !HasDevice;

    /// <summary>设备已连接但尚未初始化（需要先 AT+INIT）。</summary>
    public bool NeedsInit => _selectedDevice is { IsConnected: true, IsInitialized: false };

    public string DeviceTitle => _selectedDevice == null ? "未选择设备" : _selectedDevice.Name;

    public string SelectedBlockTitle => _selectedBlock?.Name ?? "";

    /// <summary>当前分组下的条目数（受搜索框影响）。</summary>
    public string SelectedBlockSummary => _selectedBlock == null ? "" : I18n.T("Main.Summary2", Keys.Count);

    /// <summary>当前分组的「上次打开时间」（设备回的是旧值，不是本次）。</summary>
    public string LastOpenText => _selectedBlock?.LastOpenText ?? "—";

    public string KeyCountSummary
    {
        get
        {
            var dev = _selectedDevice;
            if (dev == null) return "";
            return I18n.T("Main.Summary", dev.BlockCount, dev.KeyCount);
        }
    }

    // ------------------------------------------------------------ 设备接入
    private void LoadKnownDevices()
    {
        foreach (var rec in _store.KnownDevices)
        {
            if (Devices.Any(d => string.Equals(d.Port, rec.Port, StringComparison.OrdinalIgnoreCase)))
                continue;
            Devices.Add(new DeviceViewModel(rec.Port, rec.Name));
        }
    }

    private void OnDeviceConnected(DeviceSession session)
    {
        var dev = Devices.FirstOrDefault(d =>
            string.Equals(d.Port, session.PortName, StringComparison.OrdinalIgnoreCase));
        if (dev == null)
        {
            dev = new DeviceViewModel(session.PortName, session.Info?.Name ?? "");
            Devices.Insert(0, dev);
        }

        dev.Attach(session, session.Info);
        StatusText = $"{dev.Port} " + I18n.T("Main.Status.Connected");
        DevicesChanged?.Invoke();

        if (_selectedDevice == null) SelectedDevice = dev;
        else if (ReferenceEquals(_selectedDevice, dev)) _ = LoadDeviceAsync(dev, null);

        _notifier.Notify("设备已连接",
            $"{dev.Name}（{dev.Port}）{(dev.IsAuthorized ? I18n.T("Main.DeviceReady") : I18n.T("Main.DeviceLocked"))}", true);
    }

    private void OnDeviceDisconnected(DeviceSession session, string reason)
    {
        var dev = Devices.FirstOrDefault(d =>
            string.Equals(d.Port, session.PortName, StringComparison.OrdinalIgnoreCase));
        if (dev == null) return;

        dev.Detach(reason);
        if (ReferenceEquals(dev, _selectedDevice))
        {
            Blocks.Clear();
            Keys.Clear();
            _blockData.Clear();
            SelectedBlock = null;
            OnPropertyChanged(nameof(CanEdit));
            OnPropertyChanged(nameof(AuthBannerVisible));
            OnPropertyChanged(nameof(LockedVisible));
        }
        StatusText = $"{dev.Port} " + I18n.T("Main.Status.Disconnected");
        DevicesChanged?.Invoke();
        _notifier.Notify("设备已断开", $"{dev.Name}（{dev.Port}）· {reason}", false);
    }

    private async Task HandleSelectionAsync(DeviceViewModel? dev)
    {
        Blocks.Clear();
        Keys.Clear();
        _blockData.Clear();
        SelectedBlock = null;
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(AuthBannerVisible));
            OnPropertyChanged(nameof(LockedVisible));
        OnPropertyChanged(nameof(KeyCountSummary));
        OnPropertyChanged(nameof(NoBlocksVisible));
        OnPropertyChanged(nameof(NoKeysVisible));

        if (dev == null) return;

        if (dev.Session == null)
        {
            await ConnectPortAsync(dev.Port);
            return;
        }

        await LoadDeviceAsync(dev, null);
    }

    /// <summary>手工连接某个端口（自动探测之外的手动入口）。</summary>
    public async Task ConnectPortAsync(string port)
    {
        try
        {
            SetBusy("正在连接 " + port + " …");
            var session = await DeviceSession.HandshakeAsync(port);
            _monitor.Adopt(session);
            OnDeviceConnected(session);
        }
        catch (Exception ex)
        {
            StatusText = $"连接 {port} 失败：{ex.Message}";
            _notifier.Notify("连接失败", $"{port}：{ex.Message}", false);
        }
        finally
        {
            ClearBusy();
        }
    }

    private async Task LoadDeviceAsync(DeviceViewModel dev, int? preserveBlockId)
    {
        if (dev.Session is not { IsOpen: true } session) return;

        try
        {
            SetBusy("正在读取设备数据…");

            var info = await DeviceApi.ReadInfoAsync(session);
            if (info != null) dev.ApplyInfo(info);
            OnPropertyChanged(nameof(NeedsInit));

            if (info is { Initialized: false })
            {
                StatusText = "设备未初始化，请点击「初始化设备」";
                Blocks.Clear();
                Keys.Clear();
                _blockData.Clear();
                OnPropertyChanged(nameof(NoBlocksVisible));
                OnPropertyChanged(nameof(NoKeysVisible));
                OnPropertyChanged(nameof(CanEdit));
                return;
            }

            // 设备启用了密码但当前会话未验证 → 尝试用记住的密码自动解锁
            if (info is { PasswordEnabled: true } && !session.IsAuthorized)
            {
                var saved = ConfigStore.Deobfuscate(_store.Find(dev.Port)?.ObfuscatedPassword);
                if (!string.IsNullOrEmpty(saved))
                {
                    var r = await DeviceApi.VerifyPasswordAsync(session, saved);
                    dev.MarkAuthorized(r.Ok);
                }
            }

            if (!session.IsAuthorized)
            {
                StatusText = I18n.T("Main.Status.NeedUnlock");
                Blocks.Clear();
                Keys.Clear();
                _blockData.Clear();
                OnPropertyChanged(nameof(CanEdit));
                OnPropertyChanged(nameof(AuthBannerVisible));
            OnPropertyChanged(nameof(LockedVisible));
                return;
            }

            var cap = await DeviceApi.ReadCapacityAsync(session);
            if (cap != null) dev.ApplyCapacity(cap);

            var blocks = await DeviceApi.ReadBlocksAsync(session);
            _blockData.Clear();
            Blocks.Clear();

            BlockViewModel? toSelect = null;
            foreach (var b in blocks)
            {
                _blockData[b.Id] = b;
                var vm = new BlockViewModel(b.Id, b.Name, b.Count, b.MTime, b.ATime);
                Blocks.Add(vm);
                if (preserveBlockId == b.Id) toSelect = vm;
            }

            dev.SetCounts(Blocks.Count, blocks.Sum(b => b.Count));

            // 先清空再设置，确保即使「选中的还是同一个块」也会重新拉一次凭据
            // （格式化/刷新后必须重新读，否则会显示上一次的旧列表）。
            var target = toSelect ?? Blocks.FirstOrDefault();
            SelectedBlock = null;
            SelectedBlock = target;

            OnPropertyChanged(nameof(CanEdit));
            OnPropertyChanged(nameof(AuthBannerVisible));
            OnPropertyChanged(nameof(LockedVisible));
            OnPropertyChanged(nameof(KeyCountSummary));
            OnPropertyChanged(nameof(NoBlocksVisible));
            OnPropertyChanged(nameof(HasKeys));
            OnPropertyChanged(nameof(NoKeysVisible));

            StatusText = I18n.T("Main.Status.RefreshedAt", DateTime.Now.ToString("HH:mm:ss"));
        }
        catch (Exception ex)
        {
            StatusText = "读取失败：" + ex.Message;
            _notifier.Notify("读取设备数据失败", ex.Message, false);
        }
        finally
        {
            ClearBusy();
        }
    }

    /// <summary>把 _currentKeys 按搜索框过滤成 Keys（纯视图层，不碰设备）。</summary>
    private void ApplyKeyFilter()
    {
        Keys.Clear();
        var block = _selectedBlock;
        if (block == null) return;

        var filter = SearchText?.Trim() ?? "";
        foreach (var item in _currentKeys)
        {
            if (filter.Length > 0 &&
                item.Key.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0)
                continue;

            Keys.Add(new KeyEntryViewModel(block.Id, block.Name, item.Key, item.Value,
                                           item.Length, item.MTime, item.Encrypted));
        }

        OnPropertyChanged(nameof(SelectedBlockSummary));
        OnPropertyChanged(nameof(HasKeys));
        OnPropertyChanged(nameof(NoKeysVisible));
    }

    /// <summary>
    /// 选中分组后加载凭据。
    /// V2 顺序：<c>BLOCK_OPEN</c>（设备回上次打开时间并写入本次）→ <c>KV_LIST</c> 拉结构。
    /// 列表里只有键名/长度/时间，值在用户「显示」或「编辑」时才单条读取——
    /// 这样加密值不会在列表阶段就把整段密文搬到界面上。
    /// </summary>
    private async Task LoadKeysForSelectedAsync(BlockViewModel? block)
    {
        if (block == null) return;
        if (_selectedDevice?.Session is not { IsOpen: true } s) return;
        if (!s.IsAuthorized) return;

        // V1 的块列表一次就把值带回来了，直接用缓存，不再请求一遍
        if (!s.IsBinary && _blockData.TryGetValue(block.Id, out var cached))
        {
            _currentKeys.Clear();
            _currentKeys.AddRange(cached.Items);
            ApplyKeyFilter();
            return;
        }

        try
        {
            var prev = await DeviceApi.OpenBlockAsync(s, block.Id);
            if (prev.HasValue)
            {
                block.SetLastOpen(prev.Value);
                if (ReferenceEquals(block, _selectedBlock))
                    OnPropertyChanged(nameof(LastOpenText));
            }

            var items = await DeviceApi.ReadKeysAsync(s, block.Id);
            if (!ReferenceEquals(block, _selectedBlock)) return;   // 期间用户切走了

            _currentKeys.Clear();
            _currentKeys.AddRange(items);
            ApplyKeyFilter();
        }
        catch (Exception ex)
        {
            StatusText = "读取凭据失败：" + ex.Message;
        }
    }

    // ------------------------------------------------------------ 刷新
    public Task RefreshAsync()
    {
        if (_selectedDevice is { Session: not null } dev) return LoadDeviceAsync(dev, _selectedBlock?.Id);
        return Task.CompletedTask;
    }

    public async Task RefreshPortsAsync()
    {
        SetBusy("正在扫描串口…");
        try
        {
            await _monitor.ScanNowAsync();
            StatusText = $"扫描完成 · {DateTime.Now:HH:mm:ss}（{DeviceMonitor.ListPorts().Length} 个串口）";
        }
        finally
        {
            ClearBusy();
        }
    }

    // ------------------------------------------------------------ 分组操作
    public async Task<bool> AddBlockAsync(string name)
    {
        if (_selectedDevice?.Session is not { IsOpen: true } s) return false;
        SetBusy("正在创建分组…");
        try
        {
            var (result, _) = await DeviceApi.CreateBlockAsync(s, name, 16);
            if (!result.Ok)
            {
                _notifier.Notify("创建分组失败", result.Message, false);
                return false;
            }
            await LoadDeviceAsync(_selectedDevice, null);
            var created = Blocks.LastOrDefault(b => b.Name == name);
            if (created != null) SelectedBlock = created;
            _notifier.Notify("分组已创建", name, true);
            return true;
        }
        finally { ClearBusy(); }
    }

    public async Task<bool> RenameBlockAsync(BlockViewModel block, string newName)
    {
        if (_selectedDevice?.Session is not { IsOpen: true } s) return false;
        SetBusy("正在重命名…");
        try
        {
            var r = await DeviceApi.RenameBlockAsync(s, block.Id, newName);
            if (!r.Ok) { _notifier.Notify("重命名失败", r.Message, false); return false; }
            await LoadDeviceAsync(_selectedDevice, block.Id);
            return true;
        }
        finally { ClearBusy(); }
    }

    public async Task<bool> DeleteBlockAsync(BlockViewModel block)
    {
        if (_selectedDevice?.Session is not { IsOpen: true } s) return false;
        SetBusy("正在删除分组…");
        try
        {
            var r = await DeviceApi.DeleteBlockAsync(s, block.Id);
            if (!r.Ok) { _notifier.Notify("删除分组失败", r.Message, false); return false; }
            await LoadDeviceAsync(_selectedDevice, null);
            _notifier.Notify("分组已删除", block.Name, true);
            return true;
        }
        finally { ClearBusy(); }
    }

    // ------------------------------------------------------------ 凭据操作
    public async Task<(bool Ok, string Message)> SaveKeyAsync(BlockViewModel block, string? oldKey,
        string key, string value)
    {
        if (_selectedDevice?.Session is not { IsOpen: true } s) return (false, "设备未连接");
        if (string.IsNullOrWhiteSpace(key)) return (false, "凭据名不能为空");

        SetBusy("正在保存凭据…");
        try
        {
            OpResult r;
            if (oldKey == null)
            {
                r = await DeviceApi.WriteAsync(s, block.Id, key, value);
            }
            else if (oldKey == key)
            {
                r = await DeviceApi.UpdateAsync(s, block.Id, key, value);
            }
            else
            {
                // 改名：设备没有「重命名键」指令，用删除 + 新增
                var del = await DeviceApi.DeleteKeyAsync(s, block.Id, oldKey);
                if (!del.Ok) return (false, del.Message);
                r = await DeviceApi.WriteAsync(s, block.Id, key, value);
            }

            if (!r.Ok) return (false, r.Message);

            await LoadDeviceAsync(_selectedDevice, block.Id);
            return (true, "已保存");
        }
        finally { ClearBusy(); }
    }

    public async Task<bool> DeleteKeyAsync(KeyEntryViewModel kv)
    {
        if (_selectedDevice?.Session is not { IsOpen: true } s) return false;
        SetBusy("正在删除凭据…");
        try
        {
            var r = await DeviceApi.DeleteKeyAsync(s, kv.BlockId, kv.Key);
            if (!r.Ok) { _notifier.Notify("删除失败", r.Message, false); return false; }
            await LoadDeviceAsync(_selectedDevice, kv.BlockId);
            return true;
        }
        finally { ClearBusy(); }
    }

    /// <summary>读取某条凭据的权威值（列表面板里的值可能被协议截断）。</summary>
    public async Task<string?> GetExactValueAsync(KeyEntryViewModel kv)
    {
        if (kv.ValueLoaded) return kv.Value;
        if (_selectedDevice?.Session is not { IsOpen: true } s) return null;
        var v = await DeviceApi.ReadValueAsync(s, kv.BlockId, kv.Key);
        if (v == null) return null;
        kv.Value = v;
        return v;
    }

    public async Task ToggleRevealAsync(KeyEntryViewModel kv)
    {
        if (!kv.Revealed)
        {
            var v = await GetExactValueAsync(kv);
            if (v == null)
            {
                _notifier.Notify("读取失败", $"无法读取「{kv.Key}」的值", false);
                return;
            }
        }
        kv.Revealed = !kv.Revealed;
    }

    // ------------------------------------------------------------ 鉴权 / 初始化
    public async Task<bool> UnlockAsync(string password, bool remember)
    {
        if (_selectedDevice?.Session is not { IsOpen: true } s) return false;
        SetBusy("正在验证密码…");
        try
        {
            var r = await DeviceApi.VerifyPasswordAsync(s, password);
            if (!r.Ok)
            {
                _selectedDevice.MarkAuthorized(false);
                _notifier.Notify("密码错误", "设备未通过验证", false);
                return false;
            }

            _selectedDevice.MarkAuthorized(true);
            var rec = _store.Find(_selectedDevice.Port) ?? new DeviceRecord { Port = _selectedDevice.Port };
            rec.Name = _selectedDevice.Name;
            rec.PasswordEnabled = true;
            if (remember) rec.ObfuscatedPassword = ConfigStore.Obfuscate(password);
            _store.Upsert(rec);

            await LoadDeviceAsync(_selectedDevice, null);
            return true;
        }
        finally { ClearBusy(); }
    }

    public async Task<bool> InitDeviceAsync(string name, string? password, LowCipher algorithm,
        byte chip0, byte chip1)
    {
        var dev = _selectedDevice;
        if (dev?.Session is not { IsOpen: true } s) return false;

        SetBusy("正在初始化设备（会清空两片存储，约 4 秒）…");
        try
        {
            var r = await DeviceApi.InitDeviceAsync(s, name, password, algorithm, chip0, chip1);
            if (!r.Ok)
            {
                _notifier.Notify("初始化失败", r.Message, false);
                return false;
            }

            // 初始化会把设备里的数据全部换掉，界面上旧的东西必须先清干净
            ClearDataView(dev);

            await DeviceApi.ReadInfoAsync(s);
            s.IsAuthorized = true;
            await LoadDeviceAsync(dev, null);

            _notifier.Notify("初始化完成", $"{name} 已就绪", true);
            return true;
        }
        finally { ClearBusy(); }
    }

    // ------------------------------------------------------------ 备份 / 恢复

    /// <summary>
    /// 导出 .archups 备份到本地。内容是解密后的明文；encrypt=true 时文件用
    /// AES-256-GCM + PBKDF2(12 万轮) 加密，密码不落盘。
    /// </summary>
    public async Task<bool> ExportBackupAsync(string path, bool encrypt, string? password)
    {
        var dev = _selectedDevice;
        if (dev?.Session is not { IsOpen: true, IsAuthorized: true } s)
        {
            _notifier.Notify("无法备份", "请先连接并解锁设备", false);
            return false;
        }

        SetBusy("正在读取设备内容…");
        try
        {
            var file = await BackupService.CollectAsync(s).ConfigureAwait(false);
            if (file == null) { _notifier.Notify("备份失败", "读取设备内容失败", false); return false; }

            await Task.Run(() =>
            {
                if (encrypt) BackupService.WriteEncrypted(path, file, password!);
                else BackupService.WritePlain(path, file);
            }).ConfigureAwait(false);

            var size = new FileInfo(path).Length;
            _notifier.Notify("备份完成",
                $"{file.BlockCount} 个分组 / {file.KeyCount} 条凭据 → {Path.GetFileName(path)}（{size} 字节，{(encrypt ? "已加密" : "未加密")}）",
                true);
            return true;
        }
        catch (Exception ex)
        {
            _notifier.Notify("备份失败", ex.Message, false);
            return false;
        }
        finally { ClearBusy(); }
    }

    /// <summary>从 .archups 恢复到当前设备（按名字复用/新建分组，凭据按目标设备算法重新加密）。</summary>
    public async Task<bool> RestoreBackupAsync(string path, string? password)
    {
        var dev = _selectedDevice;
        if (dev?.Session is not { IsOpen: true, IsAuthorized: true } s)
        {
            _notifier.Notify("无法恢复", "请先连接并解锁设备", false);
            return false;
        }

        SetBusy("正在恢复备份…");
        try
        {
            BackupFile? file;
            if (BackupService.LooksEncrypted(path))
            {
                if (string.IsNullOrEmpty(password))
                {
                    _notifier.Notify("恢复失败", "该备份已加密，需要输入备份密码", false);
                    return false;
                }
                file = BackupService.ReadEncrypted(path, password, out var err);
                if (file == null) { _notifier.Notify("恢复失败", err, false); return false; }
            }
            else
            {
                file = BackupService.ReadPlain(path);
                if (file == null) { _notifier.Notify("恢复失败", "备份文件格式不正确", false); return false; }
            }

            if (!string.Equals(file.Magic, BackupFile.FileMagic, StringComparison.Ordinal))
            {
                _notifier.Notify("恢复失败", "不是本程序生成的备份文件", false);
                return false;
            }

            var r = await BackupService.RestoreAsync(s, file).ConfigureAwait(false);

            // 恢复会改设备内容：彻底清掉派生视图再重建（格式化/重新初始化同款套路）
            ClearDataView(dev);
            await LoadDeviceAsync(dev, null).ConfigureAwait(false);

            _notifier.Notify(r.Ok ? "恢复完成" : "恢复完成（有失败项）", r.Message, r.Ok);
            return r.Ok;
        }
        catch (Exception ex)
        {
            _notifier.Notify("恢复失败", ex.Message, false);
            return false;
        }
        finally { ClearBusy(); }
    }

    // ------------------------------------------------------------ 设备维护
    /// <summary>格式化设备：清空分组与凭据，保留设备名 / 密码 / 加密设置。</summary>
    public async Task<bool> FormatAsync()
    {
        var dev = _selectedDevice;
        if (dev?.Session is not { IsOpen: true } s) return false;

        SetBusy("正在格式化数据区…");
        try
        {
            var r = await DeviceApi.FormatAsync(s);
            if (!r.Ok)
            {
                _notifier.Notify("格式化失败", r.Message, false);
                return false;
            }

            // ★ 先彻底清掉界面上所有派生状态，再按设备实际内容重建。
            //   不清的话会残留：旧分组、旧凭据、旧容量条、旧的「上次打开」时间。
            ClearDataView(dev);

            await LoadDeviceAsync(dev, null);

            _notifier.Notify("格式化完成", "分组与凭据已清空，设备身份与密码保留", true);
            return true;
        }
        finally { ClearBusy(); }
    }

    /// <summary>
    /// 空间整理（0x52）：把被删除记录占着的数据区统计出来。
    /// 固件 V2.2 起写入时会自动复用死亡段，所以这里主要是"体检 + 回收确认"，
    /// 不会搬动活数据，随时可以点。
    /// </summary>
    public async Task<bool> DefragAsync()
    {
        var dev = _selectedDevice;
        if (dev?.Session is not { IsOpen: true } s) return false;
        if (!s.IsBinary) { _notifier.Notify("不支持", "空间整理需要二进制协议固件", false); return false; }

        SetBusy("正在整理空间…");
        try
        {
            var r = await BinaryApi.DefragAsync(s);
            if (r == null)
            {
                _notifier.Notify("整理失败", "设备未返回有效结果（固件版本过低？）", false);
                return false;
            }

            var (reclaimable, used, free) = r.Value;
            var cap = await DeviceApi.ReadCapacityAsync(s);
            if (cap != null) dev.ApplyCapacity(cap);

            _notifier.Notify("空间整理完成",
                reclaimable > 0
                    ? $"可复用碎片 {reclaimable} B，已用 {used} B，空闲 {free} B（下次写入会自动填回）"
                    : $"没有碎片，已用 {used} B，空闲 {free} B", true);
            return true;
        }
        finally { ClearBusy(); }
    }

    /// <summary>清空所有设备派生视图（分组 / 凭据 / 容量 / 选中项）。</summary>
    private void ClearDataView(DeviceViewModel dev)
    {
        _selectedBlock = null;
        Blocks.Clear();
        Keys.Clear();
        _currentKeys.Clear();
        _blockData.Clear();
        dev.ResetCounters();

        OnPropertyChanged(nameof(SelectedBlock));
        OnPropertyChanged(nameof(SelectedBlockTitle));
        OnPropertyChanged(nameof(SelectedBlockSummary));
        OnPropertyChanged(nameof(LastOpenText));
        OnPropertyChanged(nameof(HasBlock));
        OnPropertyChanged(nameof(HasKeys));
        OnPropertyChanged(nameof(NoBlocksVisible));
        OnPropertyChanged(nameof(NoKeysVisible));
        OnPropertyChanged(nameof(KeyCountSummary));
        OnPropertyChanged(nameof(CanEdit));
    }

    /// <summary>
    /// 把当前设备的分组与凭据逐条复制到目标端口。
    /// 值走 RAW（十六进制字节）写入，保证 '+'、',' 等字符不被协议改写。
    /// </summary>
    public async Task<bool> CloneAsync(string targetPort, string? targetPassword,
        IProgress<string>? log, CancellationToken ct = default)
    {
        var src = _selectedDevice;
        if (src?.Session is not { IsOpen: true } srcSession)
        {
            log?.Report("源设备未连接");
            return false;
        }
        if (!srcSession.IsAuthorized)
        {
            log?.Report("源设备未解锁，无法读取数据");
            return false;
        }
        if (string.Equals(targetPort, src.Port, StringComparison.OrdinalIgnoreCase))
        {
            log?.Report("源设备和目标设备不能是同一个端口");
            return false;
        }

        SetBusy("正在克隆设备…");
        DeviceSession? target = null;
        var ownSession = false;
        var written = 0;
        var failed = 0;

        try
        {
            target = _monitor.Find(targetPort);
            if (target == null)
            {
                log?.Report($"正在连接 {targetPort} …");
                target = await DeviceSession.HandshakeAsync(targetPort, ct);
                _monitor.Adopt(target);
                ownSession = true;
            }
            else
            {
                log?.Report($"{targetPort} 已连接，直接复用");
            }

            if (target.Info is { Initialized: false })
            {
                log?.Report("目标设备尚未初始化，请先在主界面点「初始化设备」");
                return false;
            }

            if (target.Info?.PasswordEnabled == true && !target.IsAuthorized)
            {
                if (string.IsNullOrEmpty(targetPassword))
                {
                    log?.Report("目标设备启用了密码，请填写目标密码");
                    return false;
                }
                var ar = await DeviceApi.VerifyPasswordAsync(target, targetPassword, ct);
                if (!ar.Ok)
                {
                    log?.Report("目标设备密码错误：" + ar.Message);
                    return false;
                }
                log?.Report("目标设备已解锁");
            }

            log?.Report("读取源设备分组…");
            var srcBlocks = await DeviceApi.ReadBlocksAsync(srcSession, ct);
            var dstBlocks = await DeviceApi.ReadBlocksAsync(target, ct);
            log?.Report($"源：{srcBlocks.Count} 个分组 / {srcBlocks.Sum(b => b.Count)} 条凭据");

            foreach (var block in srcBlocks)
            {
                ct.ThrowIfCancellationRequested();

                var existing = dstBlocks.FirstOrDefault(b => b.Name == block.Name);
                int dstId;
                if (existing == null)
                {
                    var (cr, newId) = await DeviceApi.CreateBlockAsync(target, block.Name, 16, ct);
                    if (!cr.Ok || newId == null)
                    {
                        log?.Report($"✗ 创建分组 «{block.Name}» 失败：{cr.Message}");
                        failed += block.Count;
                        continue;
                    }
                    dstId = newId.Value;
                    log?.Report($"＋ 已创建分组 «{block.Name}» (#{dstId})");
                }
                else
                {
                    dstId = existing.Id;
                    log?.Report($"· 目标已有分组 «{block.Name}» (#{dstId})，增量写入");
                }

                var items = await DeviceApi.ReadKeysAsync(srcSession, block.Id, ct);
                foreach (var kv in items)
                {
                    ct.ThrowIfCancellationRequested();

                    // 读阶段解密（源密码在解锁时已记录），写阶段按「目标设备自己的算法/盐」重新加密。
                    // 这样跨设备克隆依然可用：密文不跟着源盐走，否则搬到新设备上就解不开。
                    var value = await DeviceApi.ReadTextAsync(srcSession, block.Id, kv.Key, ct);
                    if (value == null)
                    {
                        log?.Report($"  ✗ {kv.Key}：源设备读取失败（密文无法解密？）");
                        failed++;
                        continue;
                    }

                    var wr = target.IsBinary
                        ? await DeviceApi.WriteAsync(target, dstId, kv.Key, value, ct)
                        : await DeviceApi.WriteRawAsync(target, dstId, kv.Key, Encoding.UTF8.GetBytes(value), ct);

                    if (wr.Ok)
                    {
                        written++;
                        log?.Report($"  ✓ {kv.Key}（{Encoding.UTF8.GetByteCount(value)} 字节）");
                    }
                    else
                    {
                        failed++;
                        log?.Report($"  ✗ {kv.Key}：{wr.Message}");
                    }
                }
            }

            // 如果目标已经在设备列表里，刷新它的显示
            var targetVm = Devices.FirstOrDefault(d =>
                string.Equals(d.Port, targetPort, StringComparison.OrdinalIgnoreCase));
            if (targetVm != null) await LoadDeviceAsync(targetVm, null);

            log?.Report($"完成：写入 {written} 条，失败 {failed} 条");
            _notifier.Notify("克隆完成", $"{src.Name} → {targetPort}：{written} 条已写入", failed == 0);
            return failed == 0;
        }
        catch (OperationCanceledException)
        {
            log?.Report("已取消");
            return false;
        }
        catch (Exception ex)
        {
            log?.Report("异常：" + ex.Message);
            _notifier.Notify("克隆失败", ex.Message, false);
            return false;
        }
        finally
        {
            if (ownSession) target?.Dispose();
            ClearBusy();
        }
    }

    public void DisconnectSelected()
    {
        var dev = _selectedDevice;
        if (dev == null) return;
        _monitor.Drop(dev.Port, "手工断开");
    }

    // ------------------------------------------------------------ 辅助
    private void SetBusy(string text)
    {
        BusyText = text;
        IsBusy = true;
    }

    private void ClearBusy()
    {
        IsBusy = false;
        BusyText = "";
    }

    public void Notify(string title, string message, bool ok) => _notifier.Notify(title, message, ok);
}
