using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using ArchivumU_v2.Services;

namespace ArchivumU_v2.Views;

/// <summary>
/// 弹出式设置窗口（取代左下角那排内联复选框）。
/// 直接读写 ConfigStore.Settings，点「保存」才落盘并应用 —— 单一真相还是 config.json。
/// </summary>
public partial class SettingsWindow : Window
{
    private string _backupDir = "";

    public bool HotKeySettingsChanged { get; private set; }
    public bool LanguageChanged { get; private set; }

    public SettingsWindow()
    {
        InitializeComponent();
        LoadFromConfig();
    }

    private void LoadFromConfig()
    {
        var st = AppServices.Current!.Store.Settings;

        foreach (var item in LangBox.Items.OfType<ComboBoxItem>())
            if ((string?)item.Tag == (st.Language ?? ""))
                LangBox.SelectedItem = item;
        if (LangBox.SelectedIndex < 0) LangBox.SelectedIndex = 0;

        ChkAutoStart.IsChecked = AutoStartService.IsEnabled();
        ChkAutoConnect.IsChecked = st.AutoConnect;
        ChkNotify.IsChecked = st.NotifyOnConnect;
        ChkCloseToTray.IsChecked = st.CloseToTray;
        ChkStartMinimized.IsChecked = st.StartMinimized;

        ChkQuickPaste.IsChecked = st.QuickPasteEnabled;
        foreach (var item in HotKeyBox.Items.OfType<ComboBoxItem>())
            if (string.Equals((string?)item.Tag, st.QuickPasteHotKey, StringComparison.OrdinalIgnoreCase))
                HotKeyBox.SelectedItem = item;
        if (HotKeyBox.SelectedIndex < 0) HotKeyBox.SelectedIndex = 0;

        ChkBackupEncrypt.IsChecked = st.BackupEncryptByDefault;
        _backupDir = st.BackupDir ?? "";
        BackupDirBox.Text = string.IsNullOrEmpty(_backupDir) ? "" : _backupDir;
    }

    private void OnPickBackupDir(object? sender, RoutedEventArgs e)
    {
        _ = PickDirAsync();
    }

    private async System.Threading.Tasks.Task PickDirAsync()
    {
        var sp = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (sp == null) return;
        var folders = await sp.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "选择备份默认保存目录",
            AllowMultiple = false,
        });
        if (folders.Count > 0)
        {
            _backupDir = folders[0].Path.LocalPath;
            BackupDirBox.Text = _backupDir;
        }
    }

    private void OnShowHistory(object? sender, RoutedEventArgs e)
    {
        // 复用主窗口的历史设备入口：关闭设置窗口，让主窗口自己打开历史页
        Close(true);
        HistoryRequested?.Invoke();
    }

    /// <summary>主窗口订阅：请求打开历史设备列表。</summary>
    public event Action? HistoryRequested;

    private async void OnSave(object? sender, RoutedEventArgs e)
    {
        var st = AppServices.Current!.Store.Settings;

        var lang = (LangBox.SelectedItem as ComboBoxItem)?.Tag as string;
        if (!string.Equals(lang, st.Language, StringComparison.Ordinal))
        {
            st.Language = lang;
            LanguageChanged = true;
        }

        var wantAutoStart = ChkAutoStart.IsChecked == true;
        if (wantAutoStart != AutoStartService.IsEnabled())
            AutoStartService.Set(wantAutoStart);
        st.AutoStart = wantAutoStart;

        HotKeySettingsChanged =
            st.QuickPasteEnabled != (ChkQuickPaste.IsChecked == true) ||
            !string.Equals(st.QuickPasteHotKey,
                (HotKeyBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "", StringComparison.OrdinalIgnoreCase);

        st.QuickPasteEnabled = ChkQuickPaste.IsChecked == true;
        st.QuickPasteHotKey = (HotKeyBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "Ctrl+Alt+P";
        st.BackupEncryptByDefault = ChkBackupEncrypt.IsChecked == true;
        st.BackupDir = string.IsNullOrWhiteSpace(_backupDir) ? null : _backupDir;
        st.AutoConnect = ChkAutoConnect.IsChecked == true;
        st.NotifyOnConnect = ChkNotify.IsChecked == true;
        st.CloseToTray = ChkCloseToTray.IsChecked == true;
        st.StartMinimized = ChkStartMinimized.IsChecked == true;

        AppServices.Current!.ApplySettings();

        // 语言切换：询问后立即重启（新实例等旧实例释放单例锁后接管）
        if (LanguageChanged)
        {
            var confirm = new ConfirmWindow(I18n.T("Settings.RestartTitle"),
                I18n.T("Settings.RestartConfirm"), I18n.T("Common.OK"));
            var doRestart = await confirm.ShowDialog<bool>(this);
            Close(true);
            if (doRestart)
            {
                AppServices.Current!.RestartApp();
                return;
            }
        }
        Close(true);
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);
}
