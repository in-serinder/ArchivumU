using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using ArchivumU.Services;
using ArchivumU.Views.Components;

namespace ArchivumU.ViewModels;

public class DeviceListViewModel : ViewModelBase
{
    // 全局唯一静态实例
    public static DeviceListViewModel Instance { get; } = new DeviceListViewModel();

    public I18nViewModel I18n => I18nViewModel.Instance;

    // 共享设备列表，全局唯一
    public ObservableCollection<ArchivumDevice> DeviceList { get; set; } = new ObservableCollection<ArchivumDevice>();

    /// <summary>当前处于「已连接」状态的设备（双击连接成功后赋值）。</summary>
    public ArchivumDevice? ConnectedDevice { get; private set; }

    /// <summary>
    /// 当前在列表中「选中」的设备（单击由 DeviceList 组件同步过来）。
    /// 菜单里的「删除设备 / 重命名」优先作用于此项：用户选中设备后不必先双击连接。
    /// </summary>
    public ArchivumDevice? SelectedDevice { get; set; }

    /// <summary>列表是否为空（驱动界面上的「空列表」占位图）。</summary>
    public bool IsEmpty => DeviceList.Count == 0;

    // 私有构造：禁止外部new，保证全局只有一个对象
    private DeviceListViewModel()
    {
        // 列表增删后刷新「空列表」占位状态
        DeviceList.CollectionChanged += (_, _) => OnPropertyChanged(nameof(IsEmpty));
    }

    // 刷新设备列表
    public void RefuseDevice()
    {
        // 记录刷新前仍处于连接状态的端口，重建后恢复其状态
        var connectedPorts = new HashSet<string>();
        foreach (var d in DeviceList)
        {
            if (d.IsConnected)
            {
                connectedPorts.Add(d.PortName);
            }
        }

        DeviceList.Clear();
        // 重建后旧对象全部失效，先把引用清掉，再由下面的循环按端口恢复。
        // 否则 ConnectedDevice 会继续指向一个已经不在列表里的对象，
        // 后续 SetConnected/RemoveDevice 拿它比对会全部落空。
        ConnectedDevice = null;
        SelectedDevice = null;
        List<DeviceConfig> deviceConfigs = ConfigJsonService.Instance.GetAllDevices();
        foreach (var device in deviceConfigs)
        {
            bool isConn = connectedPorts.Contains(device.Port);
            var encryptType = FormatEncryptionType(device.EncryptionMode);
            var item = new ArchivumDevice(
                device.Name,
                "UART",
                isConn ? I18n.Connected : I18n.Disconnected,
                device.Port,
                device.Storage.TotalSize,
                device.Storage.UsedSize,
                encryptType)
            {
                IsConnected = isConn
            };
            DeviceList.Add(item);

            // 同步维护「当前连接设备」引用
            if (isConn && (ConnectedDevice == null || ConnectedDevice.PortName == device.Port))
            {
                ConnectedDevice = item;
            }
        }
    }

    /// <summary>
    /// 依据端口号设置设备的连接状态（一切以端口号为主键）。
    /// </summary>
    public void SetConnected(string portName, bool connected)
    {
        foreach (var device in DeviceList)
        {
            if (device.PortName == portName)
            {
                device.IsConnected = connected;
                device.Status = connected ? I18n.Connected : I18n.Disconnected;
                ConnectedDevice = connected ? device : (ConnectedDevice == device ? null : ConnectedDevice);
                break;
            }
        }
    }

    /// <summary>
    /// 从设备列表和本地配置中彻底删除一台设备（菜单「删除设备」）。
    /// 与 <see cref="SetConnected"/> 的区别：这里会把设备项从列表移除，
    /// 并删掉 device_list.json 里对应的记录；若该设备正处于连接状态，
    /// 会先断开（复位状态、清空块/键值对视图）。
    /// </summary>
    /// <returns>true 表示设备项已从列表移除（配置删除失败不影响这一结果）</returns>
    public bool RemoveDevice(ArchivumDevice? device)
    {
        if (device == null)
        {
            return false;
        }

        // 1) 断开：复位连接状态，并清空依赖该端口的数据视图
        bool wasConnected = device.IsConnected;
        if (wasConnected)
        {
            SetConnected(device.PortName, false);
        }

        if (DeviceDataViewModel.Instance.CurrentPort == device.PortName)
        {
            DeviceDataViewModel.Instance.Clear();
        }

        // 2) 从内存列表移除
        DeviceList.Remove(device);
        if (ConnectedDevice == device)
        {
            ConnectedDevice = null;
        }
        if (SelectedDevice == device)
        {
            SelectedDevice = null;
        }

        // 3) 持久化：以端口号为主键删除配置（设备名可能已被重命名过）。
        //    配置文件里没有这条记录时也算删除成功——列表项已经没了。
        ConfigJsonService.Instance.DeleteDeviceByPort(device.PortName);
        return true;
    }

