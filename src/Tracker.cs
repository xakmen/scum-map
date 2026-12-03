using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace ScumMap;

public enum TrackerStatus { WaitingForGame, Tracking, PausedChat, NoResponse }

/// <summary>
/// Presses SCUM's "Copy Location" key while the game is focused and reads the
/// coordinates the game puts on the clipboard. Uses no keyboard hook: key state
/// comes from Raw Input, and the clipboard is event-driven rather than polled.
/// </summary>
public sealed class Tracker : IDisposable
{
    private readonly Config cfg;
    private readonly HwndSource source;
    private readonly DispatcherTimer timer;

    private bool chatOpen;
    private bool gameWasFocused;
    private int sendsWithoutReply;
    private string? userClipboardText;
    private uint cachedPid;
    private bool cachedPidIsGame;

    public event Action<Location>? Sample;
    public event Action<TrackerStatus>? StatusChanged;
    /// <summary>Raised when the game opens or closes a screen with a mouse pointer.</summary>
    public event Action<bool>? GameUiChanged;
    public bool GameUiOpen { get; private set; }
    /// <summary>Tells whether the pointer is out because of the map screen, where the location key is still safe to press.</summary>
    public Func<bool>? MapOpen { get; set; }
    /// <summary>Raised when the game's window becomes or stops being the foreground one.</summary>
    public event Action<bool>? FocusChanged;
    public bool GameFocused { get; private set; }
    public TrackerStatus Status { get; private set; } = TrackerStatus.WaitingForGame;

