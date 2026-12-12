using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace ArchivumU_v2.Views;

/// <summary>导出备份的选项窗口：是否加密 + 备份文件密码。</summary>
public partial class BackupExportWindow : Window
{
    public bool Encrypt { get; private set; } = true;
    public string? Password { get; private set; }

    public BackupExportWindow()
    {
        InitializeComponent();
        Opened += (_, _) => EncryptCheck.Focus();
    }

    private void OnEncryptChanged(object? sender, RoutedEventArgs e)
    {
        PwdPanel.IsVisible = EncryptCheck.IsChecked == true;
    }

    private void OnOk(object? sender, RoutedEventArgs e)
    {
        Encrypt = EncryptCheck.IsChecked == true;

        if (Encrypt)
        {
            var p1 = PwdBox.Text ?? "";
            var p2 = PwdBox2.Text ?? "";

            if (p1.Length < 6)
            {
                ShowError("备份密码至少 6 位 —— 它是唯一的保护，太短容易被暴力破解");
                return;
            }
            if (p1 != p2)
            {
                ShowError("两次输入的密码不一致");
                return;
            }
            Password = p1;
        }
        else
        {
            Password = null;
        }

        Close(true);
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) OnOk(sender, new RoutedEventArgs());
        else if (e.Key == Key.Escape) Close(false);
    }

    private void ShowError(string msg)
    {
        ErrorText.Text = msg;
        ErrorText.IsVisible = true;
    }
}