    /// <summary>
    /// 依据端口号更新设备列表项的存储容量（总容量 / 已用容量）。
    /// 用于把上位机按块与键值对计算出的「已用空间」同步回列表显示。
    /// </summary>
    public void UpdateStorage(string portName, long totalSize, long usedSize)
    {
        foreach (var device in DeviceList)
        {
            if (device.PortName == portName)
            {
                if (totalSize > 0)
                {
                    device.TotalSize = totalSize;
                }
                device.UsedSize = usedSize;
                break;
            }
        }
    }

    // 字符串转加密枚举
    public DevInitViewModelItem.EncryptionType FormatEncryptionType(string type)
    {
        switch (type)
        {
            case "NON":
                return DevInitViewModelItem.EncryptionType.NoneEncryption;
            case "AES128":
                return DevInitViewModelItem.EncryptionType.AES128;
            case "XOR":
                return DevInitViewModelItem.EncryptionType.XOR;
            case "CESAR":
                return DevInitViewModelItem.EncryptionType.Caesar;
            case "RC4":
                return DevInitViewModelItem.EncryptionType.RC4;
            default:
                return DevInitViewModelItem.EncryptionType.NoneEncryption;
        }
    }
}

public class ArchivumDevice : INotifyPropertyChanged
{
    private string _name = string.Empty;
    private string _type = string.Empty;
    private string _status = string.Empty;
    private string _portName = string.Empty;
    private long _totalSize;
    private long _usedSize;
    private bool _isConnected;

    public string Name
    {
        get => _name;
        set => SetField(ref _name, value);
    }

    public string Type
    {
        get => _type;
        set => SetField(ref _type, value);
    }

    /// <summary>连接状态文本（本地化，如「已连接 / 未连接」）。</summary>
    public string Status
    {
        get => _status;
        set => SetField(ref _status, value);
    }

    public string PortName
    {
        get => _portName;
        set => SetField(ref _portName, value);
    }

    public long TotalSize
    {
        get => _totalSize;
        set
        {
            if (SetField(ref _totalSize, value))
            {
                OnPropertyChanged(nameof(TotalSizeString));
                OnPropertyChanged(nameof(AvailableSizePercentString));
            }
        }
    }

    public long UsedSize
    {
        get => _usedSize;
        set
        {
            if (SetField(ref _usedSize, value))
            {
                OnPropertyChanged(nameof(UsedSizeString));
                OnPropertyChanged(nameof(AvailableSizePercentString));
            }
        }
    }

    /// <summary>是否已连接（双击连接成功置为 true）。</summary>
    public bool IsConnected
    {
        get => _isConnected;
        set => SetField(ref _isConnected, value);
    }

    public DevInitViewModelItem.EncryptionType EncryptionType { get; set; } =
        DevInitViewModelItem.EncryptionType.NoneEncryption;

    public string TotalSizeString => feature_string.formatSizeToString(TotalSize);

    public string UsedSizeString => feature_string.formatSizeToString(UsedSize);

    //public string AvailableSizePercentString => string.Format("{0:0.00}%",
    //    (UsedSize <= 0 ? 0 : (UsedSize / TotalSize * 100)));

    //public string AvailableSizePercentString => "20%";

    public string AvailableSizePercentString => string.Format("{0:0.00}%",
    (UsedSize <= 0 ? 0 : (UsedSize / TotalSize * 100)));

    public ArchivumDevice()
    {
    }

    public ArchivumDevice(string name, string type, string status, string portName, long totalSize, long usedSize,
        DevInitViewModelItem.EncryptionType encryptionType = DevInitViewModelItem.EncryptionType.NoneEncryption)
    {
        _name = name;
        _type = type;
        _status = status;
        _portName = portName;
        _totalSize = totalSize;
        _usedSize = usedSize;
        EncryptionType = encryptionType;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }
}
