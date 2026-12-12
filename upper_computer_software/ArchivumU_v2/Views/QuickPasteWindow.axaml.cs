using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ArchivumU_v2.Models;
using ArchivumU_v2.Services;
using ArchivumU_v2.ViewModels;

namespace ArchivumU_v2.Views;

/// <summary>
/// 快速粘贴弹窗（全局快捷键召唤）：
/// 选设备 → 分组 → 凭据 → 「复制并粘贴」会把内容写进剪贴板、把焦点还给
/// 唤起前的窗口并发送 Ctrl+V —— 用户在别的软件里输密码时不用离开那个窗口。
///
/// 生命周期约定：
///  * 实例由 AppServices 缓存，永远不真正 Close（系统 ✕ 也拦下来转成 Hide）——
///    对已 Close 的窗口再 Show 会直接抛异常崩进程；
///  * 每次召唤都走 RefreshAndShow()：重建设备列表（主窗口解锁状态才能同步过来）、
///    重新记录唤起前的前台窗口。
/// </summary>
public partial class QuickPasteWindow : Window
{
    private readonly MainViewModel _vm;
    private IntPtr _prevWindow = IntPtr.Zero;
    private QuickPasteItem? _selected;
    private int _keysGen;        // 键列表请求代号：换分组/换设备后旧结果作废
    private int _blocksGen;      // 分组列表请求代号

    private sealed class DeviceOption
    {
        public DeviceViewModel Dev { get; init; } = null!;
        public override string ToString() =>
            Dev.Session is { IsOpen: true, IsAuthorized: true }
                ? $"{Dev.Name}（{Dev.Port}）"
                : $"{Dev.Name}（{Dev.Port}）· 未解锁";
    }

    private sealed class BlockOption
    {
        public BlockInfo Info { get; init; } = null!;
        public override string ToString() => $"{Info.Name}（{Info.KeyCount} 条）";
    }

    private sealed class QuickPasteItem
    {
        public string Key { get; init; } = "";
        public string Value { get; init; } = "";
        public string Meta { get; init; } = "";
    }