    public Tracker(Config cfg, HwndSource source)
    {
        this.cfg = cfg;
        this.source = source;
        source.AddHook(WndProc);

        Native.AddClipboardFormatListener(source.Handle);

        // Keyboard via Raw Input: delivered even when the game has focus, but
        // unlike a low-level hook it does not sit in the game's input path.
        var devices = new[]
        {
            new Native.RAWINPUTDEVICE
            {
                usUsagePage = 1, usUsage = 6, // generic desktop / keyboard
                dwFlags = Native.RIDEV_INPUTSINK,
                hwndTarget = source.Handle,
            },
        };
        Native.RegisterRawInputDevices(devices, 1, (uint)Marshal.SizeOf<Native.RAWINPUTDEVICE>());

        timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(Math.Clamp(cfg.IntervalMs, 150, 5000)),
        };
        timer.Tick += (_, _) => Tick();
        timer.Start();
    }

    private void Tick()
    {
        bool focused = IsGameFocused();
        if (focused != GameFocused)
        {
            GameFocused = focused;
            FocusChanged?.Invoke(focused);
        }

        // The game only shows a mouse pointer in its inventory, map and menus.
        bool inGameUi = focused && Native.IsCursorVisible();
        if (inGameUi != GameUiOpen)
        {
            GameUiOpen = inGameUi;
            GameUiChanged?.Invoke(inGameUi);
        }

        if (!focused)
        {
            if (gameWasFocused) RestoreUserClipboard();
            gameWasFocused = false;
            sendsWithoutReply = 0;
            SetStatus(TrackerStatus.WaitingForGame);
            return;
        }
        gameWasFocused = true;

        if (chatOpen)
        {
            SetStatus(TrackerStatus.PausedChat);
            return;
        }

        // Inventory, map, menus: the pointer is out, and a text box may have the keyboard
        // (renaming an item, a search field). The key would be typed into it, so stay quiet.
        // The map screen is the exception: nothing is typed there, and a passenger
        // looking at the map still wants to see the car move.
        if (inGameUi && MapOpen?.Invoke() != true)
        {
            sendsWithoutReply = 0;
            return;
        }

        // Win+key would be a system shortcut; skip this round.
        if (Native.IsDown(Native.VK_LWIN) || Native.IsDown(Native.VK_RWIN)) return;

        SendCopyKey();
        sendsWithoutReply++;
        statSends++;
        // Only complain after about three seconds of silence, whatever the interval is.
        if (sendsWithoutReply * timer.Interval.TotalSeconds > 3) SetStatus(TrackerStatus.NoResponse);
        WriteDebugStats();
    }

    private int statSends, statReplies, statTicks;

    private void WriteDebugStats()
    {
        if (!cfg.Debug || ++statTicks * timer.Interval.TotalSeconds < 10) return;
        try
        {
            System.IO.File.AppendAllText(
                System.IO.Path.Combine(AppContext.BaseDirectory, "tracker.log"),
                $"{DateTime.Now:HH:mm:ss} sends={statSends} replies={statReplies} status={Status}{Environment.NewLine}");
        }
        catch (System.IO.IOException) { /* diagnostics only */ }
        statSends = statReplies = statTicks = 0;
    }

    private bool IsGameFocused()
    {
        IntPtr hwnd = Native.GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return false;
        Native.GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0) return false;
        // This program's own name begins like the game's ("ScumMap"). With one of its windows in front
        // (a text box in a panel, the settings) the copy key would be typed into it and letters taken for game keys.
        if (pid == (uint)Environment.ProcessId) return false;
        if (pid == cachedPid) return cachedPidIsGame;

        bool isGame = false;
        try
        {
            using Process p = Process.GetProcessById((int)pid);
            isGame = p.ProcessName.StartsWith(cfg.GameProcessPrefix, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception) { /* process exited or is inaccessible: not the game */ }

        cachedPid = pid;
        cachedPidIsGame = isGame;
        return isGame;
    }

    private void SendCopyKey()
    {
        ushort vk = (ushort)cfg.CopyKeyVk;
        ushort scan = (ushort)Native.MapVirtualKey(vk, 0);
        uint ext = IsExtendedKey(vk) ? Native.KEYEVENTF_EXTENDEDKEY : 0;

        SendKey(vk, scan, ext);

        // Release a moment later: a press and release inside one game frame can be missed.
        var release = new DispatcherTimer(DispatcherPriority.Send) { Interval = TimeSpan.FromMilliseconds(40) };
        release.Tick += (_, _) =>
        {
            release.Stop();
            SendKey(vk, scan, ext | Native.KEYEVENTF_KEYUP);
        };
        release.Start();
    }

    private static void SendKey(ushort vk, ushort scan, uint flags)
    {
        var inputs = new Native.INPUT[1];
        inputs[0].type = Native.INPUT_KEYBOARD;
        inputs[0].u.ki = new Native.KEYBDINPUT { wVk = vk, wScan = scan, dwFlags = flags };
        Native.SendInput(1, inputs, Marshal.SizeOf<Native.INPUT>());
    }

    private static bool IsExtendedKey(int vk) =>
        vk == 0x6F                    // NumPad /
        || (vk >= 0x21 && vk <= 0x28) // PgUp, PgDn, End, Home, arrows
        || vk == 0x2D || vk == 0x2E   // Insert, Delete
        || vk == 0x90                 // NumLock
        || vk == 0xA3 || vk == 0xA5;  // right Ctrl, right Alt

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Native.WM_CLIPBOARDUPDATE) OnClipboardChanged(attempt: 0);
        else if (msg == Native.WM_INPUT) OnRawInput(lParam);
        return IntPtr.Zero;
    }

    private unsafe void OnRawInput(IntPtr hRawInput)
    {
        Native.RAWINPUT_KEYBOARD raw;
        uint size = (uint)sizeof(Native.RAWINPUT_KEYBOARD);
        uint read = Native.GetRawInputData(hRawInput, Native.RID_INPUT, &raw, ref size,
            (uint)sizeof(Native.RAWINPUTHEADER));
        if (read == 0 || read == uint.MaxValue) return;
        if (raw.header.dwType != Native.RIM_TYPEKEYBOARD) return;
        if (raw.header.hDevice == IntPtr.Zero) return;                 // injected (our own key)

        int vk = raw.keyboard.VKey;
        if ((raw.keyboard.Flags & Native.RI_KEY_BREAK) != 0)           // key up
        {
            keysDown.Remove(vk);
            return;
        }
        if (!keysDown.Add(vk)) return;                                 // auto-repeat of a held key

        // A settings screen is waiting for a key to bind: it gets this press, whoever has focus.
        if (capture is not null)
        {
            // A combination is being bound: Ctrl, Alt, Shift and Win are part of it, not the key itself.
            if (captureSkipsModifiers && IsModifier(vk)) return;
            Action<int> taker = capture;
            capture = null;
            taker(vk);
            return;
        }
        if (!IsGameFocused()) return;

        if (vk == cfg.ChatKeyVk && !chatOpen)
        {
            chatOpen = true;
            return;
        }
        // SCUM keeps the chat box open after Enter sends a message; only Escape closes it.
        if (vk == Native.VK_ESCAPE && chatOpen)
        {
            chatOpen = false;
            return;
        }
        if (!chatOpen) KeyPressed?.Invoke(vk); // while typing, letters are text, not commands
    }

    private readonly System.Collections.Generic.HashSet<int> keysDown = new();
    private Action<int>? capture;

    /// <summary>Hands the next physical key press to the callback instead of treating it as a command.</summary>
    public void CaptureNextKey(Action<int> callback, bool skipModifiers = false)
    {
        capture = callback;
        captureSkipsModifiers = skipModifiers;
    }

    private bool captureSkipsModifiers;

    private static bool IsModifier(int vk) =>
        vk is Native.VK_SHIFT or Native.VK_CONTROL or Native.VK_MENU or Native.VK_LWIN or Native.VK_RWIN
        || (vk >= 0xA0 && vk <= 0xA5);

    /// <summary>Picks up a changed polling interval from the settings.</summary>
    public void ApplyInterval() => timer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(cfg.IntervalMs, 150, 5000));

    /// <summary>A physical key went down while the game had focus and the chat was closed.</summary>
    public event Action<int>? KeyPressed;

    private void OnClipboardChanged(int attempt)
    {
        string? text;
        try
        {
            text = Clipboard.ContainsText() ? Clipboard.GetText() : null;
        }
        catch (COMException)
        {
            // Another process still holds the clipboard open; try again shortly.
            if (attempt < 3)
            {
                var retry = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(25) };
                retry.Tick += (_, _) => { retry.Stop(); OnClipboardChanged(attempt + 1); };
                retry.Start();
            }
            return;
        }

        if (LocationParser.TryParse(text, out Location location))
        {
            sendsWithoutReply = 0;
            statReplies++;
            if (gameWasFocused && !chatOpen) SetStatus(TrackerStatus.Tracking);
            Sample?.Invoke(location);
        }
        else if (!string.IsNullOrEmpty(text))
        {
            userClipboardText = text;
        }
    }

    /// <summary>Puts back the text the user had copied before the game overwrote it.</summary>
    private void RestoreUserClipboard()
    {
        if (userClipboardText is null) return;
        try
        {
            if (Clipboard.ContainsText() && LocationParser.TryParse(Clipboard.GetText(), out _))
                Clipboard.SetDataObject(userClipboardText, copy: true);
        }
        catch (COMException) { /* clipboard busy: leave it as it is */ }
    }

    private void SetStatus(TrackerStatus status)
    {
        if (Status == status) return;
        Status = status;
        StatusChanged?.Invoke(status);
    }

    public void Dispose()
    {
        timer.Stop();
        Native.RemoveClipboardFormatListener(source.Handle);
        source.RemoveHook(WndProc);
        RestoreUserClipboard();
    }
}
