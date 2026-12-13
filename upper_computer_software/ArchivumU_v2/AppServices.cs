using ArchivumU_v2.Services;
using ArchivumU_v2.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using ArchivumU_v2.ViewModels;

namespace ArchivumU_v2;

/// <summary>
/// 应用级服务容器（单例）。持有串口监听、托盘、通知、主视图模型。
/// </summary>
public sealed class AppServices
{
    public static AppServices? Current { get; private set; }

    private IClassicDesktopStyleApplicationLifetime? _desktop;
    private TrayService? _tray;

    public ConfigStore Store { get; }
    public AccessGuard Guard { get; }
    public DeviceMonitor Monitor { get; }
    public ToastService Toasts { get; } = new();

    public MainViewModel? Main { get; private set; }
    public MainWindow? Window { get; private set; }
    private HotKeyService? _hotKeys;
    private QuickPasteWindow? _quickPaste;

    public AppServices(ConfigStore store, AccessGuard guard)
    {
        Current = this;
        Store = store;
        Guard = guard;
        Monitor = new DeviceMonitor(store) { AutoConnect = store.Settings.AutoConnect };
        Toasts.Enabled = store.Settings.NotifyOnConnect;
    }

    public void Start(IClassicDesktopStyleApplicationLifetime desktop)
    {
        if (Main != null) return;

        _desktop = desktop;
        Main = new MainViewModel(Store, Monitor, Toasts);
        Window = new MainWindow { DataContext = Main };

        Toasts.OnActivate = () => Window.ShowFromTray();
        _tray = new TrayService(Main, () => Window.ShowFromTray(), Exit);

        AutoStartService.EnsureCurrent();
        Monitor.Start();
        ApplyHotKeySettings();

        if (!Store.Settings.StartMinimized)
            Window.Show();

        CheckCh340Driver();
    }

    /// <summary>设置改动后统一生效（监听开关、通知开关）+ 落盘。</summary>
    public void ApplySettings()
    {
        Monitor.AutoConnect = Store.Settings.AutoConnect;
        Toasts.Enabled = Store.Settings.NotifyOnConnect;
        ApplyHotKeySettings();
        Store.Save();
    }

    /// <summary>
    /// CH340 驱动监测：没装且随程序带了安装器 → 弹窗询问（用户拒绝过就不再问）。
    /// 用户点了「安装」后在驱动安装器退出时提示重新插拔设备。
    /// </summary>
    private async void CheckCh340Driver()
    {
        try
        {
            if (Store.Settings.Ch340Prompted || Ch340DriverService.IsInstalled()) return;
            if (Ch340DriverService.BundledInstallerPath() == null || Window == null) return;

            var confirm = new Views.ConfirmWindow(
                Services.I18n.T("Ch340.Title"),
                Services.I18n.T("Ch340.Msg"),
                Services.I18n.T("Common.Install"));
            var install = await confirm.ShowDialog<bool>(Window);

            if (!install)
            {
                Store.Settings.Ch340Prompted = true;   // 拒绝过就不再弹，菜单里仍有手动入口
                Store.Save();
                return;
            }

            LaunchCh340Installer();
        }
        catch (Exception ex)
        {
            Services.HotKeyService.Log("CheckCh340Driver: " + ex);
        }
    }

    /// <summary>运行随程序分发的 ch341ser.exe（UAC 提权），退出后提示重插设备。</summary>
    public async void LaunchCh340Installer()
    {
        try
        {
            var path = Services.Ch340DriverService.BundledInstallerPath();
            if (path == null || Window == null)
            {
                Toasts.Notify("CH340", Services.I18n.T("QuickPaste.LoadFail"), false);
                return;
            }

            var psi = new System.Diagnostics.ProcessStartInfo(path)
            {
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = System.IO.Path.GetDirectoryName(path)!,
            };
            var proc = System.Diagnostics.Process.Start(psi);
            if (proc == null) return;

            await proc.WaitForExitAsync();

            if (Services.Ch340DriverService.IsInstalled())
            {
                Toasts.Notify(Services.I18n.T("Ch340.InstallDone"),
                    Services.I18n.T("Ch340.InstallDoneMsg"), true);
                _ = Monitor.ScanNowAsync();
            }
            else
            {
                Toasts.Notify(Services.I18n.T("Common.Install"),
                    Services.I18n.T("Ch340.NotInstalledYet"), false);
            }
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // 用户在 UAC 里取消：不算错误，静默即可
        }
        catch (Exception ex)
        {
            Services.HotKeyService.Log("LaunchCh340Installer: " + ex);
        }
    }

    /// <summary>重启应用（语言切换用）：新进程带 --restart，会等旧实例释放单例锁。</summary>
    public void RestartApp()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return;
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe) { Arguments = "--restart" });
        }
        catch (Exception ex)
        {
            Services.HotKeyService.Log("RestartApp: " + ex);
        }
        Exit();
    }

    /// <summary>快速粘贴全局热键：按当前设置重新装配。</summary>
    public void ApplyHotKeySettings()
    {
        _hotKeys ??= new HotKeyService();
        _hotKeys.Apply(Store.Settings.QuickPasteEnabled, Store.Settings.QuickPasteHotKey, ShowQuickPaste);
    }

    /// <summary>热键召唤快速粘贴窗口（再次按热键 = 隐藏）。</summary>
    public void ShowQuickPaste()
    {
        try
        {
            if (Main == null) return;
            _quickPaste ??= new QuickPasteWindow(Main);

            if (_quickPaste.IsVisible) { _quickPaste.Hide(); return; }

            // 出现在主窗口附近，别飘到屏幕外
            if (Window != null)
            {
                _quickPaste.WindowStartupLocation = WindowStartupLocation.Manual;
                _quickPaste.Position = new PixelPoint(Window.Position.X + 120, Window.Position.Y + 120);
            }
            // RefreshAndShow 里会重建设备列表 —— 主窗口刚解锁的状态才能同步过来
            _quickPaste.RefreshAndShow();
        }
        catch (Exception ex)
        {
            // 热键回调跑在 UI 线程上，这里抛异常等于整个应用闪退，必须兜住
            Services.HotKeyService.Log("ShowQuickPaste: " + ex);
            Toasts.Notify("快速粘贴异常", ex.Message, false);
        }
    }

    /// <summary>彻底退出（托盘菜单 / 关闭窗口且未启用托盘常驻时调用）。</summary>
    public void Exit()
    {
        try { Monitor.Dispose(); } catch { }
        try { _hotKeys?.Dispose(); } catch { }
        try { _tray?.Dispose(); } catch { }
        try { _desktop?.Shutdown(); } catch { }
    }
}
