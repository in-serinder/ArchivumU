using System;
using System.Collections.Generic;
using System.Diagnostics;
using ArchivumU.Models;
using ArchivumU.Services;
using ArchivumU.ViewModels;
using ArchivumU.Views.Components;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;

namespace ArchivumU.Views;

public partial class DevInitWindow : Window
{
    // 强类型快捷获取VM
    public DevInitViewModel? Vm => DataContext as DevInitViewModel;
    private DevBaseInfo DevBaseInfo = null;
    public bool isNonInit = false;

    public DevInitWindow()
    {
        InitializeComponent();
        // 无参构造默认创建空VM
        DataContext = new DevInitViewModel();
    }
    


    public DevInitWindow(string Portname)
    {
        InitializeComponent();
        // 正确：实例化ViewModel并赋值给DataContext
        DataContext = new DevInitViewModel(Portname);

        // 判空防止异常
        if (Vm != null)
        {
            Vm.Item.Portname = Portname;
            Vm.Title = $"{Vm.I18n.InitDev}:{Vm.Item.Portname}";
        }


        //初始化进入时第一个检查
        CBINITCOMBO.SelectedIndex = 0;
        CBINITCOMBO_OnDropDownClosed(null, null);
    }

    private void BTNDICancel_OnClick(object? sender, RoutedEventArgs e)
    {
        Close();
    }

    private async void CBINITCOMBO_OnDropDownClosed(object? sender, EventArgs e)
    {   
        //预执行 解决缓冲区滞后问题
        await Vm.SerialObjectHelperModel.QuickSendCommand(Vm.Item.Portname, AT_CMDTXHelperModel.AT_INFO());        Vm.Title = $"{Vm.I18n.InitDev}:{Vm.Item.Portname}";
        var (ret, dev_check) =
            await Vm.SerialObjectHelperModel.QuickSendCommand(Vm.Item.Portname, AT_CMDTXHelperModel.AT_INFO());
        DevBaseInfo devinfo = AT_CMDRXPeaserHelperModel.ParseInfoResponse(dev_check);

        DevBaseInfo = devinfo;

        if (ret && devinfo != null)
        {
            Vm.Item.FirmWareVersion = devinfo.FirmwareVersion;

            // 可以判断设备是否已初始化
            if (devinfo.DeviceName != null)
            {
                // 已初始化设备 把所有设置禁用
                TBINITNAME.IsEnabled = false;
                CBENABLEPASSWORD.IsEnabled = false;
                CBINITENCRYPTALGO.IsEnabled = false;
                // 配置获取已初始化设备的配置
                Vm.Item.DevName = devinfo.DeviceName;
                Vm.Item.EnablePassword = devinfo.PasswordStatus;
                Vm.Item.Password = "Unknown";
                Vm.Item.EncryptionAlgorithm = DeviceListViewModel.Instance.FormatEncryptionType(devinfo.EncryptionType);
                Debug.WriteLine($"设备名: {devinfo.DeviceName}");
                // 说明：设备名 / 密码 / 加密算法都是「初始化时一次性写死」的，
                // 固件没有 AT+SET 这类修改指令，所以已初始化状态下只做展示、不允许改。
                // 想改必须先清空设备（存储块 → 格式化设备，或发 AT+INIT 重新初始化），
                // 否则用户会以为在这里选了 AES128 就会生效 —— 实际什么都不会发生。
                Vm.Item.FirmWareVersion =
                    $"{devinfo.DeviceName}@{devinfo.FirmwareVersion} (已初始化 · 改参数需先格式化设备)";
                isNonInit = false;
            }
            else
            {
                TBINITNAME.IsEnabled = true;
                CBENABLEPASSWORD.IsEnabled = true;
                CBINITENCRYPTALGO.IsEnabled = true;
                // 未初始化设备
                Debug.WriteLine("设备未初始化");
                isNonInit = true;
            }
        }
        else
        {
            Vm.Item.FirmWareVersion = "Err Not ArchivumU Device OR Port Used";
        }
    }

    public string EncryptTypeToString(DevInitViewModelItem.EncryptionType type)
    {
        return type switch
        {
            DevInitViewModelItem.EncryptionType.NoneEncryption => "NON",
            DevInitViewModelItem.EncryptionType.AES128 => "AES128",
            DevInitViewModelItem.EncryptionType.XOR => "XOR",
            DevInitViewModelItem.EncryptionType.Caesar => "CAESAR",
            DevInitViewModelItem.EncryptionType.RC4 => "RC4",
            _ => "NON"
        };
    }

