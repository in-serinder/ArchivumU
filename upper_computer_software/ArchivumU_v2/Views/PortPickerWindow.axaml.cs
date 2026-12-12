using Avalonia.Controls;
using Avalonia.Interactivity;
using ArchivumU_v2.Services;

namespace ArchivumU_v2.Views;

public partial class PortPickerWindow : Window
{
    public string? SelectedPort { get; private set; }

    public PortPickerWindow()
    {
        InitializeComponent();
        Opened += (_, _) => Reload();
    }

    private void Reload()
    {
        var ports = DeviceMonitor.ListPorts();
        PortList.ItemsSource = ports;
        HintText.Text = ports.Length == 0
            ? "没有发现任何串口。请确认 USB 转串口已插好，并关闭 STC-ISP / 串口助手。"
            : "选择端口后点击「连接」";
    }

    private void OnRefresh(object? sender, RoutedEventArgs e) => Reload();

    private void OnConnect(object? sender, RoutedEventArgs e)
    {
        if (PortList.SelectedItem is not string port)
        {
            HintText.Text = "请先在列表中选择一个端口";
            return;
        }
        SelectedPort = port;
        Close(true);
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);
}