    public QuickPasteWindow(MainViewModel vm)
    {
        _vm = vm;
        InitializeComponent();
        KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Escape) Hide();
        };
    }

    /// <summary>系统 ✕ / Alt+F4 一律转成隐藏：窗口实例要反复复用，真 Close 会埋雷。</summary>
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        e.Cancel = true;
        Hide();
        base.OnClosing(e);
    }

    /// <summary>由 AppServices 在每次热键召唤时调用：刷新数据后显示。</summary>
    public void RefreshAndShow()
    {
        _prevWindow = GetForegroundWindow();
        RefreshDevices();
        Show();
        Activate();
    }

    private void RefreshDevices()
    {
        try
        {
            var usable = _vm.Devices
                .Where(d => d.Session is { IsOpen: true })
                .Select(d => new DeviceOption { Dev = d })
                .ToList();
            DeviceBox.ItemsSource = usable;
            var idx = usable.FindIndex(o => ReferenceEquals(o.Dev, _vm.SelectedDevice));
            DeviceBox.SelectedIndex = idx >= 0 ? idx : (usable.Count > 0 ? 0 : -1);

            if (usable.Count == 0)
            {
                HintText.Text = "没有已连接的设备：先在主窗口连接并解锁。";
                BlockBox.ItemsSource = null;
                KeyList.ItemsSource = null;
                _selected = null;
                return;
            }

            if (DeviceBox.SelectedItem is DeviceOption first)
                _ = LoadBlocksAsync(first.Dev, _blocksGen);
        }
        catch (Exception ex)
        {
            HintText.Text = "初始化失败：" + ex.Message;
            HotKeyService.Log("RefreshDevices: " + ex);
        }
    }

    private async void OnDeviceChanged(object? sender, SelectionChangedEventArgs e)
    {
        var gen = ++_blocksGen;
        try
        {
            if (DeviceBox.SelectedItem is DeviceOption opt)
                await LoadBlocksAsync(opt.Dev, gen);
        }
        catch (Exception ex)
        {
            HintText.Text = I18n.T("QuickPaste.LoadFail") + ": " + ex.Message;
            HotKeyService.Log("OnDeviceChanged: " + ex);
        }
    }

    private async void OnBlockChanged(object? sender, SelectionChangedEventArgs e)
    {
        try
        {
            if (BlockBox.SelectedItem is not BlockOption bo) return;
            // ★ 设备下拉的选项是 DeviceOption 包装器，不是 DeviceViewModel ——
            //   上一版在这里写错了类型判断，条件恒成立直接 return，切分组永远不加载
            if (DeviceBox.SelectedItem is not DeviceOption opt) return;
            if (opt.Dev.Session is not { IsOpen: true } s) return;
            await LoadKeysAsync(s, bo.Info.Id);
        }
        catch (Exception ex)
        {
            HintText.Text = I18n.T("QuickPaste.LoadFail") + ": " + ex.Message;
            HotKeyService.Log("OnBlockChanged: " + ex);
        }
    }

    private async Task LoadBlocksAsync(DeviceViewModel? dev, int gen)
    {
        BlockBox.ItemsSource = null;
        KeyList.ItemsSource = null;
        _selected = null;
        if (dev?.Session is not { IsOpen: true, IsAuthorized: true } s)
        {
            HintText.Text = I18n.T("QuickPaste.UnlockHint");
            return;
        }

        try
        {
            var blocks = await DeviceApi.ReadBlocksAsync(s);
            if (gen != _blocksGen) return;          // 用户又切了设备：本次结果作废

            BlockBox.ItemsSource = blocks.Select(b => new BlockOption { Info = b }).ToList();
            if (blocks.Count > 0)
            {
                BlockBox.SelectedIndex = 0;
                await LoadKeysAsync(s, blocks[0].Id);
            }
            else
            {
                HintText.Text = I18n.T("QuickPaste.NoBlock");
            }
        }
        catch (Exception ex)
        {
            if (gen == _blocksGen) HintText.Text = I18n.T("QuickPaste.LoadFail") + ": " + ex.Message;
            HotKeyService.Log("LoadBlocks: " + ex);
        }
    }

    private async Task LoadKeysAsync(DeviceSession s, int blockId)
    {
        var gen = ++_keysGen;                   // ★ 换分组后，旧任务的迟到结果必须作废
        try
        {
            HintText.Text = I18n.T("Main.Status.Busy");

            var keys = await DeviceApi.ReadKeysAsync(s, blockId);
            if (gen != _keysGen) return;

            var items = new List<QuickPasteItem>();
            foreach (var k in keys)
            {
                var text = await DeviceApi.ReadTextAsync(s, blockId, k.Key);
                if (gen != _keysGen) return;    // 读取中途换了分组：丢弃
                items.Add(new QuickPasteItem
                {
                    Key = k.Key,
                    Value = text ?? "",
                    Meta = I18n.T("QuickPaste.MetaFmt", k.Length),
                });
            }

            if (gen != _keysGen) return;        // ★ 关键：旧任务不许把列表写回去
            KeyList.ItemsSource = items;
            HintText.Text = items.Count == 0 ? I18n.T("Main.EmptyBlock") : "";
        }
        catch (Exception ex)
        {
            // 会话可能在读取中途被主窗口断开/重连：只报提示，绝不能让异常飞出 async void
            if (gen == _keysGen) HintText.Text = I18n.T("QuickPaste.LoadFail") + ": " + ex.Message;
            HotKeyService.Log("LoadKeys: " + ex);
        }
    }

    private void OnKeySelected(object? sender, SelectionChangedEventArgs e)
    {
        _selected = KeyList.SelectedItem as QuickPasteItem;
    }

    private async void OnPaste(object? sender, RoutedEventArgs e) => await PasteAsync(copyOnly: false);
    private async void OnCopyOnly(object? sender, RoutedEventArgs e) => await PasteAsync(copyOnly: true);

    private async Task PasteAsync(bool copyOnly)
    {
        if (_selected == null || string.IsNullOrEmpty(_selected.Value))
        {
            HintText.Text = I18n.T("QuickPaste.SelectFirst");
            return;
        }

        try
        {
            var clip = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clip == null) return;
            await clip.SetTextAsync(_selected.Value);

            if (copyOnly)
            {
                HintText.Text = I18n.T("QuickPaste.CopyOnly");
                return;
            }

            // 焦点还给唤起前的窗口，再发一次 Ctrl+V
            if (_prevWindow != IntPtr.Zero) SetForegroundWindow(_prevWindow);
            await Task.Delay(150);
            SendCtrlV();
            Hide();
        }
        catch (Exception ex)
        {
            HintText.Text = I18n.T("QuickPaste.LoadFail") + ": " + ex.Message;
            HotKeyService.Log("Paste: " + ex);
        }
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Hide();

    // ---- Win32 ----
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")]
    private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtra);

    private const uint KEYEVENTF_KEYUP = 0x0002;

    private static void SendCtrlV()
    {
        keybd_event(0x11, 0, 0, UIntPtr.Zero);          // Ctrl down
        keybd_event(0x56, 0, 0, UIntPtr.Zero);          // V down
        keybd_event(0x56, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
        keybd_event(0x11, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
    }
}