    private async void BTNDIInit_OnClick(object? sender, RoutedEventArgs e)
    {
        string init_result = "";
        (bool ret_newinfo, string dev_check) = await Vm.SerialObjectHelperModel.QuickSendCommand(Vm.Item.Portname, AT_CMDTXHelperModel.AT_INFO());
        DevBaseInfo devinfo_new = AT_CMDRXPeaserHelperModel.ParseInfoResponse(dev_check);
        //初始化前检查是否是ArchivumU设备且未初始化
        if (isNonInit)
        {
            //初始化流程
            var password = Vm.Item.EnablePassword ? Vm.Item.Password : "";
            (bool ret, string result) = await Vm.SerialObjectHelperModel.QuickSendCommand(Vm.Item.Portname,
                AT_CMDTXHelperModel.AT_INIT(Vm.Item.DevName, Vm.Item.EnablePassword, password,
                    Vm.Item.EncryptionAlgorithm));
            Debug.WriteLine(result);

            // 固件 AT+INIT 成功时回 RESULT+0（见 CMD.md 2.1 节）；
            // 这里原来只认 DATA+OK，导致初始化明明成功却被判成失败。
            // 两种都接受，兼容历史行为。
            bool initOk = ret &&
                          (result.Contains("RESULT+0") || result.Contains("DATA+OK"));
            if (initOk)
            {
                Vm.Item.FirmWareVersion = "Init Success";
                isNonInit = false;

                

                var storageInfo = new StorageInfo()
                {
                    TotalSize = DevBaseInfo.TotalSize,
                    UsedSize = 0
                };
                ConfigJsonService.Instance.AddDevice(new DeviceConfig()
                {
                    Name = DevBaseInfo.DeviceName,
                    Port = Vm.Item.Portname,
                    EncryptionMode = EncryptTypeToString(Vm.Item.EncryptionAlgorithm),
                    Storage = storageInfo
                });
                // ★ 之前只写了 device_list.json，没有刷新内存里的 DeviceList，
                //   于是「提示添加成功」但列表依旧空白 —— 列表只在
                //   DeviceListViewModel.RefuseDevice() 里才会从配置文件重建。
                DeviceListViewModel.Instance.RefuseDevice();
                Close();
                return;
            }
  
            
            //当设备为格式化设备时候
            //报错时呼出错误窗口
            InfoDialogViewModel.Show(InfoDialogViewModel.InfoType.Error, "Init Failed", $"Init Result: {result} \n  Please Check {Vm.Item.Portname} Is Used By Other Process");
            return;
        }
        //已初始化设备进行直接添加
        if(ret_newinfo && devinfo_new != null)
        {
            Debug.WriteLine($"添加已初始化设备: {devinfo_new.DeviceName} {devinfo_new.FirmwareVersion} {devinfo_new.TotalSize} {devinfo_new.EncryptionType} {devinfo_new.AccessCount} {devinfo_new.PasswordStatus}");
            var storageInfo = new StorageInfo()
            {
                TotalSize = devinfo_new.TotalSize,
                UsedSize = 0
            };
            ConfigJsonService.Instance.AddDevice(new DeviceConfig()
            {
                Name = devinfo_new.DeviceName,
                Port = Vm.Item.Portname,
                EncryptionMode = devinfo_new.EncryptionType,
                Storage = storageInfo
            });
            // 同上：写完配置必须重建列表，否则界面看不到这台设备。
            // 注意 AddDevice 内部有去重（同名或同端口会返回 false），
            // 所以这里不判断返回值 —— 即使配置里已存在，刷新后也能看到它。
            DeviceListViewModel.Instance.RefuseDevice();
            Close();
            return;
        }
        // 走到这里说明「没读到有效的 INFO 回包」，原来的文案是
        // "Already Init And Join DeviceList"，会让人以为是重复添加，
        // 实际更常见的原因是解析失败（回包被噪声污染）或串口被占用。
        var raw = dev_check ?? "";
        if (raw.Length > 160) raw = raw.Substring(0, 160) + "...";
        InfoDialogViewModel.Show(InfoDialogViewModel.InfoType.Error, "Add Device Failed",
            $"未能从 {Vm.Item.Portname} 获取有效设备信息。\n" +
            $"请确认串口未被其它程序占用（如串口助手 / STC-ISP）。\n" +
            $"原始回包：{raw}");
        
        DeviceListViewModel.Instance.RefuseDevice();
        Close();
    }

    private void CBENABLEPASSWORD_OnClick(object? sender, RoutedEventArgs e)
    {
        if (CBENABLEPASSWORD.IsChecked == true)
        {
            Vm.Item.EnablePassword = true;
        }
        else
        {
            Vm.Item.EnablePassword = false;
        }
    }
}