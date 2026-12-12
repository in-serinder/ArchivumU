using System.Collections.ObjectModel;
using ArchivumU_v2.Models;
using ArchivumU_v2.Services;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;

namespace ArchivumU_v2.ViewModels;

/// <summary>侧栏里的一个设备（含离线历史记录）。</summary>
public sealed class DeviceViewModel : ObservableObject
{
    private string _name = "未命名设备";
    private string _firmware = "";
    private bool _isConnected;
    private bool _isAuthorized = true;
    private string _encryption = "NON";
    private string _protocol = "";
    private long _total, _used, _free;
    private int _blockCount, _keyCount;
    private bool _isInitialized = true;

    /// <summary>0x50 / 0x51 的容量代码（1..5）。重新初始化时要预填，选错会让布局算错。</summary>
    private byte _chip0 = 2;
    private byte _chip1 = 2;

    public string Port { get; }
    public DeviceSession? Session { get; private set; }

    public DeviceViewModel(string port, string name = "")
    {
        Port = port;
        _name = string.IsNullOrWhiteSpace(name) ? "未命名设备" : name;
    }

    public string Name
    {
        get => _name;
        private set { if (SetProperty(ref _name, value)) OnPropertyChanged(nameof(Initial)); }
    }

    public string Initial => string.IsNullOrEmpty(_name) || _name == "未命名设备"
        ? "?"
        : _name.Substring(0, 1).ToUpperInvariant();

    public string Firmware
    {
        get => _firmware;
        private set { if (SetProperty(ref _firmware, value)) OnPropertyChanged(nameof(Subtitle)); }
    }

    public bool IsConnected
    {
        get => _isConnected;
        private set
        {
            if (!SetProperty(ref _isConnected, value)) return;
            OnPropertyChanged(nameof(StatusText));
            OnPropertyChanged(nameof(StatusBrush));
            OnPropertyChanged(nameof(Subtitle));
        }
    }

    public bool IsAuthorized
    {        get => _isAuthorized;
        private set
        {
            if (!SetProperty(ref _isAuthorized, value)) return;
            OnPropertyChanged(nameof(StatusText));
            OnPropertyChanged(nameof(StatusBrush));
        }
    }

    public byte Chip0Code => _chip0;
    public byte Chip1Code => _chip1;

    /// <summary>设备是否已执行过 INIT（未初始化时无法读写数据）。</summary>
    public bool IsInitialized
    {
        get => _isInitialized;
        private set => SetProperty(ref _isInitialized, value);
    }

    public string Encryption
    {
        get => _encryption;
        private set { if (SetProperty(ref _encryption, value)) OnPropertyChanged(nameof(EncryptionDisplay)); }
    }

    public string EncryptionDisplay => _encryption switch
    {
        "AES" => "AES-256-GCM",
        "XOR" => "XOR",
        "CESAR" => "Caesar",
        "RC4" => "RC4",
        _ => "未加密"
    };

    /// <summary>协议号（P2.2 等）。固件字段宽度跟着它走，排错时第一眼要看这个。</summary>
    public string Protocol
    {
        get => _protocol;
        private set { if (SetProperty(ref _protocol, value)) OnPropertyChanged(nameof(VersionText)); }
    }

    /// <summary>"固件 2.2.0 · 协议 P2.2" 这样的一行，避免版本号对不上又没人发现。</summary>
    public string VersionText
    {
        get
        {
            var fw = string.IsNullOrEmpty(_firmware) ? "?" : _firmware.TrimStart('V', 'v');
            var pf = string.IsNullOrEmpty(_protocol) ? "?" : _protocol;
            return I18n.T("Main.FwProto", fw, pf);
        }
    }

    public long Total
    {
        get => _total;
        private set
        {
            if (!SetProperty(ref _total, value)) return;
            OnPropertyChanged(nameof(UsagePercent));
            OnPropertyChanged(nameof(UsedText));
            OnPropertyChanged(nameof(TotalText));
            OnPropertyChanged(nameof(FreeText));
        }
    }

