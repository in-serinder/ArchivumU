using Avalonia.Controls;
using Avalonia.Interactivity;
using ArchivumU_v2.Services;
using ArchivumU_v2.ViewModels;

namespace ArchivumU_v2.Views;

public partial class MainWindow : Window
{
    private bool _trayHintShown;

    public MainWindow()
    {
        InitializeComponent();
    }

    private MainViewModel? Vm => DataContext as MainViewModel;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        SyncSettingsToUi();
    }

    private void SyncSettingsToUi()
    {
        // 内联设置项已移入 SettingsWindow；这里保留空实现以便 DataContext 切换钩子不变
    }

    // ------------------------------------------------------------ 窗口行为
    public void ShowFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
    }

    private void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        var vm = Vm;
        if (vm == null) return;

        if (vm.Settings.CloseToTray)
        {
            e.Cancel = true;
            Hide();
            if (!_trayHintShown)
            {
                _trayHintShown = true;
                vm.Notify("ArchivumU 仍在后台运行",
                    "窗口已最小化到托盘。右键托盘图标可以直接切换设备，或选择「退出」。", true);
            }
            return;
        }

        AppServices.Current?.Exit();
    }

    private void OnHideToTray(object? sender, RoutedEventArgs e) => Hide();

    // ------------------------------------------------------------ 设备
    private async void OnScanPorts(object? sender, RoutedEventArgs e)
    {
        if (Vm != null) await Vm.RefreshPortsAsync();
    }

    private async void OnManualConnect(object? sender, RoutedEventArgs e)
    {
        var dialog = new PortPickerWindow();
        var ok = await dialog.ShowDialog<bool>(this);
        if (ok && !string.IsNullOrWhiteSpace(dialog.SelectedPort) && Vm != null)
            await Vm.ConnectPortAsync(dialog.SelectedPort!);
    }

    private async void OnShowHistory(object? sender, RoutedEventArgs e)
    {
        if (Vm == null) return;
        var dialog = new HistoryWindow(Vm.Store);
        var ok = await dialog.ShowDialog<bool>(this);
        if (ok && !string.IsNullOrWhiteSpace(dialog.SelectedPort))
            await Vm.ConnectPortAsync(dialog.SelectedPort!);
    }

    private async void OnRefresh(object? sender, RoutedEventArgs e)
    {
        if (Vm != null) await Vm.RefreshAsync();
    }

    private void OnDisconnect(object? sender, RoutedEventArgs e) => Vm?.DisconnectSelected();

    private async void OnUnlock(object? sender, RoutedEventArgs e)
    {
        var vm = Vm;
        var dev = vm?.SelectedDevice;
        if (vm == null || dev == null) return;

        var dialog = new PasswordPromptWindow(dev.Name);
        var ok = await dialog.ShowDialog<bool>(this);
        if (!ok) return;

        await vm.UnlockAsync(dialog.Password, dialog.Remember);
    }

    private async void OnInitDevice(object? sender, RoutedEventArgs e)
    {
        var vm = Vm;
        var dev = vm?.SelectedDevice;
        if (vm == null || dev == null) return;

        var dialog = new InitDeviceWindow(string.IsNullOrWhiteSpace(dev.Name) ? "ArchivumU" : dev.Name,
            reinitialize: false,
            supportsGcm: dev.Session != null && BinaryApi.ProtoMinorOf(dev.Session) >= 2);
        var ok = await dialog.ShowDialog<bool>(this);
        if (!ok) return;

        await vm.InitDeviceAsync(dialog.DeviceName, dialog.Password, dialog.Algorithm,
                                  dialog.Chip0, dialog.Chip1);
    }

    // ------------------------------------------------------------ 设备维护
    private void OnInstallCh340(object? sender, RoutedEventArgs e)
    {
        AppServices.Current?.LaunchCh340Installer();
    }

    // ------------------------------------------------------------ 备份 / 恢复

    private async void OnExportBackup(object? sender, RoutedEventArgs e)
    {
        var vm = Vm;
        var dev = vm?.SelectedDevice;
        if (vm == null || dev?.Session is not { IsOpen: true, IsAuthorized: true }) return;

        var dlg = new BackupExportWindow();
        if (!await dlg.ShowDialog<bool>(this)) return;

        var suggested = $"ArchivumU_{dev.Name}_{DateTime.Now:yyyyMMdd_HHmm}.archups";
        foreach (var c in Path.GetInvalidFileNameChars()) suggested = suggested.Replace(c, '_');

        var sp = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (sp == null) return;
        var file = await sp.SaveFilePickerAsync(new Avalonia.Platform.Storage.FilePickerSaveOptions
        {
            Title = "选择备份保存位置",
            SuggestedFileName = suggested,
            DefaultExtension = "archups",
            FileTypeChoices = new[]
            {
                new Avalonia.Platform.Storage.FilePickerFileType("ArchivumU 备份 (.archups)")
                {
                    Patterns = new[] { "*.archups" }
                },
            },
        });
        if (file == null) return;

        await vm.ExportBackupAsync(file.Path.LocalPath, dlg.Encrypt, dlg.Password);
    }

    private async void OnRestoreBackup(object? sender, RoutedEventArgs e)
    {
        var vm = Vm;
        if (vm?.SelectedDevice == null) return;

        var sp = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (sp == null) return;
        var files = await sp.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
        {
            Title = "选择备份文件",
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new Avalonia.Platform.Storage.FilePickerFileType("ArchivumU 备份 (.archups)")
                {
                    Patterns = new[] { "*.archups" }
                },
                new Avalonia.Platform.Storage.FilePickerFileType("所有文件")
                {
                    Patterns = new[] { "*.*" }
                },
            },
        });
        if (files == null || files.Count == 0) return;
        var path = files[0].Path.LocalPath;

        // 加密备份要先要密码
        string? pwd = null;
        var encrypted = BackupService.LooksEncrypted(path);
        if (encrypted)
        {
            var pwdDlg = new PasswordPromptWindow("备份文件", "该备份文件已加密，输入创建它时设置的备份密码。", false);
            if (!await pwdDlg.ShowDialog<bool>(this)) return;
            pwd = pwdDlg.Password;
        }

        var nl = (char)10;
        var confirm = new ConfirmWindow("恢复备份",
            "将把备份内容恢复到「" + vm.SelectedDevice.Name + "」（" + vm.SelectedDevice.Port + "）。" + nl
            + "同名分组会被复用；同名凭据会被覆盖为备份内容。" + nl
            + "恢复完成后，凭据按本设备当前的加密算法重新加密。", "恢复");
        if (!await confirm.ShowDialog<bool>(this)) return;

        await vm.RestoreBackupAsync(path, pwd);
    }

    private async void OnDefragDevice(object? sender, RoutedEventArgs e)
    {
        var vm = Vm;
        if (vm?.SelectedDevice == null) return;
        if (!vm.CanEdit)
        {
            vm.Notify("无法整理", "请先解锁设备", false);
            return;
        }
        await vm.DefragAsync();
    }

    private async void OnFormatDevice(object? sender, RoutedEventArgs e)
    {
        var vm = Vm;
        var dev = vm?.SelectedDevice;
        if (vm == null || dev == null) return;
        if (!vm.CanEdit)
        {
            vm.Notify("无法格式化", "请先解锁设备", false);
            return;
        }

        var confirm = new ConfirmWindow("格式化数据",
            $"将清空「{dev.Name}」（{dev.Port}）上的全部分组与凭据。\n"
            + "只会清数据：设备名称、密码与加密算法都会保留。\n"
            + "如果要同时修改密码或换加密算法，请用「更多 → 重新初始化」。\n"
            + "此操作不可撤销。", "格式化");
        if (!await confirm.ShowDialog<bool>(this)) return;

        await vm.FormatAsync();
    }

    /// <summary>
    /// 重新初始化：清空数据并重写名称 / 密码 / 加密算法。
    ///
    /// 为什么需要单独一个入口：固件的 FORMAT 只清数据区，设备名称、密码摘要和 enc
    /// 都留在配置区；所以「格式化」之后既改不了密码，也换不了加密方式。
    /// 只有 INIT 能改这三样，而 INIT 会清空数据 —— 这个取舍必须在界面上说清楚。
    /// </summary>
    private async void OnReinitDevice(object? sender, RoutedEventArgs e)
    {
        var vm = Vm;
        var dev = vm?.SelectedDevice;
        if (vm == null || dev == null) return;

        if (!dev.IsInitialized)
        {
            // 还没初始化过：直接复用普通初始化流程
            OnInitDevice(sender, e);
            return;
        }

        if (!vm.CanEdit)
        {
            vm.Notify("无法重新初始化", "请先解锁设备（覆盖设备设置需要密码）", false);
            return;
        }

        var dlg = new InitDeviceWindow(dev.Name, reinitialize: true,
            chip0: dev.Chip0Code, chip1: dev.Chip1Code,
            algo: LowCrypto.Parse(dev.Encryption),
            supportsGcm: dev.Session != null && BinaryApi.ProtoMinorOf(dev.Session) >= 2);
        if (!await dlg.ShowDialog<bool>(this)) return;

        await vm.InitDeviceAsync(dlg.DeviceName, dlg.Password, dlg.Algorithm,
                                 dlg.Chip0, dlg.Chip1);
    }

    private async void OnCloneDevice(object? sender, RoutedEventArgs e)
    {
        var vm = Vm;
        if (vm == null) return;
        if (vm.SelectedDevice?.IsAuthorized != true)
        {
            vm.Notify("无法克隆", "请先解锁源设备", false);
            return;
        }

        var win = new CloneWindow(vm);
        await win.ShowDialog<bool>(this);
    }

    // ------------------------------------------------------------ 分组
    private async void OnAddBlock(object? sender, RoutedEventArgs e)
    {
        var vm = Vm;
        if (vm == null || !vm.CanEdit) return;

        var dialog = new BlockEditWindow(I18n.T("Block.TitleNew"), "");
        if (await dialog.ShowDialog<bool>(this) && dialog.Result is { Length: > 0 } name)
            await vm.AddBlockAsync(name);
    }

    private async void OnRenameBlock(object? sender, RoutedEventArgs e)
    {
        var vm = Vm;
        var block = vm?.SelectedBlock;
        if (vm == null || block == null) return;

        var dialog = new BlockEditWindow(I18n.T("Block.RenameTitle"), block.Name);
        if (await dialog.ShowDialog<bool>(this) && dialog.Result is { Length: > 0 } name && name != block.Name)
            await vm.RenameBlockAsync(block, name);
    }

    private async void OnDeleteBlock(object? sender, RoutedEventArgs e)
    {
        var vm = Vm;
        var block = vm?.SelectedBlock;
        if (vm == null || block == null) return;

        var confirm = new ConfirmWindow("删除分组",
            $"确定要删除分组「{block.Name}」吗？该分组下的凭据会一并删除，且不会回收存储空间（设备端暂未实现碎片整理）。",
            "删除分组");
        if (!await confirm.ShowDialog<bool>(this)) return;
        await vm.DeleteBlockAsync(block);
    }

    // ------------------------------------------------------------ 凭据
    private async void OnAddKey(object? sender, RoutedEventArgs e)
    {
        var vm = Vm;
        var block = vm?.SelectedBlock;
        if (vm == null || block == null || !vm.CanEdit) return;

        var dialog = new KeyEditWindow(block.Name, null, null, block.Name, vm.SelectedDevice?.Session);
        if (!await dialog.ShowDialog<bool>(this)) return;

        var (ok, message) = await vm.SaveKeyAsync(block, null, dialog.ResultKey, dialog.ResultValue);
        if (!ok) vm.Notify("保存失败", message, false);
    }

    private async void OnEditKey(object? sender, RoutedEventArgs e)
    {
        var vm = Vm;
        var block = vm?.SelectedBlock;
        if (vm == null || block == null) return;
        if ((sender as Control)?.DataContext is not KeyEntryViewModel kv) return;

        var exact = await vm.GetExactValueAsync(kv) ?? kv.Value;
        var dialog = new KeyEditWindow(block.Name, kv.Key, exact, block.Name, vm.SelectedDevice?.Session);
        if (!await dialog.ShowDialog<bool>(this)) return;

        var (ok, message) = await vm.SaveKeyAsync(block, kv.Key, dialog.ResultKey, dialog.ResultValue);
        if (!ok) vm.Notify("保存失败", message, false);
    }

    private async void OnRevealKey(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is KeyEntryViewModel kv && Vm != null)
            await Vm.ToggleRevealAsync(kv);
    }

    private async void OnCopyKey(object? sender, RoutedEventArgs e)
    {
        if (Vm == null) return;
        if ((sender as Control)?.DataContext is not KeyEntryViewModel kv) return;

        var value = await Vm.GetExactValueAsync(kv);
        if (value == null)
        {
            Vm.Notify("复制失败", "无法从设备读取该凭据的值", false);
            return;
        }

        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard == null)
        {
            Vm.Notify("复制失败", "系统剪贴板不可用", false);
            return;
        }
        await clipboard.SetTextAsync(value);
        Vm.Notify("已复制", $"「{kv.Key}」的值已复制到剪贴板", true);
    }

    private async void OnDeleteKey(object? sender, RoutedEventArgs e)
    {
        var vm = Vm;
        if (vm == null) return;
        if ((sender as Control)?.DataContext is not KeyEntryViewModel kv) return;

        var confirm = new ConfirmWindow("删除凭据",
            $"确定要删除凭据「{kv.Key}」吗？此操作不可撤销。", "删除");
        if (!await confirm.ShowDialog<bool>(this)) return;
        await vm.DeleteKeyAsync(kv);
    }

    // ------------------------------------------------------------ 设置
    private async void OnOpenSettings(object? sender, RoutedEventArgs e)
    {
        var dlg = new SettingsWindow();
        dlg.HistoryRequested += () => OnShowHistory(this, new RoutedEventArgs());
        await dlg.ShowDialog<bool>(this);
        // 设置窗口自己已落盘并 ApplySettings；热键变化也由 ApplySettings 重新装配
    }
}
