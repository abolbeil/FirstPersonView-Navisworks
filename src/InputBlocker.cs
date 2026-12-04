using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace Codex.Navisworks.FirstPerson;

/// <summary>
/// Owns the low level keyboard and mouse hooks, and is the authoritative source of
/// first-person key state.
///
/// Two hard constraints shape this class:
///
/// 1. The hooks MUST NOT be installed on the Navisworks UI thread. Windows dispatches low
///    level hooks by posting to the installing thread, and silently uninstalls the hook if
///    that thread fails to respond within LowLevelHooksTimeout (clamped to 1000 ms). The
///    Navisworks UI thread blocks far longer than that while redrawing a large federated
///    model, which is how key up events went missing and left the camera drifting. So the
///    hooks live on a dedicated thread with its own message pump, and the callbacks do the
///    least work possible.
///
/// 2. Key state MUST come from the hook, not from GetAsyncKeyState. Swallowing a key in a
///    WH_KEYBOARD_LL hook stops Windows updating the asynchronous key state table, so a
///    key we block is permanently invisible to GetAsyncKeyState. Blocking and polling are
///    mutually exclusive; this class blocks, therefore it tracks.
///
/// Only the keys the plugin actually consumes are swallowed. Everything else passes
/// through, so Alt+Tab and the rest of Windows keep working. Escape is tracked AND passed
/// through, so there is always a way out even if a hook has been torn down.
/// </summary>
internal sealed class InputBlocker : IDisposable
{
    private const int WhKeyboardLl = 13;
    private const int WhMouseLl = 14;
    private const int WmQuit = 0x0012;
    private const int WmUser = 0x0400;
    private const uint PmNoRemove = 0x0000;

    private const int WmKeyDown = 0x0100;
    private const int WmKeyUp = 0x0101;
    private const int WmSysKeyDown = 0x0104;
    private const int WmSysKeyUp = 0x0105;

    private const int WmLButtonDown = 0x0201;
    private const int WmLButtonUp = 0x0202;
    private const int WmRButtonDown = 0x0204;
    private const int WmRButtonUp = 0x0205;
    private const int WmMButtonDown = 0x0207;
    private const int WmMButtonUp = 0x0208;
    private const int WmMouseWheel = 0x020A;
    private const int WmXButtonDown = 0x020B;
    private const int WmXButtonUp = 0x020C;
    private const int WmMouseHWheel = 0x020E;

    // Shift and Ctrl are deliberately NOT swallowed. Modifiers do not auto-repeat, so the
    // stuck-key watchdog cannot rescue them, and a swallowed key is invisible to
    // GetAsyncKeyState - which left a dropped Ctrl key-up sinking the camera forever with
    // no way to recover. Passing them through keeps them pollable and self-correcting.
    // Bare Shift/Ctrl trigger nothing in Navisworks on their own.
    private const int VkShift = 0x10;
    private const int VkControl = 0x11;
    private const int VkEscape = 0x1B;
    private const int VkMenu = 0x12;   // Alt
    private const int VkLShift = 0xA0;
    private const int VkRShift = 0xA1;
    private const int VkLControl = 0xA2;
    private const int VkRControl = 0xA3;

    /// <summary>
    /// Held states: the movement keys. These are ALWAYS swallowed while capturing, with no
    /// modifier exception, because Ctrl is itself a movement key - it flies down - so
    /// letting Ctrl+W through would stop the walk every time someone descended while
    /// walking forward.
    /// </summary>
    private static readonly int[] MovementKeys =
    {
        (int)Keys.W, (int)Keys.A, (int)Keys.S, (int)Keys.D,
        (int)Keys.Q, (int)Keys.E, (int)Keys.C, (int)Keys.Space,
        (int)Keys.PageUp, (int)Keys.PageDown,
    };

