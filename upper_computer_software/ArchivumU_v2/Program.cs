using System;
using System.Threading;
using Avalonia;

namespace ArchivumU_v2;

internal static class Program
{
    /// <summary>
    /// 单实例守卫。
    ///
    /// 为什么必须有：串口是独占资源。用户双击两次图标（或上一次没退干净）时，
    /// 第二个实例会抢不到 COM 口，表现成「设备一直显示未连接」，
    /// 而真正的那个实例在后台正常跑 —— 这种问题极难往「多开」上想。
    /// </summary>
    private const string MutexName = @"Global\ArchivumU_v2_SingleInstance";

    [STAThread]
    public static void Main(string[] args)
    {
        // 语言切换会带 --restart 重启：新实例要等旧实例退出、释放单例锁后再接管
        var waitTries = args.Contains("--restart") ? 40 : 1;

        Mutex? mutex = null;
        bool isFirst = false;
        for (var i = 0; i < waitTries; i++)
        {
            mutex = new Mutex(initiallyOwned: true, MutexName, out isFirst);
            if (isFirst) break;
            mutex.Dispose();          // 已有实例在跑：等一会再试（语言重启场景）
            Thread.Sleep(300);
        }

        if (!isFirst || mutex == null)
        {
            // 已有实例在跑：直接退出，让已经开着的那个继续持有串口。
            // 这里不弹窗（后台常驻场景下弹窗反而更烦），静默退出即可。
            return;
        }

        try
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        finally
        {
            try { mutex.ReleaseMutex(); } catch { /* 非持有线程释放，忽略 */ }
        }
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();
}
