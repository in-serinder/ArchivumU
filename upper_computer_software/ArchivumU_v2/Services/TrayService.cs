using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using ArchivumU_v2.ViewModels;

namespace ArchivumU_v2.Services;

/// <summary>
/// 托盘常驻：右键菜单里能直接看到「已连接设备列表」，点击即唤出主窗口并选中该设备。
/// 菜单用 <see cref="NativeMenu"/>（Avalonia 11 在 Windows 上只支持原生菜单）。
/// </summary>
public sealed class TrayService : IDisposable
{
    private readonly TrayIcon _tray;
    private readonly MainViewModel _vm;
    private readonly Action _showMain;
    private readonly Action _exit;
    private NativeMenu _menu = new();

    public TrayService(MainViewModel vm, Action showMain, Action exit)
    {
        _vm = vm;
        _showMain = showMain;
        _exit = exit;

        BuildMenu();

        _tray = new TrayIcon
        {
            ToolTipText = I18n.T("App.Title"),
            Icon = LoadIcon(),
            IsVisible = true,
            Menu = _menu
        };
        _tray.Clicked += (_, _) => _showMain();

        TrayIcon.SetIcons(Application.Current!, new TrayIcons { _tray });

        _vm.DevicesChanged += OnDevicesChanged;
    }

    private static WindowIcon? LoadIcon()
    {
        try
        {
            using var stream = AssetLoader.Open(new Uri("avares://ArchivumU_v2/Assets/app.ico"));
            return new WindowIcon(stream);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Tray] 图标加载失败: {ex.Message}");
            return null;
        }
    }

    private void OnDevicesChanged()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(Rebuild);
            return;
        }
        Rebuild();
    }

    public void Rebuild()
    {
        BuildMenu();
        _tray.Menu = _menu;
    }

    private void BuildMenu()
    {
        var menu = new NativeMenu();

        var title = new NativeMenuItem("ArchivumU  v2") { IsEnabled = false };
        menu.Add(title);

        var header = new NativeMenuItem(I18n.T("Tray.ConnectedDevices", _vm.Devices.Count(d => d.IsConnected)))
        {
            IsEnabled = false
        };
        menu.Add(header);

        if (_vm.Devices.Count == 0)
        {
            menu.Add(new NativeMenuItem("  " + I18n.T("Tray.NoDevices")) { IsEnabled = false });
        }
        else
        {
            foreach (var dev in _vm.Devices.OrderByDescending(d => d.IsConnected).ThenBy(d => d.Port))
            {
                var mark = dev.IsConnected ? (dev.IsAuthorized ? "●" : "◐") : "○";
                var item = new NativeMenuItem($"  {mark}  {dev.Name}  ·  {dev.Port}")
                {
                    ToolTip = dev.IsConnected ? dev.StatusText : I18n.T("Tray.ClickToConnect")
                };
                var port = dev.Port;
                item.Click += (_, _) =>
                {
                    _showMain();
                    Dispatcher.UIThread.Post(() =>
                    {
                        var target = _vm.Devices.FirstOrDefault(d => d.Port == port);
                        if (target != null) _vm.SelectedDevice = target;
                    });
                };
                menu.Add(item);
            }
        }

        menu.Add(new NativeMenuItemSeparator());
        menu.Add(CreateItem(I18n.T("Tray.ShowMain"), _showMain));
        menu.Add(CreateItem(I18n.T("Tray.RefreshDevices"), () => _ = _vm.RefreshPortsAsync()));
        menu.Add(new NativeMenuItemSeparator());
        menu.Add(CreateItem(I18n.T("Tray.Exit"), _exit));
        menu.Add(new NativeMenuItemSeparator());
        menu.Add(new NativeMenuItem("  " + I18n.T("Tray.Version", _vm.AppVersion)) { IsEnabled = false });

        _menu = menu;
    }

    private static NativeMenuItem CreateItem(string header, Action action)
    {
        var item = new NativeMenuItem(header);
        item.Click += (_, _) => action();
        return item;
    }

    public void Dispose()
    {
        _vm.DevicesChanged -= OnDevicesChanged;
        try
        {
            _tray.IsVisible = false;
            _tray.Dispose();
        }
        catch { }
    }
}
