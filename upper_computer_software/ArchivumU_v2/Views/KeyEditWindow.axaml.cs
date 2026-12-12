using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using ArchivumU_v2.Services;

namespace ArchivumU_v2.Views;

public partial class KeyEditWindow : Window
{
    private readonly bool _isEdit;
    private readonly int _maxKeyBytes;
    private readonly bool _isBinary;
    private readonly DeviceSession? _session;

    public string ResultKey { get; private set; } = "";
    public string ResultValue { get; private set; } = "";

    public KeyEditWindow() : this("", null, null, "分组") { }

    /// <param name="blockName">所属分组名，仅用于显示。</param>
    /// <param name="key">已有键名；null 表示新建。</param>
    /// <param name="value">已有值。</param>
    /// <param name="session">当前设备会话：决定值/键的真实上限（V2 二进制能装 200+ 字节）。</param>
    public KeyEditWindow(string blockName, string? key, string? value, string? targetBlock = null,
        DeviceSession? session = null)
    {
        InitializeComponent();
        _session = session;
        _isBinary = session is { IsOpen: true } && session.IsBinary;
        _maxKeyBytes = DeviceApi.MaxKeyBytes(session);

        HintText.Text = _isBinary
            ? $"值最多 {DeviceApi.MaxValueBytes(_session, 0)} 字节（当前设备与加密方式下的单帧上限），足够存放 128+ 字节的 token。"
            : "提示：值最多 64 字节（V1 文本协议单行上限），且值里的 + 会被自动替换成全角＋。";

        _isEdit = key != null;
        HeaderText.Text = I18n.T(_isEdit ? "KeyEdit.TitleEdit" : "KeyEdit.TitleNew");
        BlockHint.Text = I18n.T("KeyEdit.BlockHint", (targetBlock ?? blockName));
        KeyBox.Text = key ?? "";
        ValueBox.Text = value ?? "";

        Opened += (_, _) =>
        {
            if (_isEdit)
            {
                ValueBox.Focus();
                ValueBox.SelectAll();
            }
            else
            {
                KeyBox.Focus();
            }
        };
    }

    private void OnShowChanged(object? sender, RoutedEventArgs e)
    {
        // 简单遮罩：不显示时用密码字符替换
        ValueBox.PasswordChar = ShowCheck.IsChecked == true ? '\0' : '●';
    }

    private void OnOk(object? sender, RoutedEventArgs e)
    {
        var key = (KeyBox.Text ?? "").Trim();
        var value = ValueBox.Text ?? "";

        if (key.Length == 0)
        {
            ShowError(I18n.T("KeyEdit.ErrKeyEmpty"));
            return;
        }
        if (key.Contains('+'))
        {
            ShowError(I18n.T("KeyEdit.ErrKeyPlus"));
            return;
        }
        var keyBytes = System.Text.Encoding.UTF8.GetByteCount(key);
        if (keyBytes > _maxKeyBytes)
        {
            ShowError($"凭据名最多 {_maxKeyBytes} 字节（当前约 {keyBytes} 字节）");
            return;
        }

        var valueBytes = System.Text.Encoding.UTF8.GetByteCount(value);
        var max = DeviceApi.MaxValueBytes(_session, keyBytes);   // 按实际键名复算
        if (valueBytes > max)
        {
            ShowError($"值 {valueBytes} 字节，超过当前设备/加密方式下的上限 {max} 字节。" +
                      (_isBinary ? "" : "如需更长内容，请拆成多组或使用 RAW 写入。"));
            return;
        }

        ResultKey = key;
        ResultValue = value;
        Close(true);
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Close(false);
        else if (e.Key == Key.Enter && sender == KeyBox) ValueBox.Focus();
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.IsVisible = true;
    }
}