    public long Used
    {
        get => _used;
        private set
        {
            if (!SetProperty(ref _used, value)) return;
            OnPropertyChanged(nameof(UsagePercent));
            OnPropertyChanged(nameof(UsedText));
            OnPropertyChanged(nameof(FreeText));
        }
    }

    public long Free
    {
        get => _free;
        private set
        {
            if (!SetProperty(ref _free, value)) return;
            OnPropertyChanged(nameof(FreeText));
        }
    }

    public int BlockCount
    {
        get => _blockCount;
        private set { if (SetProperty(ref _blockCount, value)) OnPropertyChanged(nameof(BlockCountText)); }
    }

    public int KeyCount
    {
        get => _keyCount;
        private set { if (SetProperty(ref _keyCount, value)) OnPropertyChanged(nameof(KeyCountText)); }
    }

    public double UsagePercent => _total <= 0 ? 0 : Math.Round((double)_used / _total * 100.0, 1);
    public string UsedText => FormatSize(_used);
    public string TotalText => FormatSize(_total);
    public string FreeText => FormatSize(_free);
    public string BlockCountText => _blockCount.ToString();
    public string KeyCountText => _keyCount.ToString();

    public string StatusText => !IsConnected ? I18n.T("Main.Status.Disconnected")
        : IsAuthorized ? I18n.T("Main.Status.Connected") : I18n.T("Main.Status.Locked");

    public IBrush StatusBrush => new SolidColorBrush(Color.Parse(
        !IsConnected ? "#5F6B7C" : IsAuthorized ? "#3DDC97" : "#F5A524"));

    public string Subtitle => IsConnected
        ? $"{Port} · {(_firmware.Length > 0 ? _firmware : "在线")}"
        : Port;

    /// <summary>最近一次刷新用的块快照（由 MainViewModel 保留，用于恢复选中项）。</summary>
    public ObservableCollection<BlockViewModel> Blocks { get; } = new();

    public void Attach(DeviceSession session, DeviceInfo? info)
    {
        Session = session;
        IsConnected = true;
        IsAuthorized = info == null || !info.PasswordEnabled || session.IsAuthorized;
        if (info != null) ApplyInfo(info);
        else session.IsAuthorized = IsAuthorized;
    }

    public void ApplyInfo(DeviceInfo info)
    {
        IsInitialized = info.Initialized;
        if (info.Chip0Code > 0) _chip0 = info.Chip0Code;
        if (info.Chip1Code > 0) _chip1 = info.Chip1Code;
        Name = string.IsNullOrWhiteSpace(info.Name) ? Name : info.Name;
        Firmware = info.Firmware;
        Protocol = Session?.ProtocolVersion ?? "";
        Encryption = info.Encryption;
        BlockCount = info.BlockCount;
        KeyCount = info.KeyCount;
        if (info.TotalSize > 0 && Total <= 0) Total = info.TotalSize;
        IsAuthorized = !info.PasswordEnabled || (Session?.IsAuthorized ?? false);
    }

    public void ApplyCapacity(CapacityInfo cap)
    {
        Total = cap.Total;
        Used = cap.Used;
        Free = cap.Free;
    }

    public void ResetCounters()
    {
        Total = 0; Used = 0; Free = 0; BlockCount = 0; KeyCount = 0;
    }

    public void SetCounts(int blocks, int keys)
    {
        BlockCount = blocks;
        KeyCount = keys;
    }

    public void Detach(string reason)
    {
        Session = null;
        IsConnected = false;
        IsAuthorized = false;
        Firmware = "";
        Encryption = "NON";
        ResetCounters();
        Blocks.Clear();
    }

    public void MarkAuthorized(bool ok)
    {
        IsAuthorized = ok;
        if (Session != null) Session.IsAuthorized = ok;
    }

    public static string FormatSize(long bytes)
    {
        if (bytes < 0) bytes = 0;
        if (bytes < 1024) return bytes + " B";
        var kb = bytes / 1024.0;
        if (kb < 1024) return kb.ToString("0.0") + " KB";
        return (kb / 1024.0).ToString("0.00") + " MB";
    }
}
