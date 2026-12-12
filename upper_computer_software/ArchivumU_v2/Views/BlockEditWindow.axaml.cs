using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace ArchivumU_v2.Views;

public partial class BlockEditWindow : Window
{
    public string? Result { get; private set; }

    public BlockEditWindow() : this("新建分组", "") { }

    public BlockEditWindow(string title, string initial)
    {
        InitializeComponent();
        HeaderText.Text = title;
        NameBox.Text = initial;
        Opened += (_, _) =>
        {
            NameBox.Focus();
            NameBox.SelectAll();
        };
    }

    private void OnOk(object? sender, RoutedEventArgs e)
    {
        var name = (NameBox.Text ?? "").Trim();
        if (name.Length == 0)
        {
            ShowError("请输入分组名称");
            return;
        }
        if (name.Contains('+'))
        {
            ShowError("分组名不能包含 + 号（协议分隔符）");
            return;
        }
        if (System.Text.Encoding.UTF8.GetByteCount(name) > 20)
        {
            ShowError("分组名最多 20 字节（UTF-8 下约 6 个汉字）");
            return;
        }

        Result = name;
        Close(true);
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);

    private void OnNameKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) OnOk(sender, new RoutedEventArgs());
        else if (e.Key == Key.Escape) Close(false);
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.IsVisible = true;
    }
}
