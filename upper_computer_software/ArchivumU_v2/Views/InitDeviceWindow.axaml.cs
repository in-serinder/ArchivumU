using System;
using System.Linq;
using ArchivumU_v2.Services;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace ArchivumU_v2.Views;

/// <summary>
/// 初始化 / 重新初始化设备窗口。
///
/// 两组选项直接决定固件里的 `chip0 / chip1 / enc`：
///  * 0x50 是配置 + 块表 + 索引 + 位图所在的片子；
///  * 0x51 是数据区所在的片子；
///  * enc 只作为标签 + 上位机的工作模式（设备不参与运算）。
///
/// 「重新初始化」和「格式化」的区别：
///  * 格式化（0x51 FORMAT）只清数据，保留名称/密码/算法；
///  * 重新初始化（0x50 INIT）清数据 **并** 重写名称/密码/算法 —— 改密码或换加密方式只能走这条。
/// </summary>
public partial class InitDeviceWindow : Window
{
    // 0x50 是配置/索引片：最大 24C512。
    private static readonly string[] Chip0Titles =
    {
        "24C32 · 4KB",
        "24C64 · 8KB" + I18n.T("Init.Default"),
        "24C128 · 16KB",
        "24C256 · 32KB",
        "24C512 · 64KB",
    };

    // 0x51 是数据片：可以到 24C1024（128KB）。
    private static readonly string[] Chip1Titles =
    {
        "24C32 · 4KB",
        "24C64 · 8KB" + I18n.T("Init.Default"),
        "24C128 · 16KB",
        "24C256 · 32KB",
        "24C512 · 64KB",
        "24C1024 · 128KB",
    };

    public string DeviceName { get; private set; } = "";
    public string? Password { get; private set; }

    /// <summary>加密算法（设备侧只存标签，真正加解密在上位机）。</summary>
    public LowCipher Algorithm { get; private set; } = LowCipher.None;

    /// <summary>0x50 / 0x51 的容量代码（1..5 → 24C32..24C512）。</summary>
    public byte Chip0 { get; private set; } = 2;
    public byte Chip1 { get; private set; } = 2;

    public InitDeviceWindow() : this("ArchivumU") { }

    public InitDeviceWindow(string suggestedName) : this(suggestedName, false, 2, 2, LowCipher.None) { }

    /// <summary>固件是否支持 AES-GCM 写路径（0x31 + P2.2 读回 nonce/tag）。</summary>
    private readonly bool _supportsGcm;

    public InitDeviceWindow(string suggestedName, bool reinitialize,
        byte chip0 = 2, byte chip1 = 2, LowCipher algo = LowCipher.None,
        bool supportsGcm = true)
    {
        InitializeComponent();
        _supportsGcm = supportsGcm;
        NameBox.Text = suggestedName;

        Chip0Box.ItemsSource = Chip0Titles;
        Chip1Box.ItemsSource = Chip1Titles;
        Chip0Box.SelectedIndex = Math.Clamp(chip0 - 1, 0, Chip0Titles.Length - 1);
        Chip1Box.SelectedIndex = Math.Clamp(chip1 - 1, 0, Chip1Titles.Length - 1);

        AlgoBox.ItemsSource = LowCrypto.Selectable.Select(a => a.Title).ToList();

        var algoIndex = 0;
        for (var i = 0; i < LowCrypto.Selectable.Count; i++)
        {
            if (LowCrypto.Selectable[i].Algo == algo)
            {
                algoIndex = i;
                break;
            }
        }
        AlgoBox.SelectedIndex = algoIndex;
        AlgoBox.SelectionChanged += (_, _) => UpdateAlgoHint();
        UpdateAlgoHint();

        if (reinitialize)
        {
            Title = I18n.T("Init.ReinitTitle");
            HeaderText.Text = I18n.T("Init.ReinitTitle");
            LeadText.Text = I18n.T("Init.LeadReinit");
            OkButton.Content = I18n.T("Init.ReinitButton");

            // 容量在这里锁死：设备上的芯片是焊好的，改这个值只会让分区算错、
            // 把数据写到越界地址。真要换芯片，请走「未初始化」的首次初始化。
            Chip0Box.IsEnabled = false;
            Chip1Box.IsEnabled = false;
        }

        Opened += (_, _) => NameBox.Focus();
    }

    private void UpdateAlgoHint()
    {
        var i = AlgoBox.SelectedIndex;
        AlgoHint.Text = i >= 0 && i < LowCrypto.Selectable.Count
            ? LowCrypto.Selectable[i].Hint
            : "";
    }

    private void OnOk(object? sender, RoutedEventArgs e)
    {
        var name = (NameBox.Text ?? "").Trim();
        var pwd = PwdBox.Text ?? "";
        var pwd2 = Pwd2Box.Text ?? "";

        if (name.Length == 0)
        {
            ShowError(I18n.T("Init.ErrNameEmpty"));
            return;
        }
        if (name.Contains('+'))
        {
            ShowError(I18n.T("Init.ErrNamePlus"));
            return;
        }
        if (System.Text.Encoding.UTF8.GetByteCount(name) > 17)
        {
            ShowError(I18n.T("Init.ErrNameLen"));
            return;
        }
        if (pwd.Length > 0 && pwd != pwd2)
        {
            ShowError(I18n.T("Init.ErrPwdMismatch"));
            return;
        }
        if (pwd.Length > 0 && pwd.Length < 4)
        {
            ShowError(I18n.T("Init.ErrPwdMin"));
            return;
        }
        if (pwd.Length > 32)
        {
            ShowError(I18n.T("Init.ErrPwdMax"));
            return;
        }
        if (Chip0Box.SelectedIndex < 0 || Chip1Box.SelectedIndex < 0)
        {
            ShowError(I18n.T("Init.ErrCap"));
            return;
        }

        var algoIndex = AlgoBox.SelectedIndex;
        if (algoIndex < 0 || algoIndex >= LowCrypto.Selectable.Count)
        {
            ShowError(I18n.T("Init.ErrAlgo"));
            return;
        }

        // 选了加密却留空密码 → 没有密钥可用，直接拦住
        var algo = LowCrypto.Selectable[algoIndex].Algo;
        if (algo != LowCipher.None && pwd.Length == 0)
        {
            ShowError(I18n.T("Init.ErrAlgoNeedPwd"));
            return;
        }

        // AES-GCM 的记录头 nonce/tag 只有 P2.2 才回传，旧固件选了会写进去但读不出来
        if (algo == LowCipher.Aes && !_supportsGcm)
        {
            ShowError(I18n.T("Init.ErrGcmFw"));
            return;
        }

        DeviceName = name;
        Password = pwd.Length > 0 ? pwd : null;
        Algorithm = algo;
        Chip0 = (byte)(Chip0Box.SelectedIndex + 1);
        Chip1 = (byte)(Chip1Box.SelectedIndex + 1);
        Close(true);
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.IsVisible = true;
    }
}
