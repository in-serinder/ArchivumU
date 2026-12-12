using Avalonia.Controls;
using ArchivumU_v2.Services;
using Avalonia.Interactivity;

namespace ArchivumU_v2.Views;

public partial class ConfirmWindow : Window
{
    public ConfirmWindow() : this(I18n.T("Confirm.DefaultTitle"), "", I18n.T("Common.OK")) { }

    public ConfirmWindow(string header, string body, string okText = "", bool danger = true)
    {
        okText ??= I18n.T("Common.OK");
        InitializeComponent();
        HeaderText.Text = header;
        BodyText.Text = body;
        OkButton.Content = okText;
        if (!danger) OkButton.Classes.Remove("danger");
    }

    private void OnOk(object? sender, RoutedEventArgs e) => Close(true);
    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);
}
