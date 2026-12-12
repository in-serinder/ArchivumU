using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Avalonia.Platform;

namespace ArchivumU_v2.Services;

/// <summary>
/// 轻量 i18n：JSON 字典 + 索引器取词。
///
/// 与 V1（.resx + Designer 生成类）的区别：V2 用 JSON 字典，加词条不用重跑 resgen；
/// 语言切换**保存后重启生效**（和很多桌面工具一致），这样 XAML 与 VM 里的静态文案
/// 不需要做整套动态刷新管道 —— 复杂度换来的只有"切语言不用重启"，不值。
/// </summary>
public static class I18n
{
    private const string FallbackLang = "zh-CN";
    private static Dictionary<string, string> _dict = new();
    private static Dictionary<string, string> _fallback = new();

    public static IReadOnlyList<string> Supported { get; } = new[] { "zh-CN", "en-US" };

    /// <summary>当前语言（配置里持久化；未配置时跟随系统，不支持则回退中文）。</summary>
    public static string Lang { get; private set; } = FallbackLang;

    public static void Initialize(string? configured)
    {
        HotKeyService.Log($"i18n init configured={configured}");
        var sys = CultureInfoText();
        Lang = configured switch
        {
            "zh-CN" => "zh-CN",
            "zh-TW" => "zh-TW",
            "en-US" => "en-US",
            "de-DE" => "de-DE",
            "ja-JP" => "ja-JP",
            "ru-RU" => "ru-RU",
            _ => sys.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? "zh-CN" : "en-US",
        };
        _fallback = Load(FallbackLang);
        _dict = Lang == FallbackLang ? _fallback : Load(Lang);
    }

    private static string CultureInfoText()
    {
        try { return System.Globalization.CultureInfo.CurrentUICulture.Name; }
        catch { return FallbackLang; }
    }

    private static Dictionary<string, string> Load(string lang)
    {
        try
        {
            using var st = AssetLoader.Open(new Uri($"avares://ArchivumU_v2/Assets/i18n/{lang}.json"));
            using var reader = new StreamReader(st);
            var d = JsonSerializer.Deserialize<Dictionary<string, string>>(reader.ReadToEnd())
                    ?? new Dictionary<string, string>();
            HotKeyService.Log($"i18n load {lang}: {d.Count} keys");
            return d;
        }
        catch (Exception ex)
        {
            HotKeyService.Log($"i18n load {lang} FAIL: {ex.GetType().Name} {ex.Message}");
            return new Dictionary<string, string>();
        }
    }

    /// <summary>取词；缺词条时回退中文，中文也没有就回显 key（排错一目了然）。</summary>
    public static string T(string key)
    {
        if (_dict.TryGetValue(key, out var v)) return v;
        if (_fallback.TryGetValue(key, out var f)) return f;
        return key;
    }

    public static string T(string key, params object[] args) => string.Format(T(key), args);
}

/// <summary>
/// XAML 用法：Text="{Binding [Main.Btn.Refresh], Source={x:Static loc:I18nSource.Instance}}"
/// 语言切换在保存后重启生效，所以绑定是"装窗时取一次值"，不需要动态刷新管道。
/// </summary>
public sealed class I18nSource
{
    public static I18nSource Instance { get; } = new();
    public string this[string key] => I18n.T(key);
}