    /// <summary>
    /// Edge-triggered actions, queued for the UI thread to run.
    ///
    /// Unlike the movement keys these are released to the application whenever Ctrl or Alt
    /// is down, so that accelerators built on the same letters still reach Navisworks -
    /// Alt+Tab out of a captured session, Ctrl+Shift+P for the panel. A discrete command
    /// has no reason to fire on a chord, and that one rule replaces what used to be a
    /// special case for Tab alone.
    ///
    /// This list and <see cref="MovementKeys"/> must stay in step with the panel's own
    /// command list. H was missing from both for a while: the panel handled it and the
    /// documentation promised it, but the hook neither queued it nor swallowed it, so
    /// pressing H while capturing did nothing here and fell through to Navisworks.
    /// </summary>
    private static readonly int[] CommandKeys =
    {
        (int)Keys.F, (int)Keys.G, (int)Keys.V, (int)Keys.X,   // sectioning
        (int)Keys.R, (int)Keys.T, (int)Keys.B,                // select, copy id, viewpoint
        (int)Keys.H, (int)Keys.U, (int)Keys.I,                // hide, unhide, isolate
        (int)Keys.P,                                          // in-view help
        (int)Keys.Tab,                                        // step to the element behind
    };

    /// <summary>Everything swallowed while capturing. Anything absent passes through.</summary>
    private static readonly int[] ConsumedKeys = Combine(MovementKeys, CommandKeys);

    /// <summary>
    /// Swallowed regardless of the key map, because they are not bindable: Space and C are
    /// fixed aliases for fly up and down, and Tab has to be ours for the depth cycle.
    /// </summary>
    private static readonly Keys[] AlwaysConsumed =
    {
        Keys.Space, Keys.C, Keys.Tab,
    };

    private static int[] Combine(int[] first, int[] second)
    {
        var result = new int[first.Length + second.Length];
        Array.Copy(first, result, first.Length);
        Array.Copy(second, 0, result, first.Length, second.Length);
        return result;
    }

    // Held as fields so the GC cannot collect the delegates while Windows holds the hooks.
    private readonly LowLevelProc keyboardProc;
    private readonly LowLevelProc mouseProc;

    private readonly int[] keyState = new int[256];
    private readonly long[] lastDownMilliseconds = new long[256];
    private readonly bool[] consumed = new bool[256];
    private readonly bool[] command = new bool[256];
    private readonly ConcurrentQueue<Keys> commandQueue = new();
    private readonly Stopwatch clock = Stopwatch.StartNew();

    private Thread? hookThread;
    private int hookThreadId;
    private IntPtr keyboardHook;
    private IntPtr mouseHook;
    private int releaseRequested;
    private int stopRequested;

    public InputBlocker()
    {
        keyboardProc = KeyboardCallback;
        mouseProc = MouseCallback;

        foreach (var vk in ConsumedKeys)
        {
            consumed[vk] = true;
        }

        foreach (var vk in CommandKeys)
        {
            command[vk] = true;
        }

        for (var i = 0; i < lastDownMilliseconds.Length; i++)
        {
            lastDownMilliseconds[i] = -1;
        }
    }

    /// <summary>
    /// True only when the thread is alive AND the keyboard hook actually installed.
    /// SetWindowsHookEx can fail, and reporting "running" in that case would suppress the
    /// polling fallback and leave the plugin with no input at all.
    /// </summary>
    public bool IsRunning => hookThread is { IsAlive: true } && Volatile.Read(ref keyboardHook) != IntPtr.Zero;

    public bool IsDown(Keys key)
    {
        var vk = (int)key;
        return vk is >= 0 and < 256 && Volatile.Read(ref keyState[vk]) != 0;
    }

    /// <summary>
    /// True if this key is swallowed while capture is running.
    ///
    /// Exposed so the ribbon accelerators can be checked against it. A shortcut built on a
    /// swallowed letter would stop working at exactly the moment it is wanted - the Stop
    /// command being the obvious case.
    /// </summary>
    /// <summary>Every key the hook queues as a discrete command. Test seam.</summary>
    internal static Keys[] QueuedCommandKeys()
    {
        var result = new Keys[CommandKeys.Length];
        for (var i = 0; i < CommandKeys.Length; i++)
        {
            result[i] = (Keys)CommandKeys[i];
        }

        return result;
    }

