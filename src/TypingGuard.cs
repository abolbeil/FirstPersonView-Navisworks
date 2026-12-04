using System;
using System.Runtime.InteropServices;
using System.Text;

namespace Codex.Navisworks.FirstPerson;

/// <summary>
/// Whether the keyboard currently belongs to something the user is TYPING into.
///
/// THE BUG THIS EXISTS FOR. W A S D Q E start first person on their own, and nothing asked
/// where the keyboard was pointing. So writing a comment in Navisworks - a comment
/// containing, inevitably, the letters w, a, s, d - started the walk, swallowed the
/// keystrokes and moved the camera. The sentence never got typed, and the harder somebody
/// tried to type it the more the model moved. A plugin that stops you writing in your own
/// review comments is worse than one that never starts.
///
/// WHY THE OLD CHECK WAS NOT ENOUGH. IsHostForeground asks whether the Navisworks WINDOW is
/// in front, which it certainly is while you type into it. The question that matters is one
/// level down: which CONTROL has the keyboard.
///
/// TWO SIGNALS, EITHER IS ENOUGH. A control's class name, and its answer to WM_GETDLGCODE -
/// the message Windows itself uses to ask "do you want these keys, or shall I treat them as
/// dialog navigation?". An edit control says it wants characters; a 3D viewport does not.
/// WPF content answers through its HwndSource wrapper, so a WPF text box is caught too, and
/// that matters because Navisworks mixes MFC and WPF in one window.
///
/// DELIBERATELY NOT DLGC_WANTALLKEYS. It is tempting - it sounds like exactly the right
/// flag - but plenty of non-text controls claim it, and a false positive here is the
/// feature not working at all. WANTCHARS and HASSETSEL are what a text field answers, and
/// nothing else has much reason to.
///
/// Erring towards blocking is on purpose, but only just: refusing to auto-start costs one
/// press of the Start button, which always works and is never guarded. Failing to block
/// costs somebody their sentence.
/// </summary>
internal static class TypingGuard
{
    // Windows' own question to a control: which keys do you want for yourself?
    private const int WM_GETDLGCODE = 0x0087;

    private const int DLGC_HASSETSEL = 0x0008;   // "I have a text selection"
    private const int DLGC_WANTCHARS = 0x0080;   // "send me WM_CHAR"

    private const uint SMTO_ABORTIFHUNG = 0x0002;

    /// <summary>
    /// The decision, with Windows taken out of it so every case can be enumerated.
    /// </summary>
    /// <param name="className">The focused window's class name, or null if unknown.</param>
    /// <param name="dialogCode">
    /// Its WM_GETDLGCODE reply, or 0 when the control did not answer. Zero is NOT treated as
    /// "not text" on its own - it is simply no evidence either way, and the class name still
    /// gets a say.
    /// </param>
    internal static bool WantsText(string className, int dialogCode, bool hasCaret = false)
    {
        // THE SIGNAL THAT SHOULD HAVE BEEN FIRST. A caret is what Windows puts on screen
        // when something is accepting typed text, and it is framework-independent: the
        // in-place cell editor in Clash Detective has one, every edit box has one, and a 3D
        // viewport never does. The first version of this guard asked the control what kind
        // of thing it was; this asks what the machine is actually doing.
        //
        // It went in after the class-name and dialog-code pair failed on a real case -
        // typing a clash Description while the camera walked off.
        if (hasCaret)
        {
            return true;
        }

        if ((dialogCode & (DLGC_WANTCHARS | DLGC_HASSETSEL)) != 0)
        {
            return true;
        }

        if (string.IsNullOrEmpty(className))
        {
            return false;
        }

        var name = className.ToUpperInvariant();

        // EDIT covers Edit, RichEdit, RichEdit20W, RICHEDIT50W and the WinForms TextBox and
        // NumericUpDown - including the speed boxes in this plugin's own panel, which is a
        // welcome accident rather than a coincidence: they are text fields like any other.
        return name.Contains("EDIT")
            || name.Contains("TEXTBOX")
            || name.Contains("COMBOBOX")
            || name.Contains("SCINTILLA");
    }

