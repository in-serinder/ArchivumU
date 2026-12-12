using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using ArchivumU_v2.Services;

namespace ArchivumU_v2.Views;

public partial class HistoryWindow : Window
{
    private readonly ConfigStore _store;
    private readonly ObservableCollection<DeviceRecord> _items = new();

    public string? SelectedPort { get; private set; }

    public HistoryWindow() : this(new ConfigStore()) { }

    public HistoryWindow(ConfigStore store)
    {
        InitializeComponent();
        _store = store;
        Reload();
    }

    private void Reload()
    {
        _items.Clear();
        foreach (var rec in _store.KnownDevices.OrderByDescending(r => r.LastSeen))
            _items.Add(rec);
        RecordList.ItemsSource = _items;
        HintText.Text = _items.Count == 0 ? I18n.T("History.Empty") : I18n.T("History.Count", _items.Count);
    }

    private void OnDeleteRecord(object? sender, RoutedEventArgs e)
    {
        if (RecordList.SelectedItem is not DeviceRecord rec)
        {
            HintText.Text = I18n.T("History.SelectFirst");
            return;
        }
        _store.Remove(rec.Port);
        Reload();
        HintText.Text = I18n.T("History.Deleted");
    }

    private void OnConnect(object? sender, RoutedEventArgs e)
    {
        if (RecordList.SelectedItem is not DeviceRecord rec)
        {
            HintText.Text = I18n.T("History.SelectFirst");
            return;
        }
        SelectedPort = rec.Port;
        Close(true);
    }
}
