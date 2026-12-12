using System;
using ArchivumU_v2.Services;
using CommunityToolkit.Mvvm.ComponentModel;

namespace ArchivumU_v2.ViewModels;

/// <summary>一条凭据（设备上的一块键值对）。密码默认以圆点遮罩显示。</summary>
public sealed class KeyEntryViewModel : ObservableObject
{
    private string _value = "";
    private bool _revealed;
    private bool _valueLoaded;

    public int BlockId { get; }
    public string Key { get; }
    public string BlockName { get; }

    /// <summary>设备侧存的字节数（V2 列表直接给长度，不需要先把值读上来）。</summary>
    public int Length { get; private set; }

    /// <summary>最后修改时间（Unix 秒，0 = 未记录）。</summary>
    public long MTime { get; }

    /// <summary>设备侧标记为加密记录。</summary>
    public bool Encrypted { get; }

    public KeyEntryViewModel(int blockId, string blockName, string key, string value,
        int length = 0, long mtime = 0, bool encrypted = false)
    {
        BlockId = blockId;
        BlockName = blockName;
        Key = key;
        _value = value;
        Length = length > 0 ? length : System.Text.Encoding.UTF8.GetByteCount(value);
        MTime = mtime;
        Encrypted = encrypted;
    }

    public string Value
    {
        get => _value;
        set
        {
            if (!SetProperty(ref _value, value)) return;
            _valueLoaded = true;
            OnPropertyChanged(nameof(DisplayValue));
            OnPropertyChanged(nameof(ValueLengthText));
        }
    }

    /// <summary>是否已从设备读到过「权威值」（V2 列表不含值，首次显示后才读）。</summary>
    public bool ValueLoaded
    {
        get => _valueLoaded;
        set { if (SetProperty(ref _valueLoaded, value)) OnPropertyChanged(nameof(DisplayValue)); }
    }

    public bool Revealed
    {
        get => _revealed;
        set
        {
            if (!SetProperty(ref _revealed, value)) return;
            OnPropertyChanged(nameof(DisplayValue));
            OnPropertyChanged(nameof(RevealGlyph));
        }
    }

    public string DisplayValue
    {
        get
        {
            if (Revealed)
                return _value.Length == 0 ? (_valueLoaded ? "（空）" : "读取中…") : _value;

            // 未展开时按「设备里的字节数」画点，列表阶段就能看出长度差异
            var n = Math.Clamp(Length, 6, 12);
            return new string('•', n);
        }
    }

    public string RevealGlyph => Revealed ? I18n.T("Key.Hide") : I18n.T("Key.Show");

    public string ValueLengthText => Length > 0 ? I18n.T("Key.Bytes", Length) : I18n.T("Key.Chars", _value.Length);

    public string TimeText => BinaryApi.TimeText(MTime);

    public string CipherBadge => Encrypted ? I18n.T("Key.Encrypted") : "";

    /// <summary>时间戳是否有效（用于界面按需显示）。</summary>
    public bool HasTime => MTime > 0;
}
