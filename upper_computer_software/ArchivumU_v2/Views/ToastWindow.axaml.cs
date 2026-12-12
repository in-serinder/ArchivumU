using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Transformation;
using Avalonia.Threading;

namespace ArchivumU_v2.Views;

/// <summary>
/// 仿 Windows 通知的轻量弹窗（Avalonia 11 的 TrayIcon 已没有气泡通知 API，
/// 自绘一个反而更可控：位置、堆叠、点击返回主窗口都能自己决定）。
/// </summary>
public partial class ToastWindow : Window
{
    private readonly DispatcherTimer _timer;
    private readonly Action? _onClick;
    private int _slot;
    private bool _closing;

    public ToastWindow() : this("通知", "", true, null) { }

    public ToastWindow(string title, string message, bool success, Action? onClick)
    {
        InitializeComponent();
        _onClick = onClick;

        TitleText.Text = title;
        MessageText.Text = message;

        if (success)
        {
            Glyph.Text = "✓";
            Glyph.Foreground = new SolidColorBrush(Color.Parse("#3DDC97"));
            GlyphBadge.Background = new SolidColorBrush(Color.Parse("#1B3229"));
        }
        else
        {
            Glyph.Text = "!";
            Glyph.Foreground = new SolidColorBrush(Color.Parse("#F5A524"));
            GlyphBadge.Background = new SolidColorBrush(Color.Parse("#332912"));
        }

        Transitions = new Transitions
        {
            new DoubleTransition
            {
                Property = OpacityProperty,
                Duration = TimeSpan.FromMilliseconds(160),
                Easing = new CubicEaseOut()
            }
        };

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(5600) };
        _timer.Tick += (_, _) => CloseAnimated();
    }

    /// <summary>从下往上第几个（0 = 最下面）。</summary>
    public void SetSlot(int slot) => _slot = slot;

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        PositionAtCorner();
        // SizeToContent="Height" 的实际高度要在布局完成后才准，
        // OnOpened 时 Bounds 还是默认值（实测 866 DIP），只算一次会定位到半屏 —— 布局后再校两次
        DispatcherTimer.RunOnce(PositionAtCorner, TimeSpan.FromMilliseconds(60));
        DispatcherTimer.RunOnce(PositionAtCorner, TimeSpan.FromMilliseconds(160));
        Opacity = 1;
        _timer.Start();
    }

    private void PositionAtCorner()
    {
        var screen = Screens.Primary ?? (Screens.All.Count > 0 ? Screens.All[0] : null);
        if (screen == null) return;

        var wa = screen.WorkingArea;
        var scale = screen.Scaling <= 0 ? 1.0 : screen.Scaling;

        // ★ 关键：WorkingArea 是 DIP（逻辑像素），而 Window.Position 是设备像素。
        //   不乘 scale 的话，150% 缩放下 y 只有真实位置的一半多一点 —— 表现为
        //   "弹窗出现在屏幕右侧随机高度甚至偏上半屏"。
        var waDevX = (int)(wa.X * scale);
        var waDevY = (int)(wa.Y * scale);
        var waDevW = (int)(wa.Width * scale);
        var waDevH = (int)(wa.Height * scale);

        var width = (int)((Bounds.Width > 0 ? Bounds.Width : Width) * scale);
        var height = (int)((Bounds.Height > 0 ? Bounds.Height : 110) * scale);
        var gap = (int)(10 * scale);

        var x = waDevX + waDevW - width - gap;
        var y = waDevY + waDevH - height - gap - _slot * (height + gap / 2);

        // 防止超出屏幕顶部
        if (y < waDevY + gap) y = waDevY + gap;

        Position = new PixelPoint(x, y);
        Services.HotKeyService.Log(
            $"toast pos scale={scale} wa=({wa.X},{wa.Y},{wa.Width},{wa.Height}) dev=({waDevX},{waDevY},{waDevW},{waDevH}) -> ({x},{y}) size={width}x{height}");
    }

    private void CloseAnimated()
    {
        if (_closing) return;
        _closing = true;
        _timer.Stop();
        Opacity = 0;
        DispatcherTimer.RunOnce(() =>
        {
            try { Close(); } catch { }
        }, TimeSpan.FromMilliseconds(180));
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => CloseAnimated();

    private void OnRootPressed(object? sender, Avalonia.Input.PointerPressedEventArgs e)
    {
        _onClick?.Invoke();
        CloseAnimated();
    }
}
