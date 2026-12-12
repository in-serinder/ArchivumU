using Avalonia.Controls;
using Avalonia.Interactivity;

namespace ArchivumU_v2.Views;

public partial class ConfirmWindow : Window
{
    public ConfirmWindow() : this("确认操作", "", "确定") { }

    public ConfirmWindow(string header, string body, string okText = "确定", bool danger = true)
    {
        InitializeComponent();
        HeaderText.Text = header;
        BodyText.Text = body;
        OkButton.Content = okText;
        if (!danger) OkButton.Classes.Remove("danger");
    }

    private void OnOk(object? sender, RoutedEventArgs e) => Close(true);
    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);
}
