using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Avalonia.Threading;

namespace ArchivumU_v2.Services;

/// <summary>
/// 全局快捷键（快速粘贴召唤键）：RegisterHotKey + 专用消息窗口。
///
/// 为什么不用轮询：GetAsyncKeyState 轮询 200ms 一次会**漏掉短按键**（合成按键/手快时
/// 按下时间可能短于一个轮询周期），表现成"热键时灵时不灵"——这种问题没法远程排查。
/// RegisterHotKey 由系统投递 WM_HOTKEY，一次都不会漏。
///
/// 注意：RegisterHotKey 把热键绑定到**调用线程**，所以重注册必须发生在消息窗口自己的
/// 线程里 —— 这里用 WM_APP 自定义消息把配置送到热键线程上执行。
/// </summary>
public sealed class HotKeyService : IDisposable
{
    private const uint WM_HOTKEY = 0x0312;
    private const uint WM_APP_APPLY = 0x8000;       // WM_APP
    private const uint WM_APP_QUIT = 0x8001;

    private const uint MOD_ALT = 0x0001;
    private const uint MOD_CONTROL = 0x0002;
    private const uint MOD_SHIFT = 0x0004;

    private const int HOTKEY_ID = 0xA701;

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int ptX, ptY; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSW
    {
        public uint style;
        public WndProc lpfnWndProc;
        public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
    }

    private delegate IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern ushort RegisterClassW(ref WNDCLASSW wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowExW(uint exStyle, string cls, string name,
        uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [DllImport("user32.dll")]
    private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wp, IntPtr lp);
    [DllImport("user32.dll")]
    private static extern int GetMessageW(out MSG msg, IntPtr hWnd, uint min, uint max);
    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessageW(ref MSG msg);
    [DllImport("user32.dll")]
    private static extern bool PostThreadMessageW(uint threadId, uint msg, IntPtr wp, IntPtr lp);
    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")]
    private static extern void PostQuitMessage(int code);
    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint mods, uint vk);
    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private Thread? _thread;
    private IntPtr _hwnd;
    private uint _threadId;

        /// <summary>临时排障日志：写在 TEMP 目录的 archu_hotkey.log，热键问题远程排查全靠它。</summary>
    private static readonly object LogLock = new();

    internal static void Log(string msg)
    {
        try
        {
            lock (LogLock)
            {
                var line = DateTime.Now.ToString("HH:mm:ss.fff") + " " + msg + Environment.NewLine;
                File.AppendAllText(Path.Combine(Path.GetTempPath(), "archu_hotkey.log"), line);
            }
        }
        catch { }
    }

    private readonly ManualResetEventSlim _ready = new(false);
    private Action? _trigger;
    private (bool Enabled, uint Mods, uint Vk) _pending = (false, 0, 0);
    private bool _disposed;

    /// <summary>应用设置（线程安全；配置会在热键线程上重注册）。</summary>
    public void Apply(bool enabled, string combo, Action onTrigger)
    {
        _trigger = onTrigger;
        var parsed = Parse(combo) ?? Parse("Ctrl+Alt+P");
        if (parsed == null) { enabled = false; parsed = (false, false, false, 0); }

        uint mods = 0;
        if (parsed.Value.Ctrl) mods |= MOD_CONTROL;
        if (parsed.Value.Alt) mods |= MOD_ALT;
        if (parsed.Value.Shift) mods |= MOD_SHIFT;

        _pending = (enabled, mods, (uint)parsed.Value.Key);
        EnsureThread();
        Log($"apply en={enabled} thread={_threadId}");
        var lp = (IntPtr)((_pending.Vk << 16) | _pending.Mods);
        if (_threadId != 0)
        {
            // 用线程消息而不是窗口消息：PostMessage 到别的线程建的窗口在本环境里不可靠
            if (!PostThreadMessageW(_threadId, WM_APP_APPLY, enabled ? (IntPtr)1 : IntPtr.Zero, lp))
                Log($"postthread FAIL err={Marshal.GetLastWin32Error()}");
        }
    }

    /// <summary>"Ctrl+Alt+P" → 组合；不认识返回 null。</summary>
    public static (bool Ctrl, bool Alt, bool Shift, int Key)? Parse(string combo)
    {
        if (string.IsNullOrWhiteSpace(combo)) return null;
        bool ctrl = false, alt = false, shift = false;
        int key = 0;

        foreach (var raw in combo.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            switch (raw.ToLowerInvariant())
            {
                case "ctrl" or "control": ctrl = true; break;
                case "alt": alt = true; break;
                case "shift": shift = true; break;
                case "space": key = 0x20; break;
                default:
                    if (raw.Length == 1 && char.IsLetterOrDigit(raw[0]))
                        key = char.ToUpperInvariant(raw[0]);
                    break;
            }
        }

        return key == 0 ? null : (ctrl, alt, shift, key);
    }

