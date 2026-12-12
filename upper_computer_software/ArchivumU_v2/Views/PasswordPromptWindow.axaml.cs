using Avalonia.Controls;
using ArchivumU_v2.Services;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace ArchivumU_v2.Views;

public partial class PasswordPromptWindow : Window
{
    public string Password { get; private set; } = "";
    public bool Remember { get; private set; }

    public PasswordPromptWindow() : this("") { }

    public PasswordPromptWindow(string deviceName) : this(deviceName, null, true) { }

    /// <summary>通用密码输入框：deviceName 也可传「备份文件」等非设备语境，hint 覆盖默认文案。</summary>
    public PasswordPromptWindow(string deviceName, string? hint, bool showRemember)
    {
        InitializeComponent();
        HintText.Text = hint
            ?? $"设备「{deviceName}」启用了密码保护。输入正确密码后才能读取凭据。";
        RememberCheck.IsVisible = showRemember;
        Opened += (_, _) => PwdBox.Focus();
    }

    private void OnOk(object? sender, RoutedEventArgs e)
    {
        var pwd = PwdBox.Text ?? "";
        if (pwd.Length == 0)
        {
            ErrorText.Text = I18n.T("Pwd.ErrEmpty");
            ErrorText.IsVisible = true;
            return;
        }
        Password = pwd;
        Remember = RememberCheck.IsChecked == true;
        Close(true);
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) OnOk(sender, new RoutedEventArgs());
        else if (e.Key == Key.Escape) Close(false);
    }
}