    /// <summary>
    /// True when the focused control is taking text. Never throws: a guard that fails must
    /// fail towards "not typing", because the alternative is a plugin that can never start.
    /// </summary>
    internal static bool IsTextEntryFocused()
    {
        try
        {
            // Asked FIRST and on its own, because a caret settles it without needing a
            // window to answer anything: a control mid-edit may be busy, and the question
            // "is somebody typing" must not depend on getting a reply.
            if (CaretIsShowing())
            {
                return true;
            }

            var focus = FocusedWindow();
            if (focus == IntPtr.Zero)
            {
                return false;
            }

            return WantsText(ClassNameOf(focus), DialogCodeOf(focus));
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Whether the foreground thread is showing a text caret.
    ///
    /// The one signal that does not care what the control is called, which framework drew
    /// it, or whether it feels like answering messages.
    /// </summary>
    private static bool CaretIsShowing()
    {
        var info = new GUITHREADINFO { cbSize = Marshal.SizeOf(typeof(GUITHREADINFO)) };
        return GetGUIThreadInfo(0, ref info) && info.hwndCaret != IntPtr.Zero;
    }

    /// <summary>
    /// What the guard can see, for the diagnostics dump.
    ///
    /// Worth having in writing. If this ever blocks when it should not, the answer is one
    /// line of text - the class name and the dialog code of whatever holds the keyboard -
    /// rather than an afternoon of guessing at which control Navisworks focused.
    /// </summary>
    internal static string Describe()
    {
        try
        {
            var focus = FocusedWindow();
            if (focus == IntPtr.Zero)
            {
                return "keyboard focus: none visible  caret " + (CaretIsShowing() ? "yes" : "no");
            }

            var className = ClassNameOf(focus);
            var code = DialogCodeOf(focus);
            var caret = CaretIsShowing();

            return "keyboard focus: " + (string.IsNullOrEmpty(className) ? "(unnamed class)" : className)
                 + "  dlgcode 0x" + code.ToString("X4", System.Globalization.CultureInfo.InvariantCulture)
                 + "  caret " + (caret ? "yes" : "no")
                 + (WantsText(className, code, caret) ? "  -> TYPING, first person will not start" : "  -> not a text field");
        }
        catch (Exception ex)
        {
            return "keyboard focus: could not be read - " + ex.Message;
        }
    }

    /// <summary>
    /// The window holding the keyboard, across process boundaries.
    ///
    /// GetGUIThreadInfo(0) reports the FOREGROUND thread's focus without attaching to it.
    /// GetFocus alone answers only for the calling thread, which is right when Navisworks
    /// and this panel share a UI thread and silently wrong the moment they do not.
    /// </summary>
    private static IntPtr FocusedWindow()
    {
        var info = new GUITHREADINFO { cbSize = Marshal.SizeOf(typeof(GUITHREADINFO)) };
        if (GetGUIThreadInfo(0, ref info) && info.hwndFocus != IntPtr.Zero)
        {
            return info.hwndFocus;
        }

        return GetFocus();
    }

    private static string ClassNameOf(IntPtr window)
    {
        var buffer = new StringBuilder(256);
        var length = GetClassName(window, buffer, buffer.Capacity);
        return length > 0 ? buffer.ToString() : string.Empty;
    }

    /// <summary>
    /// Asks the control what keys it wants, with a timeout.
    ///
    /// SendMessageTimeout rather than SendMessage, and ABORTIFHUNG: this runs on the
    /// Navisworks UI thread inside the movement timer, and a plain send into a control that
    /// is busy - a modal dialog mid-render, another process not pumping - would freeze
    /// Navisworks itself. A guard is not worth a hang, so an unanswered question is simply
    /// no evidence.
    /// </summary>
    private static int DialogCodeOf(IntPtr window)
    {
        return SendMessageTimeout(window, WM_GETDLGCODE, IntPtr.Zero, IntPtr.Zero,
                                  SMTO_ABORTIFHUNG, 50, out var result) == IntPtr.Zero
            ? 0
            : result.ToInt32();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GUITHREADINFO
    {
        public int cbSize;
        public int flags;
        public IntPtr hwndActive;
        public IntPtr hwndFocus;
        public IntPtr hwndCapture;
        public IntPtr hwndMenuOwner;
        public IntPtr hwndMoveSize;
        public IntPtr hwndCaret;
        public int rcCaretLeft;
        public int rcCaretTop;
        public int rcCaretRight;
        public int rcCaretBottom;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetGUIThreadInfo(uint thread, ref GUITHREADINFO info);

    [DllImport("user32.dll")]
    private static extern IntPtr GetFocus();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetClassName(IntPtr window, StringBuilder text, int count);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeout(
        IntPtr window, int message, IntPtr wParam, IntPtr lParam,
        uint flags, uint timeoutMilliseconds, out IntPtr result);
}
