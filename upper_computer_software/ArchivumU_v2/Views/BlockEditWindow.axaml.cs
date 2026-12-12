using Avalonia.Controls;
using ArchivumU_v2.Services;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace ArchivumU_v2.Views;

public partial class BlockEditWindow : Window
{
    public string? Result { get; private set; }

    public BlockEditWindow() : this(I18n.T("Block.TitleNew"), "") { }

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
            ShowError(I18n.T("Block.ErrEmpty"));
            return;
        }
        if (name.Contains('+'))
        {
            ShowError(I18n.T("Block.ErrPlus"));
            return;
        }
        if (System.Text.Encoding.UTF8.GetByteCount(name) > 20)
        {
            ShowError(I18n.T("Block.ErrLen"));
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