    internal static bool IsConsumedKey(Keys key)
    {
        var vk = (int)key;
        foreach (var consumedKey in ConsumedKeys)
        {
            if (consumedKey == vk)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Synthesises a key-up for every key this hook may have swallowed.
    ///
    /// MUST be called after the hook is uninstalled, or the events are swallowed too.
    ///
    /// This is the fix for the camera running away the moment capture STOPS. The hook eats
    /// key-ups as well as key-downs, so a key released during capture leaves Windows - and
    /// therefore Navisworks - still believing it is held. Nothing the plugin does can be
    /// noticed while it owns the keyboard, but the instant it hands control back, a
    /// Navisworks navigation tool reads that phantom key and drives the camera with it,
    /// forever. Ctrl+Alt+Del appearing to fix it is the tell: the secure attention sequence
    /// resets the keyboard state, which is exactly what was wrong.
    ///
    /// Sent unconditionally rather than only for keys that look held, because the state
    /// this is repairing is the very state that would have to be consulted to decide.
    /// A key-up for a key that was not down is harmless.
    /// </summary>
    public void ReleaseConsumedKeys()
    {
        for (var vk = 0; vk < consumed.Length; vk++)
        {
            if (!consumed[vk])
            {
                continue;
            }

            try
            {
                keybd_event((byte)vk, 0, KeyEventFKeyUp, UIntPtr.Zero);
            }
            catch
            {
                // Best effort. A refused synthetic key-up is not worth failing Stop over.
            }
        }
    }

    /// <summary>
    /// Rebuilds the swallowed and queued sets from the current key map.
    ///
    /// The sets are per-instance rather than static so a rebinding takes effect without a
    /// restart. Movement keys are swallowed but not queued - they are read as "held" every
    /// frame - while command keys are both swallowed and queued on the press.
    /// </summary>
    public void Reconfigure(Keys[] movementKeys, Keys[] commandKeys)
    {
        Array.Clear(consumed, 0, consumed.Length);
        Array.Clear(command, 0, command.Length);

        foreach (var key in AlwaysConsumed)
        {
            Mark(consumed, key);
        }

        foreach (var key in movementKeys)
        {
            Mark(consumed, key);
        }

        foreach (var key in commandKeys)
        {
            Mark(consumed, key);
            Mark(command, key);
        }

        // Rebound keys leave stale state behind, and a stale "down" is a camera that moves
        // on its own - the exact failure this plugin has already shipped twice.
        FlushInput();
    }

    private static void Mark(bool[] table, Keys key)
    {
        var vk = (int)key;
        if (vk is >= 0 and < 256)
        {
            table[vk] = true;
        }
    }

    /// <summary>
    /// Tells the hook a key is already down, for a key pressed before the hook existed.
    ///
    /// Only sound at the instant capture starts, before anything is being swallowed - after
    /// that the asynchronous key state this is read from stops being updated for blocked
    /// keys and seeding from it would inject exactly the stuck key it is meant to avoid.
    /// </summary>
    internal void SeedKeyState(Keys key, bool isDown)
    {
        var vk = (int)key;
        if (vk is >= 0 and < 256)
        {
            RecordKey(vk, isDown);
        }
    }

    /// <summary>Simulates an Escape press. Tests only.</summary>
    internal void InjectEscapeForTest(bool shiftDown)
    {
        var request = shiftDown ? (int)ReleaseRequest.Hard : (int)ReleaseRequest.Soft;
        var previous = Volatile.Read(ref releaseRequested);
        if (request > previous)
        {
            Interlocked.Exchange(ref releaseRequested, request);
        }
    }

    /// <summary>True for the discrete actions, as opposed to the held movement keys.</summary>
    internal static bool IsCommandKey(Keys key)
    {
        var vk = (int)key;
        foreach (var commandKey in CommandKeys)
        {
            if (commandKey == vk)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The accelerator rule, split out from the hook callback so it can be tested without
    /// Win32: a command key held with Ctrl or Alt is somebody else's shortcut.
    /// </summary>
    internal static bool PassesThroughAsAccelerator(Keys key, bool ctrlDown, bool altDown)
    {
        return (ctrlDown || altDown) && IsCommandKey(key);
    }

    /// <summary>
    /// Milliseconds since the last key-down report for this key, including auto-repeat.
    /// Used to detect a key that got stuck because its key-up was never delivered.
    /// </summary>
    public long MillisecondsSinceLastDown(Keys key)
    {
        var vk = (int)key;
        if (vk is < 0 or >= 256)
        {
            return long.MaxValue;
        }

        var stamp = Volatile.Read(ref lastDownMilliseconds[vk]);
        return stamp < 0 ? long.MaxValue : clock.ElapsedMilliseconds - stamp;
    }

    public void ForceUp(Keys key)
    {
        var vk = (int)key;
        if (vk is >= 0 and < 256)
        {
            Volatile.Write(ref keyState[vk], 0);
        }
    }

    /// <summary>
    /// What the user asked for by pressing Escape.
    ///
    /// The distinction exists because first person can be the DEFAULT navigation mode, in
    /// which case plain Escape has to mean "deselect" the way it does everywhere else in
    /// Navisworks, and there still has to be one gesture that genuinely leaves. Shift+Esc
    /// is that gesture, and it is deliberately built on the two keys the hook never
    /// swallows, so it works even if everything else has gone wrong.
    /// </summary>
    internal enum ReleaseRequest
    {
        None = 0,

        /// <summary>Plain Escape. Leaves capture unless first person is the default mode.</summary>
        Soft = 1,

        /// <summary>Shift+Escape. Always leaves, whatever the settings say.</summary>
        Hard = 2,
    }

    public ReleaseRequest ConsumeReleaseRequest()
    {
        return (ReleaseRequest)Interlocked.Exchange(ref releaseRequested, 0);
    }

    public bool TryDequeueCommand(out Keys key)
    {
        return commandQueue.TryDequeue(out key);
    }

    /// <summary>
    /// Forgets held keys and queued commands without touching the hooks or the mouse
    /// capture flag. Used when handing the mouse back, where a key believed to be held
    /// would immediately take it again.
    /// </summary>
    public void FlushInput()
    {
        Array.Clear(keyState, 0, keyState.Length);
        for (var i = 0; i < lastDownMilliseconds.Length; i++)
        {
            lastDownMilliseconds[i] = -1;
        }

        while (commandQueue.TryDequeue(out _))
        {
        }
    }

    public void ResetState()
    {
        Array.Clear(keyState, 0, keyState.Length);
        for (var i = 0; i < lastDownMilliseconds.Length; i++)
        {
            lastDownMilliseconds[i] = -1;   // -1 means "never", because 0 is a real time
        }
        while (commandQueue.TryDequeue(out _))
        {
        }

        Interlocked.Exchange(ref releaseRequested, 0);
        MouseCaptureEnabled = true;
    }

    public void Start()
    {
        // Guard on the THREAD, not on IsRunning. IsRunning additionally requires the hook
        // to have installed, so using it here would spawn a second pump whenever
        // SetWindowsHookEx failed, orphaning the first thread and its hooks permanently.
        if (hookThread is { IsAlive: true })
        {
            return;
        }

        ResetState();

        // Deliberately not disposed: if Wait() below times out, the hook thread may still
        // be about to call Set(), and setting a disposed event would throw on a thread
        // with no exception handler and take the whole Navisworks process down.
        var ready = new ManualResetEventSlim(false);

        hookThread = new Thread(() => HookThreadProc(ready))
        {
            IsBackground = true,
            Name = "FirstPersonView input hooks",
            Priority = ThreadPriority.AboveNormal,
        };

        hookThread.Start();
        ready.Wait(TimeSpan.FromSeconds(2));
    }

    public void Stop()
    {
        var thread = hookThread;
        if (thread is null)
        {
            ResetState();
            return;
        }

        Volatile.Write(ref stopRequested, 1);

        // Retry rather than post once and hope. If the thread has not reached GetMessage
        // yet, PostThreadMessage fails outright, and giving up here would leave global
        // hooks installed with no reference left to remove them.
        var deadline = clock.ElapsedMilliseconds + 2000;
        var exited = false;
        while (!exited && clock.ElapsedMilliseconds < deadline)
        {
            var id = (uint)Volatile.Read(ref hookThreadId);
            if (id != 0)
            {
                PostThreadMessage(id, WmQuit, IntPtr.Zero, IntPtr.Zero);
            }

            exited = thread.Join(TimeSpan.FromMilliseconds(100));
        }

        if (exited)
        {
            hookThread = null;
            Volatile.Write(ref hookThreadId, 0);
        }

        // If it did not exit, KEEP the reference so a later Stop/Dispose can try again.
        // Dropping it is what would make the hooks unremovable.
        Volatile.Write(ref stopRequested, 0);
        ResetState();
    }

    public void Dispose()
    {
        Stop();
    }

    private void HookThreadProc(ManualResetEventSlim ready)
    {
        // PostThreadMessage silently fails against a thread that has no message queue yet,
        // and Windows only creates one on first use. Force it into existence BEFORE
        // publishing the thread id, otherwise a fast Stop() loses its WM_QUIT.
        PeekMessage(out _, IntPtr.Zero, WmUser, WmUser, PmNoRemove);
        Volatile.Write(ref hookThreadId, (int)GetCurrentThreadId());

        // hMod may be zero for low level hooks: they are not injected into other processes.
        Volatile.Write(ref keyboardHook, SetWindowsHookEx(WhKeyboardLl, keyboardProc, IntPtr.Zero, 0));
        Volatile.Write(ref mouseHook, SetWindowsHookEx(WhMouseLl, mouseProc, IntPtr.Zero, 0));

        ready.Set();

        try
        {
            // GetMessage returns 0 when WM_QUIT arrives, which is how Stop() ends this loop.
            while (Volatile.Read(ref stopRequested) == 0 && GetMessage(out var message, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref message);
                DispatchMessage(ref message);
            }
        }
        finally
        {
            var kb = Volatile.Read(ref keyboardHook);
            if (kb != IntPtr.Zero)
            {
                UnhookWindowsHookEx(kb);
                Volatile.Write(ref keyboardHook, IntPtr.Zero);
            }

            var ms = Volatile.Read(ref mouseHook);
            if (ms != IntPtr.Zero)
            {
                UnhookWindowsHookEx(ms);
                Volatile.Write(ref mouseHook, IntPtr.Zero);
            }

            Volatile.Write(ref hookThreadId, 0);
        }
    }

    private IntPtr KeyboardCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode < 0)
        {
            return CallNextHookEx(keyboardHook, nCode, wParam, lParam);
        }

        var message = wParam.ToInt32();
        var isDown = message is WmKeyDown or WmSysKeyDown;
        var isUp = message is WmKeyUp or WmSysKeyUp;
        if (!isDown && !isUp)
        {
            return CallNextHookEx(keyboardHook, nCode, wParam, lParam);
        }

        var vk = NormalizeVirtualKey(Marshal.ReadInt32(lParam));

        // Escape is tracked but NOT swallowed, so there is always a way out even if this
        // hook has been torn down behind our back.
        if (vk == VkEscape)
        {
            if (isDown)
            {
                // Shift is read here rather than on the UI thread because by the time the
                // tick runs the user has usually let go, and a hard exit that only worked
                // if you kept holding Shift would be maddening.
                //
                // GetAsyncKeyState is sound for this: Shift is never swallowed, so Windows
                // still maintains its state. Escape is never swallowed either, which is
                // what makes this the one gesture that survives a torn-down hook.
                var request = IsAsyncDown(VkShift) ? (int)ReleaseRequest.Hard : (int)ReleaseRequest.Soft;

                // Max, not overwrite: a Hard request must never be downgraded by a Soft one
                // arriving before the UI thread has had a chance to read it.
                var previous = Volatile.Read(ref releaseRequested);
                if (request > previous)
                {
                    Interlocked.Exchange(ref releaseRequested, request);
                }
            }

            return CallNextHookEx(keyboardHook, nCode, wParam, lParam);
        }

        // Chords belong to the application. A command key pressed with Ctrl or Alt down is
        // an accelerator, not one of ours, so it is released untouched - which is what
        // keeps Alt+Tab working as the escape route from a captured session, and what lets
        // the ribbon shortcuts fire while capture is running.
        //
        // GetAsyncKeyState is legitimate for this test, unlike for keys we block: Alt and
        // Ctrl are deliberately never swallowed, so Windows still maintains their state.
        if (PassesThroughAsAccelerator((Keys)vk, IsAsyncDown(VkControl), IsAsyncDown(VkMenu)))
        {
            return CallNextHookEx(keyboardHook, nCode, wParam, lParam);
        }

        if (vk is < 0 or >= 256 || !consumed[vk])
        {
            return CallNextHookEx(keyboardHook, nCode, wParam, lParam);
        }

        RecordKey(vk, isDown);
        return new IntPtr(1);
    }

    /// <summary>
    /// Whether mouse buttons belong to the plugin.
    ///
    /// Turned off while the user is standing still, which is what lets the cursor become an
    /// ordinary Navisworks cursor again: clicks reach the selection tree, the ribbon and
    /// the docked panels, and Ctrl+click does Navisworks' own multi-select with no code
    /// here at all. The KEYBOARD hook stays on throughout, so pressing W is still what puts
    /// you back in the game.
    /// </summary>
    public bool MouseCaptureEnabled
    {
        get => Volatile.Read(ref mouseCaptureEnabled) != 0;
        set => Volatile.Write(ref mouseCaptureEnabled, value ? 1 : 0);
    }

    private int mouseCaptureEnabled = 1;

    private IntPtr MouseCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode < 0)
        {
            return CallNextHookEx(mouseHook, nCode, wParam, lParam);
        }

        // Standing still: the mouse is the user's again, so pass every button straight
        // through untouched.
        if (!MouseCaptureEnabled)
        {
            return CallNextHookEx(mouseHook, nCode, wParam, lParam);
        }

        var message = wParam.ToInt32();

        // Left click means "select what the crosshair is on". It is queued for the UI
        // thread rather than handled here, and still swallowed so Navisworks does not also
        // act on it at the cursor's parked position.
        if (message == WmLButtonDown)
        {
            commandQueue.Enqueue(Keys.LButton);
        }
        else if (message == WmRButtonDown)
        {
            commandQueue.Enqueue(Keys.RButton);
        }

        return ShouldBlockMouse(message)
            ? new IntPtr(1)
            : CallNextHookEx(mouseHook, nCode, wParam, lParam);
    }