    private void EnsureThread()
    {
        if (_thread is { IsAlive: true }) return;
        _ready.Reset();
        _thread = new Thread(MessageLoop) { IsBackground = true, Name = "ArchivumU-HotKey" };
        _thread.Start();
        _ready.Wait(3000);
    }

    private void MessageLoop()
    {
        _threadId = GetCurrentThreadId();
        _hwnd = CreateMessageWindow();
        _ready.Set();

        // 窗口建好后先把当前配置装上
        Log($"loop start hwnd={_hwnd}");
        ApplyOnHotKeyThread(_pending.Enabled, _pending.Mods, _pending.Vk);

        var n = 0;
        while (true)
        {
            var ret = GetMessageW(out var msg, IntPtr.Zero, 0, 0);
            if (n++ < 12) Log($"getmsg ret={ret} msg=0x{msg.message:X} hwnd={msg.hwnd}");
            if (ret <= 0) { Log($"loop exit ret={ret} err={Marshal.GetLastWin32Error()}"); break; }
            if (msg.message == WM_APP_QUIT) { PostQuitMessage(0); break; }
            if (msg.message == WM_APP_APPLY && msg.hwnd == IntPtr.Zero)
            {
                // 线程消息不走 DispatchMessage，直接在这里处理
                ApplyOnHotKeyThread(msg.wParam != IntPtr.Zero,
                    (uint)((long)msg.lParam & 0xFFFF), (uint)(((long)msg.lParam >> 16) & 0xFFFF));
                continue;
            }
            // ★ 取到消息必须 Dispatch，否则 WM_HOTKEY 永远进不了窗口过程
            DispatchMessageW(ref msg);
        }
    }

    private IntPtr WndProcHandler(IntPtr hWnd, uint msg, IntPtr wp, IntPtr lp)
    {
        switch (msg)
        {
            case WM_HOTKEY:
                Log("WM_HOTKEY");
                var cb = _trigger;
                if (cb != null) Dispatcher.UIThread.Post(cb);
                return IntPtr.Zero;

        }
        return DefWindowProcW(hWnd, msg, wp, lp);
    }

    private void ApplyOnHotKeyThread(bool enabled, uint mods, uint vk)
    {
        UnregisterHotKey(_hwnd, HOTKEY_ID);          // 先解绑，幂等
        if (enabled && vk != 0)
        {
            if (!RegisterHotKey(_hwnd, HOTKEY_ID, mods, vk))
                Log($"register FAIL mods={mods} vk={vk} err={Marshal.GetLastWin32Error()}");
            else
                Log($"register OK mods={mods} vk={vk}");
        }
    }

    private static IntPtr CreateMessageWindow()
    {
        const uint WS_MESSAGE = 0x80000000;          // HWND_MESSAGE parent
        var clsName = "ArchivumU_HotKey_" + Guid.NewGuid().ToString("N");

        var wc = new WNDCLASSW
        {
            lpfnWndProc = DefWindowProcW,
            lpszClassName = clsName,
            hInstance = Marshal.GetHINSTANCE(typeof(HotKeyService).Module),
        };
        // WndProc 必须是本类的实例方法？不需要：先挂 Def，创建后再 Subclass 太绕——
        // 直接用一个静态桥接：类里只会有一个 HotKeyService 实例（AppServices 单例），
        // 这里注册静态 WndProc，把消息转给 Current。
        wc.lpfnWndProc = StaticWndProc;
        RegisterClassW(ref wc);
        return CreateWindowExW(0, clsName, "", WS_MESSAGE, 0, 0, 0, 0,
            (IntPtr)(-3), IntPtr.Zero, wc.hInstance, IntPtr.Zero);   // -3 = HWND_MESSAGE
    }

    private static IntPtr StaticWndProc(IntPtr hWnd, uint msg, IntPtr wp, IntPtr lp)
    {
        var inst = _instance;
        if (inst != null && inst._hwnd == hWnd)
            return inst.WndProcHandler(hWnd, msg, wp, lp);
        return DefWindowProcW(hWnd, msg, wp, lp);
    }

    private static HotKeyService? _instance;

    public HotKeyService()
    {
        _instance = this;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_threadId != 0) PostThreadMessageW(_threadId, WM_APP_QUIT, IntPtr.Zero, IntPtr.Zero);
    }
}
