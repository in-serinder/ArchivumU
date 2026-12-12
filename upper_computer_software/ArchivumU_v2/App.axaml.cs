using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using ArchivumU_v2.Services;
using ArchivumU_v2.Views;

namespace ArchivumU_v2;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // 托盘常驻：窗口关闭不等于退出，必须显式 Shutdown。
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            var store = new ConfigStore();
            store.Load();
            I18n.Initialize(store.Settings.Language);

            var guard = new AccessGuard();
            var services = new AppServices(store, guard);

            if (guard.IsConfigured && guard.TryAutoUnlock())
            {
                services.Start(desktop);
            }
            else
            {
                var unlock = new UnlockWindow(guard);
                unlock.Closed += (_, _) =>
                {
                    if (unlock.Succeeded) services.Start(desktop);
                    else desktop.Shutdown();
                };
                desktop.MainWindow = unlock;
                unlock.Show();
            }
        }

        base.OnFrameworkInitializationCompleted();
    }
}
