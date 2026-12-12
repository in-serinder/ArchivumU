using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using ArchivumU_v2.Services;

namespace ArchivumU_v2.Views;

/// <summary>本机访问口令窗口：首次启动设置，之后每次解锁（可用「记住 30 天」跳过）。</summary>
public partial class UnlockWindow : Window
{
    private readonly AccessGuard _guard;
    private readonly bool _setupMode;

    public bool Succeeded { get; private set; }

    public UnlockWindow() : this(new AccessGuard()) { }

    public UnlockWindow(AccessGuard guard)
    {
        InitializeComponent();
        _guard = guard;
        _setupMode = !guard.IsConfigured;

        if (_setupMode)
        {
            ModeHint.Text = "首次使用 · 设置本机访问口令";
            DescriptionText.Text = "口令用于保护本机上保存的设备清单与操作记录，不会写入设备。";
            Pwd2Box.IsVisible = true;
            SubmitBtn.Content = "设置并进入";
        }
        else
        {
            ModeHint.Text = "请输入本机访问口令";
            SubmitBtn.Content = "解锁";
        }

        Opened += (_, _) => PwdBox.Focus();
    }

    private void OnSubmit(object? sender, RoutedEventArgs e)
    {
        ErrorText.IsVisible = false;
        var pwd = PwdBox.Text ?? "";

        if (_setupMode)
        {
            var pwd2 = Pwd2Box.Text ?? "";
            if (pwd != pwd2)
            {
                ShowError("两次输入的口令不一致");
                return;
            }
            if (!_guard.Setup(pwd, out var err))
            {
                ShowError(err);
                return;
            }
        }
        else
        {
            if (!_guard.Verify(pwd, out var err))
            {
                ShowError(err.Length > 0 ? err : "口令不正确");
                return;
            }
        }

        if (RememberCheck.IsChecked == true) _guard.Remember();
        else _guard.ClearRemember();

        Succeeded = true;
        Close(true);
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) OnSubmit(sender, new RoutedEventArgs());
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.IsVisible = true;
    }
}