    private static bool ShouldBlockMouse(int message)
    {
        // Movement is deliberately allowed through: the controller reads the cursor
        // position each tick and re-centres it.
        return message is WmLButtonDown or WmLButtonUp
            or WmRButtonDown or WmRButtonUp
            or WmMButtonDown or WmMButtonUp
            or WmXButtonDown or WmXButtonUp
            or WmMouseWheel or WmMouseHWheel;
    }

    private void RecordKey(int vk, bool isDown)
    {
        if (isDown)
        {
            var wasDown = Interlocked.Exchange(ref keyState[vk], 1);
            Volatile.Write(ref lastDownMilliseconds[vk], clock.ElapsedMilliseconds);

            // Edge trigger only. Auto-repeat re-fires this callback while a key is held.
            if (wasDown == 0 && command[vk])
            {
                commandQueue.Enqueue((Keys)vk);
            }
        }
        else
        {
            Volatile.Write(ref keyState[vk], 0);
        }
    }

    /// <summary>Test seam: drives the same state update the hook callback performs.</summary>
    internal void InjectForTest(Keys key, bool isDown)
    {
        var vk = NormalizeVirtualKey((int)key);
        if (vk is >= 0 and < 256 && consumed[vk])
        {
            RecordKey(vk, isDown);
        }
    }

    private static int NormalizeVirtualKey(int vk)
    {
        return vk switch
        {
            VkLShift or VkRShift => VkShift,
            VkLControl or VkRControl => VkControl,
            _ => vk,
        };
    }

    private delegate IntPtr LowLevelProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMessage
    {
        public IntPtr Hwnd;
        public uint Message;
        public IntPtr WParam;
        public IntPtr LParam;
        public uint Time;
        public int PointX;
        public int PointY;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern int GetMessage(out NativeMessage lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref NativeMessage lpMsg);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessage(ref NativeMessage lpMsg);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostThreadMessage(uint threadId, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool PeekMessage(out NativeMessage lpMsg, IntPtr hWnd, uint filterMin, uint filterMax, uint removeMsg);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    private const uint KeyEventFKeyUp = 0x0002;

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    private static bool IsAsyncDown(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;
}
