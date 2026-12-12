using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ArchivumU_v2.Services;
using ArchivumU_v2.ViewModels;

namespace ArchivumU_v2.Views;

public partial class CloneWindow : Window
{
    private readonly MainViewModel? _vm;
    private bool _running;

    public CloneWindow() : this(null) { }

    public CloneWindow(MainViewModel? vm)
    {
        InitializeComponent();
        _vm = vm;

        var src = vm?.SelectedDevice;
        SourceText.Text = src == null ? "（未选择设备）" : $"{src.Name} · {src.Port}";

        var ports = DeviceMonitor.ListPorts()
            .Where(p => src == null || !string.Equals(p, src.Port, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        PortBox.ItemsSource = ports;
        if (ports.Length > 0) PortBox.SelectedIndex = 0;
        else StatusText.Text = "没有发现可用的目标串口";
    }

    private void Append(string line)
    {
        LogText.Text += (LogText.Text?.Length > 0 ? "\n" : "") + line;
        LogScroll.ScrollToEnd();
    }

    private async void OnStart(object? sender, RoutedEventArgs e)
    {
        if (_running || _vm == null) return;
        if (PortBox.SelectedItem is not string port)
        {
            StatusText.Text = "请先选择目标端口";
            return;
        }

        _running = true;
        StartBtn.IsEnabled = false;
        StatusText.Text = "正在克隆，请勿拔线…";
        LogText.Text = "";

        var progress = new Progress<string>(Append);
        try
        {
            var ok = await _vm.CloneAsync(port, PwdBox.Text, progress);
            StatusText.Text = ok ? "克隆完成" : "克隆结束，存在失败项（见日志）";
        }
        catch (Exception ex)
        {
            Append("异常：" + ex.Message);
            StatusText.Text = "克隆异常";
        }
        finally
        {
            _running = false;
            StartBtn.IsEnabled = true;
        }
    }

    private void OnClose(object? sender, RoutedEventArgs e)
    {
        if (_running) return;
        Close(true);
    }
}
