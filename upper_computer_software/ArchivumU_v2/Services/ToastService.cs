using Avalonia.Threading;
using ArchivumU_v2.Views;

namespace ArchivumU_v2.Services;

/// <summary>
/// 通知服务：右下角弹窗 + 点击回到主窗口。
/// 同一时刻最多保留 3 条，避免刷屏。
/// </summary>
public sealed class ToastService : INotifier
{
    private const int MaxVisible = 3;

    private readonly List<ToastWindow> _active = new();

    /// <summary>点击通知时触发（通常是显示主窗口）。</summary>
    public Action? OnActivate { get; set; }

    /// <summary>是否启用弹窗（设置里可关）。</summary>
    public bool Enabled { get; set; } = true;

    public void Notify(string title, string message, bool success = true)
    {
        if (!Enabled) return;

        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => Notify(title, message, success));
            return;
        }

        while (_active.Count >= MaxVisible)
        {
            var oldest = _active[0];
            _active.RemoveAt(0);
            try { oldest.Close(); } catch { }
        }

        var toast = new ToastWindow(title, message, success, () => OnActivate?.Invoke());
        toast.Closed += (_, _) => _active.Remove(toast);

        _active.Add(toast);
        toast.SetSlot(_active.Count - 1);
        toast.Show();
    }
}
