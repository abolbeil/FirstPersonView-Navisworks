using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Autodesk.Navisworks.Api;

namespace Codex.Navisworks.FirstPerson;

/// <summary>
/// The first-person controls. A UserControl rather than a Form so Navisworks can host it
/// as a dockable pane alongside its own panels.
/// </summary>
public sealed class FirstPersonPanel : UserControl
{
    /// <summary>
    /// Longest step the movement integrator will ever take. Without this, a redraw stall
    /// produces one enormous delta and the camera teleports across the model.
    /// </summary>
    private const double MaxStepSeconds = 0.05;

    /// <summary>How long input must be quiet before the view leaves interactive mode.</summary>
    private const double InteractiveIdleSeconds = 0.35;

    /// <summary>
    /// How long the user must stand still before the mouse is handed back to Navisworks.
    ///
    /// Long enough that pausing to read a label does not yank the cursor out mid-look,
    /// short enough that reaching for a docked panel does not feel like a wait.
    /// </summary>
    private const double IdleFreeMouseSeconds = 0.45;

    /// <summary>Keys that count as "the user is driving", for leaving the free-mouse state.</summary>
    /// <summary>Keys that mean "I am driving", for leaving the free-mouse state.</summary>
    private static Keys[] MovementKeys => KeyBindings.BoundMovementKeys();

    /// <summary>Hold time at which the section slide reaches its maximum rate.</summary>
    private const double SlideRampSeconds = 6.0;

    /// <summary>
    /// How much of the slide speed one tap moves the plane. Small, because a tap is for
    /// placing a cut exactly, not for travelling.
    /// </summary>
    private const double TapStepFraction = 0.02;

    /// <summary>How long the key must be held before the tap becomes a continuous slide.</summary>
    private const double SlideHoldThresholdSeconds = 0.3;

    /// <summary>Fastest the section slide gets from holding the key down.</summary>
    private const double SlideRampMaxFactor = 16.0;

    /// <summary>
    /// Height of the fixed strip at the bottom of the panel holding the two settings, the
    /// buttons and the status line.
    /// </summary>
    internal const int BottomStripHeight = 114;

    private const int RowHeight = 26;

    // Sized so a full row fits the narrowest pane Navisworks will allow (290px) after the
    // vertical scrollbar and borders take their share - about 250px of usable width. Wider
    // than that and a horizontal scrollbar appears, which is what hid the left-hand column.
    private const int Gutter = 8;
    private const int ScrollbarAllowance = 20;

    // 60, not 150. This is a FLOOR on row width, and a floor wider than the pane is not a
    // safety net - it is the overhang that WinForms then scrolls sideways to reveal. At 150
    // any pane narrower than 178px clipped its own left edge; at 60 the rows shrink with the
    // pane all the way down, and stop only where a label would have no room left at all.
    private const int MinimumContentWidth = 60;

    /// <summary>
    /// Everything polled as a discrete command: the bound command keys plus the two mouse
    /// buttons, which are not part of the key map.
    /// </summary>
    private static Keys[] CommandKeys
    {
        get
        {
            var bound = KeyBindings.BoundCommandKeys();
            var all = new Keys[bound.Length + 2];
            Array.Copy(bound, all, bound.Length);
            all[bound.Length] = Keys.LButton;
            all[bound.Length + 1] = Keys.RButton;
            return all;
        }
    }

    /// <summary>
    /// Shown in the Help dialog rather than inline. Inline it either clipped, scrolled, or
    /// wrapped mid-line once the pane was narrowed, and monospace columns need a minimum
    /// width the user must stay free to go below.
    /// </summary>
    internal const string CommandReference =
        "FIRST PERSON VIEW  " + BuildInfo.Stamp + "\r\n" +
        "\r\n" +
        "MOVEMENT\r\n" +
        "\r\n" +
        "  W A S D        Walk and strafe\r\n" +
        "  Mouse          Look around\r\n" +
        "  Shift          Sprint\r\n" +
        "  E / Space      Fly up\r\n" +
        "  Q / C          Fly down\r\n" +
        "  Esc            Stop first person\r\n" +
        "  W A S D        Also STARTS first person,\r\n" +
        "                 when the setting below is on\r\n" +
        "                 - never while you are typing\r\n" +
        "  Stand still    Only if the setting below is\r\n" +
        "                 on: the mouse becomes a\r\n" +
        "                 normal Navisworks mouse after\r\n" +
        "                 a second, so you can use the\r\n" +
        "                 ribbon, the selection tree\r\n" +
        "                 and every docked panel. Click\r\n" +
        "                 and Ctrl+click multi-select\r\n" +
        "                 as usual. W A S D takes the\r\n" +
        "                 mouse back.\r\n" +
        "  Shift + Esc    Stop, and do not let W A S D\r\n" +
        "                 start it again until Start\r\n" +
        "\r\n" +
        "SECTIONING\r\n" +
        "\r\n" +
        "  F              Horizontal cut at eye level\r\n" +
        "  G              Vertical cut along the view\r\n" +
        "  PgUp / PgDn    Move the active plane.\r\n" +
        "                 A TAP nudges it a fixed\r\n" +
        "                 small step, the same every\r\n" +
        "                 time. HOLDING slides it, and\r\n" +
        "                 speeds up the longer you hold\r\n" +
        "  Shift + PgUp   Sprint multiplier on top\r\n" +
        "  V              Flip which side is kept\r\n" +
        "  X              Clear all cuts\r\n" +
        "\r\n" +
        "CROSSHAIR   acts on the centre of the view\r\n" +
        "\r\n" +
        "  Left click     Select the element\r\n" +
        "  Ctrl + click   Add it to the selection,\r\n" +
        "                 or take it out again. Click\r\n" +
        "                 as many as you like; they\r\n" +
        "                 all stay selected.\r\n" +
        "  Right click    Clear the selection\r\n" +
        "  R              Select the element\r\n" +
        "  T              Copy its element ID\r\n" +
        "  B              Save a viewpoint\r\n" +
        "  P              Open this list in a window\r\n" +
        "                 (releases the mouse; press W\r\n" +
        "                 to walk again afterwards)\r\n" +
        "\r\n" +
        "  Tab            Select the element BEHIND\r\n" +
        "                 this one. Press again to go\r\n" +
        "                 deeper, Shift+Tab to come\r\n" +
        "                 back out. Use it when\r\n" +
        "                 insulation covers the pipe.\r\n" +
        "                 A left click KEEPS what Tab\r\n" +
        "                 found - it does not jump\r\n" +
        "                 back to the front element.\r\n" +
        "\r\n" +
        "VISIBILITY\r\n" +
        "\r\n" +
        "  H              Hide it\r\n" +
        "  I              Isolate it - hide everything\r\n" +
        "                 else, leaving just this one\r\n" +
        "\r\n" +
        "                 H and I act on the SELECTION\r\n" +
        "                 when there is one, so you can\r\n" +
        "                 Ctrl+click several elements\r\n" +
        "                 and hide or isolate the lot.\r\n" +
        "                 With nothing selected they\r\n" +
        "                 act on the crosshair.\r\n" +
        "  U              Put back what you hid in here\r\n" +
        "  Shift + U      Unhide the whole model\r\n" +
        "\r\n" +
        "RIBBON   works any time, capturing or not\r\n" +
        "\r\n" +
        "  Ctrl+Shift+P   Show or hide the panel\r\n" +
        "  Ctrl+Shift+I   Start capture\r\n" +
        "  Ctrl+Shift+O   Stop capture\r\n" +
        "  Ctrl+Shift+K   Open this reference\r\n" +
        "  Ctrl+Shift+J   Open the settings\r\n" +
        "\r\n" +
        "SETTINGS   remembered between sessions\r\n" +
        "\r\n" +
        "  Reach them three ways: Ctrl+Shift+J,\r\n" +
        "  the Settings button in the panel, or\r\n" +
        "  the tick boxes at the panel bottom.\r\n" +
        "\r\n" +
        "  Use as default navigation\r\n" +
        "    W A S D starts first person by\r\n" +
        "    itself, from anywhere. Pressing W is\r\n" +
        "    how you say you want to walk, so\r\n" +
        "    nothing else should be needed.\r\n" +
        "    Esc stops. Shift+Esc stops and stays\r\n" +
        "    stopped. Capture also comes back\r\n" +
        "    after you Alt+Tab away and return.\r\n" +
        "\r\n" +
        "  Start on Navisworks start   OFF\r\n" +
        "    Begins capture once a model is\r\n" +
        "    open - never over an empty scene.\r\n" +
        "\r\n" +
        "  Free the mouse when standing still  OFF\r\n" +
        "    Off, first person stays on until\r\n" +
        "    you press Esc. On, standing still\r\n" +
        "    hands the cursor back so you can\r\n" +
        "    click and Ctrl+click; any movement\r\n" +
        "    key takes it again.\r\n" +
        "\r\n" +
        "NOTES\r\n" +
        "\r\n" +
        "  FPS MODE ON in the top right corner\r\n" +
        "  means the keyboard belongs to the\r\n" +
        "  plugin. It names the way out.\r\n" +
        "\r\n" +
        "  The mouse is locked while capturing.\r\n" +
        "  Losing focus always frees it, whatever\r\n" +
        "  the settings say.\r\n" +
        "\r\n" +
        "  Picking ignores section planes: it can\r\n" +
        "  return an element you have cut away.\r\n" +
        "\r\n" +
        "  The cut plane is drawn, not real geometry.\r\n" +
        "  It is never saved into the model.\r\n" +
        "\r\n" +
        "  Anything held with Ctrl or Alt is left to\r\n" +
        "  Navisworks, so the ribbon shortcuts above\r\n" +
        "  and Alt+Tab all still work while you are\r\n" +
        "  captured. Movement keys are the exception\r\n" +
        "  - Ctrl flies down, so Ctrl+W has to keep\r\n" +
        "  walking you forward.\r\n" +
        "\r\n" +
        "  Tab orders what it finds by bounding box,\r\n" +
        "  so it can offer a near miss as a stop.\r\n" +
        "  Navisworks has no multi-hit pick at all.";

    private static readonly (string Name, byte R, byte G, byte B)[] OverlayColours =
    {
        ("Cyan", 0, 190, 255),
        ("Yellow", 255, 214, 0),
        ("Magenta", 255, 0, 200),
        ("Red", 255, 60, 60),
        ("Green", 60, 220, 120),
        ("Orange", 255, 140, 0),
        ("White", 255, 255, 255),
    };

    /// <summary>The live panel, so the Start/Stop ribbon commands can reach it.</summary>
    internal static FirstPersonPanel? Active { get; private set; }

    private readonly HashSet<Keys> latchedKeys = new();
    private readonly Timer movementTimer = new();
    private readonly Label statusLabel = new();
    private readonly NumericUpDown walkSpeedBox = new();
    private readonly NumericUpDown sprintMultiplierBox = new();
    private readonly NumericUpDown lookSensitivityBox = new();
    private readonly NumericUpDown sectionStepBox = new();
    private readonly NumericUpDown planeOpacityBox = new();
    private readonly CheckBox invertLookXBox = new();
    private readonly CheckBox invertLookYBox = new();
    private readonly CheckBox showPlaneBox = new();
    private readonly CheckBox defaultNavigationBox = new();
    private readonly CheckBox startWithNavisworksBox = new();
    private readonly CheckBox freeMouseBox = new();
    private readonly ComboBox planeColourBox = new();
    private readonly Button startButton = new();
    private readonly Button stopButton = new();
    private readonly Button sectionDiagnosticsButton = new();
    private readonly Button settingsButton = new();
    private readonly InputBlocker inputBlocker = new();
    private readonly SectionPlaneController sectionController = new();
    private readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();

    private bool mouseLookEnabled;
    private bool suppressNextMouseMove;

    /// <summary>Where the cursor actually was after the last warp. See the tick for why.</summary>
    private Point cursorAnchor;

    /// <summary>
    /// True while capture is running but the mouse has been handed back, because the user
    /// stopped moving. The keyboard is still ours; the mouse is not.
    /// </summary>
    private bool mouseFree;

    /// <summary>Cursor.Show/Hide are counted, so the calls have to be balanced.</summary>
    private bool cursorHidden;

    private bool cameraStateSaved;
    private CameraMode savedCameraMode;
    private Tool savedTool;

    /// <summary>
    /// The document tool as of the PREVIOUS timer tick, and the tick before that.
    ///
    /// Two deep on purpose. The key-down that auto-starts first person reaches Navisworks
    /// first, because the hook is not installed yet - and W is Navisworks' own shortcut for
    /// the Full Navigation Wheel. So by the time Start runs, the tool may already have been
    /// changed BY THE KEYSTROKE THAT STARTED US, and saving it then means handing back a
    /// steering wheel nobody asked for on the way out. Reported exactly that way: "clicked W
    /// and navigate then clicked escape, the wheel appears and he dont want it".
    ///
    /// The sample from a tick earlier predates the keystroke, so that is the one restored.
    /// </summary>
    private Tool toolLastTick = Tool.Select;

    /// <summary>Set only around the auto-start path, so the tool history is used there.</summary>
    private bool startedByMovementKey;

    private Tool toolTickBefore = Tool.Select;

    private bool toolHistoryKnown;
    private double savedLinearSpeed;
    private double savedAngularSpeed;

    /// <summary>
    /// True only when capture was taken away by something outside the user's control -
    /// in practice, Navisworks losing focus. Nothing else may re-arm.
    /// </summary>
    private bool rearmAfterFocusLoss;

    /// <summary>Edge latch for Escape, so holding it does not fire once per frame.</summary>
    private bool escapeLatched;

    /// <summary>Per-key edge latches for the movement keys that start first person.</summary>
    private readonly HashSet<Keys> movementKeysLatched = new();

    /// <summary>
    /// Keys seen going from up to down in this process, and therefore genuinely held.
    ///
    /// The only trustworthy source at capture start. Cleared as soon as it is used.
    /// </summary>
    private readonly List<Keys> observedKeyDowns = new();
    private bool interactiveModeHeld;
    private double yaw;
    private double pitch;
    private double lastTickSeconds;
    private double lastInputSeconds;
    private double slideHoldSeconds;
    private int slideHoldDirection;
    private bool inTick;

    /// <summary>
    /// Set by Shift+Esc. Suppresses the automatic re-arm for the rest of the session, so
    /// "get me out of here" actually means out - without it, default navigation would put
    /// the user straight back into capture a fraction of a second later, which would read
    /// as the plugin refusing to let go.
    /// </summary>
    private bool hardExitThisSession;

    /// <summary>Throttles the re-arm poll so it is not attempted every 16ms frame.</summary>
    private double nextRearmCheckSeconds;

    /// <summary>Throttles the "am I still the size of my pane?" check.</summary>
    private double nextFitCheckSeconds;

    public FirstPersonPanel()
    {
        Dock = DockStyle.Fill;

        // Deliberately no MinimumSize. Setting one gave the host a reason to keep the
        // control at that size inside a much taller pane, which is how the settings ended
        // up clipped to three rows with dead space beneath them.
        MinimumSize = Size.Empty;

        // ------------------------------------------------------------------------------
        // ONE child, absolute coordinates, no layout manager anywhere.
        //
        // Five TableLayoutPanel attempts lost controls silently and differently each time,
        // and a sixth arrangement - a Fill panel plus a Dock=Bottom strip - left the whole
        // control sitting at about 200px inside a 400px pane, with the settings clipped to
        // three rows and dead space underneath. Two docked siblings negotiate their sizes
        // with each other and with the host, and this host does something none of those
        // negotiations expect.
        //
        // So there is now exactly one child filling the pane, everything inside it is
        // placed at fixed coordinates, and AutoScroll handles a pane too short to show it
        // all. There is nothing left to negotiate.
        //
        // The buttons and the status line come FIRST, at the top. In a pane the user can
        // drag down to nothing, the controls that must never be unreachable should not be
        // the ones that scroll away.
        // ------------------------------------------------------------------------------
        // Vertical scrolling only - enforced by the panel type, not by the scrollbar flags.
        //
        // Setting HorizontalScroll.Enabled = false was the obvious fix and does not work.
        // Those flags control the SCROLLBAR; they do not stop WinForms scrolling the content
        // itself, which it does through ScrollControlIntoView whenever a child takes focus.
        // That path ignores them entirely, so clicking Stop still shoved the whole column
        // sideways and cut the left edge off every label - "Start" rendering as "art".
        // ContentPanel refuses the horizontal component of that scroll at source.
        var form = new ContentPanel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
        };

        form.HorizontalScroll.Enabled = false;
        form.HorizontalScroll.Visible = false;
        form.HorizontalScroll.Maximum = 0;

        formPanel = form;

        var y = Gutter;

        var buttonRow = new Panel { Height = 24 };
        startButton.Text = "Start";
        startButton.Click += (_, _) => Start();
        stopButton.Text = "Stop";
        stopButton.Enabled = false;
        stopButton.Click += (_, _) => StopFromButton();
        settingsButton.Text = "Settings";
        settingsButton.Click += (_, _) => ShowSettings(this);

        buttonRow.Controls.Add(startButton);
        buttonRow.Controls.Add(stopButton);
        buttonRow.Controls.Add(settingsButton);
        buttonRow.Resize += (_, _) =>
        {
            // Three equal buttons across the full width, so the row looks deliberate at any
            // pane size rather than trailing off into grey.
            var each = Math.Max(40, (buttonRow.ClientSize.Width - 8) / 3);
            startButton.SetBounds(0, 0, each, 23);
            stopButton.SetBounds(each + 4, 0, each, 23);
            settingsButton.SetBounds((each * 2) + 8, 0, buttonRow.ClientSize.Width - (each * 2) - 8, 23);
        };

        y = AddFullWidth(form, buttonRow, y, 24);

        sectionDiagnosticsButton.Text = "Keys && conflicts";
        sectionDiagnosticsButton.Click += (_, _) => ShowKeyMap(this);
        y = AddFullWidth(form, sectionDiagnosticsButton, y, 23);

        statusLabel.Text = "Press Start, or press W.";
        statusLabel.AutoSize = false;
        statusLabel.TextAlign = ContentAlignment.TopLeft;
        y = AddFullWidth(form, statusLabel, y, 50);

        defaultNavigationBox.Checked = DefaultNavigationEnabled;
        y = AddCheckRow(form, defaultNavigationBox, "Use as default navigation", y);

        startWithNavisworksBox.Checked = PluginSettings.GetBool(PluginSettings.StartWithNavisworksKey);
        y = AddCheckRow(form, startWithNavisworksBox, "Start on Navisworks start", y);

        freeMouseBox.Checked = FreeMouseWhenIdle;
        y = AddCheckRow(form, freeMouseBox, "Free the mouse when standing still", y);

        freeMouseBox.CheckedChanged += (_, _) =>
        {
            PluginSettings.SetBool(PluginSettings.FreeMouseWhenIdleKey, freeMouseBox.Checked);

            // Turning it off mid-session must take the mouse straight back, not wait for
            // the user to walk somewhere.
            if (!freeMouseBox.Checked && mouseLookEnabled && mouseFree)
            {
                CaptureMouse();
            }
        };

        defaultNavigationBox.CheckedChanged += (_, _) =>
        {
            PluginSettings.SetBool(PluginSettings.DefaultNavigationKey, defaultNavigationBox.Checked);
            hardExitThisSession = false;
            ApplyModeSettings();
            SetStatus(mouseLookEnabled ? CapturingStatus() : ReadyStatus());
        };

        startWithNavisworksBox.CheckedChanged += (_, _) =>
            PluginSettings.SetBool(PluginSettings.StartWithNavisworksKey, startWithNavisworksBox.Checked);

        y += 8;
        y = AddNumberRow(form, "Walk speed", walkSpeedBox, y, 0.2m, 1000m, 25m, 1m);
        y = AddNumberRow(form, "Sprint multiplier", sprintMultiplierBox, y, 1m, 20m, 5m, 0.5m);
        y = AddNumberRow(form, "Look sensitivity", lookSensitivityBox, y, 0.01m, 2m, 0.18m, 0.01m);
        y = AddNumberRow(form, "Slide speed", sectionStepBox, y, 0.1m, 10000m, 25m, 1m);

        y += 6;
        y = AddCheckRow(form, invertLookXBox, "Invert look X", y);
        y = AddCheckRow(form, invertLookYBox, "Invert look Y", y);

        y += 6;
        y = AddCheckRow(form, showPlaneBox, "Show cut plane", y);

        planeColourBox.DropDownStyle = ComboBoxStyle.DropDownList;
        foreach (var colour in OverlayColours)
        {
            planeColourBox.Items.Add(colour.Name);
        }

        planeColourBox.SelectedIndex = 0;
        y = AddComboRow(form, "Cut plane colour", planeColourBox, y);
        y = AddNumberRow(form, "Cut plane opacity", planeOpacityBox, y, 0.05m, 1m, 0.35m, 0.05m);

        // Scroll vertically only, and only as far as the content actually goes. Width zero
        // is what stops a horizontal scrollbar ever appearing.
        form.AutoScrollMinSize = new Size(0, y + Gutter);
        form.Resize += (_, _) => Relayout();

        Controls.Add(form);
        Relayout();

        // Set after the layout exists: assigning Checked on an unparented control does not
        // always survive to the rendered state.
        showPlaneBox.Checked = true;

        showPlaneBox.CheckedChanged += (_, _) => ApplyOverlaySettings();
        planeOpacityBox.ValueChanged += (_, _) => ApplyOverlaySettings();
        planeColourBox.SelectedIndexChanged += (_, _) => ApplyOverlaySettings();
        ApplyOverlaySettings();

        lastTickSeconds = clock.Elapsed.TotalSeconds;
        movementTimer.Interval = 16;
        movementTimer.Tick += (_, _) => OnMovementTick();
        movementTimer.Start();

        KeyDown += OnControllerKeyDown;
        KeyUp += OnControllerKeyUp;

        Active = this;

        // First thing the user sees, and the answer to both "did my rebuild install?" and
        // "is default navigation actually on?".
        SetStatus(ReadyStatus());
    }

    public bool IsCapturing => mouseLookEnabled;

    /// <summary>Begins mouse and keyboard capture. Safe to call when already capturing.</summary>
    public void Start()
    {
        if (mouseLookEnabled)
        {
            return;
        }

        try
        {
            StartCore();
        }
        catch (Exception ex)
        {
            Stop();
            SetStatus("Could not start: " + ex.Message);
        }
    }

    private void StartCore()
    {
        rearmAfterFocusLoss = false;
        escapeLatched = true;   // ignore an Escape still held from a previous release
        ApplyKeyBindings();
        RememberCameraState();
        InitializeAnglesFromCurrentView();
        if (!anglesKnown)
        {
            throw new InvalidOperationException(
                "the current view direction could not be read, so first person would have " +
                "swung the camera. Press \"Keys && conflicts\" and send the diagnostics.");
        }

        suppressNextMouseMove = true;
        latchedKeys.Clear();
        slideHoldSeconds = 0;
        slideHoldDirection = 0;
        lastTickSeconds = clock.Elapsed.TotalSeconds;
        lastInputSeconds = lastTickSeconds;
        SetSetupControlsEnabled(false);
        inputBlocker.Start();
        inputBlocker.MouseCaptureEnabled = true;

        // Seed ONLY keys observed transitioning up-to-down in this process, never keys the
        // asynchronous table merely claims are down.
        //
        // That table freezes at its last value while a key is blocked, so a key held when
        // capture began still reads DOWN long after capture ended - Windows never delivered
        // the key-up that would have cleared it. Seeding from it made Stop followed by Start
        // walk away immediately and unstoppably, which is the same stale-bit bug as before
        // wearing a different hat. An observed transition is proof; the table is not.
        foreach (var key in observedKeyDowns)
        {
            inputBlocker.SeedKeyState(key, true);
        }

        observedKeyDowns.Clear();

        // Take Navisworks out of whatever navigation tool it was in.
        //
        // The key-down that started capture reached Navisworks, because the hook was not
        // installed yet. If it was in Walk or Fly, that key-down started ITS continuous
        // motion too - and the matching key-up is then swallowed by our hook, so it never
        // learns to stop. Two navigators driving one camera, one of which cannot be told to
        // stop. Select does not navigate, so this ends it.
        try
        {
            var document = Autodesk.Navisworks.Api.Application.ActiveDocument;
            if (document is not null)
            {
                document.Tool.Value = Tool.Select;
            }
        }
        catch
        {
            // Restored on Stop regardless.
        }
        mouseFree = false;
        SetCursorVisible(false);
        CenterCursor();
        cursorAnchor = System.Windows.Forms.Cursor.Position;
        Focus();

        ViewCentre.Invalidate();
        SectionOverlay.ShowCrosshair = true;
        ApplyModeSettings();
        SectionOverlay.Notify("First person on.  P for help,  Esc to stop.");

        // Set LAST, once everything it implies is actually true.
        mouseLookEnabled = true;
        SectionOverlay.ShowModeBadge = true;
        SetStatus(CapturingStatus());
    }

    /// <summary>Ends capture and restores the cursor. Safe to call when not capturing.</summary>
    public void Stop()
    {
        if (!mouseLookEnabled)
        {
            return;
        }

        mouseLookEnabled = false;
        SectionOverlay.ShowCrosshair = false;
        SectionOverlay.ShowHelpOverlay = false;
        SectionOverlay.ShowModeBadge = false;
        SectionOverlay.RequestRedraw();
        EndInteractiveIfHeld();
        inputBlocker.Stop();

        // AFTER the hook is gone, so the synthetic key-ups are not swallowed as well.
        // Without this, a key released during capture stays "down" as far as Windows is
        // concerned and whatever Navisworks does next inherits a phantom held key.
        inputBlocker.ReleaseConsumedKeys();
        System.Windows.Forms.Cursor.Clip = Rectangle.Empty;
        SetCursorVisible(true);
        RestoreCameraState();
        mouseFree = false;
        SectionOverlay.MouseFree = false;
        latchedKeys.Clear();
        slideHoldSeconds = 0;
        slideHoldDirection = 0;
        escapeLatched = false;
        movementKeysLatched.Clear();
        observedKeyDowns.Clear();

        // Cleared here so it can only ever be set again by the focus-loss branch itself.
        // Every other route out - Escape, the Stop button, the ribbon, a closing document -
        // means the user is done, and the plugin must not quietly take the keyboard back.
        rearmAfterFocusLoss = false;

        // Drop the depth cycle and the hide list, but do NOT unhide anything: the user
        // hid those on purpose and expects them to stay hidden after stepping out of
        // first person. Only the handles are released, because a document close disposes
        // them underneath us and every later member access would throw.
        DepthPick.Invalidate();
        var stillHidden = ModelActions.HiddenHereCount;
        ModelActions.ForgetHiddenHere();

        SetSetupControlsEnabled(true);
        SetStatus(stillHidden == 0
            ? "Stopped. Press Start to capture again."
            : $"Stopped. {stillHidden} element(s) left hidden - use Navisworks Unhide All to restore.");
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape)
        {
            Stop();
            return true;
        }

        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Stop();
            movementTimer.Stop();
            movementTimer.Dispose();
            inputBlocker.Dispose();

            // Only the panel that still owns the overlay may clear it. Navisworks can
            // construct a replacement pane before destroying the old one.
            if (ReferenceEquals(Active, this))
            {
                SectionOverlay.Clear();
                Active = null;
            }
        }

        base.Dispose(disposing);
    }

    private void ApplyOverlaySettings()
    {
        SectionOverlay.Visible = showPlaneBox.Checked;
        SectionOverlay.Opacity = (double)planeOpacityBox.Value;

        var index = planeColourBox.SelectedIndex;
        if (index >= 0 && index < OverlayColours.Length)
        {
            var colour = OverlayColours[index];
            SectionOverlay.SetColor(colour.R, colour.G, colour.B);
        }

        SectionOverlay.RequestRedraw();
    }

    /// <summary>
    /// One row of the settings list, remembered so its width can be recomputed when the
    /// pane is resized.
    ///
    /// This is arithmetic, not a layout manager - the distinction matters, because every
    /// layout manager tried in this pane silently dropped controls. But a fixed-width column
    /// in a resizable pane looks wrong next to Navisworks' own panes, which fill their
    /// width edge to edge, so the widths are recomputed on Resize.
    /// </summary>
    private readonly struct PanelRow
    {
        public PanelRow(Control? label, Control? field, int y, int height, bool fullWidth)
        {
            Label = label;
            Field = field;
            Y = y;
            Height = height;
            FullWidth = fullWidth;
        }

        public Control? Label { get; }
        public Control? Field { get; }
        public int Y { get; }
        public int Height { get; }
        public bool FullWidth { get; }
    }

    private readonly List<PanelRow> rows = new();
    private Panel? formPanel;

    /// <summary>
    /// An AutoScroll panel that will scroll up and down but never sideways.
    ///
    /// WinForms scrolls a scrollable container to bring a newly focused child into view, via
    /// ScrollToControl. It does that whether or not the horizontal scrollbar is enabled,
    /// visible, or has a maximum of zero - those properties describe the BAR, and this path
    /// does not go through the bar. So every click on Start, Stop or a checkbox could shift
    /// the entire column left by however far that control overhung the client area, which is
    /// what chopped the left edge off the buttons and every label.
    ///
    /// Vertical scrolling is left alone, because scrolling a focused control into view
    /// vertically is genuinely useful in a pane the user can drag short.
    /// </summary>
    internal sealed class ContentPanel : Panel
    {
        protected override Point ScrollToControl(Control activeControl)
        {
            var wanted = base.ScrollToControl(activeControl);
            return new Point(DisplayRectangle.X, wanted.Y);
        }

        /// <summary>Test seam: what the scroll-into-view path would do to this panel.</summary>
        internal Point ScrollDecisionFor(Control activeControl) => ScrollToControl(activeControl);
    }

    /// <summary>
    /// Sizes this control to its parent when the host has not done it for us.
    ///
    /// Dock = Fill is a request to the PARENT's layout engine, and it is only honoured if
    /// the parent runs one. A Navisworks dock pane hosting the control in its own scrolling
    /// viewport does not, and the result is a UserControl sitting at its 150x150 default in
    /// the middle of a 320x640 pane - which is precisely the "swallowed with gaps of grey
    /// background" the pane kept coming back with. The attribute on the dock pane plugin is
    /// the real fix; this is the guarantee that does not depend on it, and it costs one
    /// size comparison four times a second.
    /// </summary>
    private void FitToParent()
    {
        var parent = Parent;
        if (parent is null)
        {
            return;
        }

        var target = parent.ClientSize;
        if (!ShouldResizeTo(Width, Height, target.Width, target.Height))
        {
            return;
        }

        SetBounds(0, 0, target.Width, target.Height);
        Relayout();
    }

    /// <summary>
    /// Whether the control should take its host's size. Pure, so every case is testable.
    /// </summary>
    internal static bool ShouldResizeTo(int width, int height, int hostWidth, int hostHeight)
    {
        // A host reporting no size at all is mid-layout, not asking for a zero-sized child.
        // Resizing to it would collapse the pane and there would be nothing left to click.
        if (hostWidth < 2 || hostHeight < 2)
        {
            return false;
        }

        // Two pixels of tolerance, so a host that keeps a small margin around its child is
        // not fought four times a second for the rest of the session.
        return Math.Abs(width - hostWidth) > 2 || Math.Abs(height - hostHeight) > 2;
    }

    protected override void OnParentChanged(EventArgs e)
    {
        base.OnParentChanged(e);

        if (Parent is not null)
        {
            Parent.ClientSizeChanged -= OnHostResized;
            Parent.ClientSizeChanged += OnHostResized;
        }

        FitToParent();
    }

    private void OnHostResized(object? sender, EventArgs e) => FitToParent();

    /// <summary>What the pane actually measures, for the diagnostics report.</summary>
    internal string DescribeLayout()
    {
        var host = Parent is null
            ? "none"
            : Parent.GetType().Name + " " + Parent.ClientSize.Width + "x" + Parent.ClientSize.Height;

        var inner = formPanel is null
            ? "none"
            : formPanel.ClientSize.Width + "x" + formPanel.ClientSize.Height
              + " scrolled " + formPanel.AutoScrollPosition.X + "," + formPanel.AutoScrollPosition.Y;

        return "Panel: " + Width + "x" + Height + "   host: " + host + "   content: " + inner
             + "   rows: " + rows.Count;
    }

    /// <summary>
    /// How wide a row may be inside a content area of this width.
    ///
    /// The invariant that matters is <c>Gutter + RowWidthFor(w) &lt;= w</c>: content must
    /// never overhang the client area. An overhanging control is the thing WinForms tries to
    /// scroll into view, and that sideways scroll is what cut the left edge off the buttons
    /// - "Start" rendering as "art". The previous version took Math.Max of a 150px floor and
    /// the usable width, which does the opposite: in any pane narrower than 178px it
    /// deliberately made the content wider than the space it had to sit in.
    ///
    /// So the floor is applied first and then capped by what actually fits. Below that the
    /// rows just get narrower, which looks cramped - and cramped is a great deal better than
    /// a pane that scrolls its own buttons off the side.
    /// </summary>
    internal static int RowWidthFor(int clientWidth)
    {
        var usable = clientWidth - Gutter - ScrollbarAllowance;
        var wanted = Math.Max(MinimumContentWidth, usable);
        return Math.Max(1, Math.Min(wanted, clientWidth - Gutter));
    }

    /// <summary>Recomputes every row's width for the pane's current width.</summary>
    private void Relayout()
    {
        if (formPanel is null)
        {
            return;
        }

        // Leave room for the vertical scrollbar whether or not it is showing, so appearing
        // and disappearing does not shuffle the whole list sideways.
        var available = RowWidthFor(formPanel.ClientSize.Width);

        foreach (var row in rows)
        {
            if (row.FullWidth)
            {
                row.Label?.SetBounds(Gutter, row.Y, available, row.Height);
                continue;
            }

            // Fields sit against the right edge and take a fixed share, so the numbers line
            // up in a column however wide the pane is.
            var fieldWidth = Math.Max(64, Math.Min(110, available / 3));
            var labelWidth = Math.Max(48, available - fieldWidth - 8);

            row.Label?.SetBounds(Gutter, row.Y, labelWidth, row.Height);
            row.Field?.SetBounds(Gutter + labelWidth + 8, row.Y, fieldWidth, row.Height);
        }
    }

    /// <summary>Label on the left, number box on the right. Returns the next free Y.</summary>
    private int AddNumberRow(
        Panel host, string labelText, NumericUpDown input, int y,
        decimal min, decimal max, decimal value, decimal increment)
    {
        var label = new Label
        {
            Text = labelText,
            AutoSize = false,
            TextAlign = ContentAlignment.MiddleLeft,
        };

        input.Minimum = min;
        input.Maximum = max;
        input.Value = value;
        input.DecimalPlaces = 2;
        input.Increment = increment;

        host.Controls.Add(label);
        host.Controls.Add(input);
        rows.Add(new PanelRow(label, input, y, RowHeight - 4, false));
        return y + RowHeight;
    }

    /// <summary>Full-width checkbox. Returns the next free Y.</summary>
    private int AddCheckRow(Panel host, CheckBox box, string text, int y)
    {
        box.Text = text;
        box.AutoSize = false;
        host.Controls.Add(box);
        rows.Add(new PanelRow(box, null, y, RowHeight - 6, true));
        return y + RowHeight - 4;
    }

    /// <summary>Label plus drop-down. Returns the next free Y.</summary>
    private int AddComboRow(Panel host, string labelText, ComboBox box, int y)
    {
        var label = new Label
        {
            Text = labelText,
            AutoSize = false,
            TextAlign = ContentAlignment.MiddleLeft,
        };

        host.Controls.Add(label);
        host.Controls.Add(box);
        rows.Add(new PanelRow(label, box, y, RowHeight - 4, false));
        return y + RowHeight;
    }

    /// <summary>A full-width control that is not a settings row: buttons, the status line.</summary>
    private int AddFullWidth(Panel host, Control control, int y, int height)
    {
        host.Controls.Add(control);
        rows.Add(new PanelRow(control, null, y, height, true));
        return y + height + 4;
    }

    // Only reached when capture is off, because the hook swallows keys while it is on.
    private void OnControllerKeyDown(object? sender, KeyEventArgs e)
    {
        var key = NormalizeKey(e.KeyCode);

        if (key == Keys.Escape)
        {
            Stop();
            return;
        }

        if (IsCommandKey(key) && latchedKeys.Add(key))
        {
            HandleSectionCommand(key);
        }
    }

    private void OnControllerKeyUp(object? sender, KeyEventArgs e)
    {
        latchedKeys.Remove(NormalizeKey(e.KeyCode));
    }

    private void OnMovementTick()
    {
        // A WinForms Timer does not serialise its handler, and Start()/Stop() block on
        // Join/Wait which pump messages on this STA thread. Without this guard a nested
        // tick runs mid-transition and consumes suppressNextMouseMove, which showed up as
        // a camera jolt on every Start.
        if (inTick)
        {
            return;
        }

        inTick = true;
        try
        {
            TickCore();
        }
        catch (Exception ex)
        {
            // Never let this reach the Navisworks message loop. Stopping also prevents the
            // failure repeating 60 times a second and releases the hooks and cursor.
            Stop();
            SetStatus("Stopped after an error: " + ex.Message);
        }
        finally
        {
            inTick = false;
        }
    }

    private void TickCore()
    {
        var nowSeconds = clock.Elapsed.TotalSeconds;
        var deltaSeconds = nowSeconds - lastTickSeconds;
        lastTickSeconds = nowSeconds;

        // Four times a second, confirm the pane is still the size of its host. Docking,
        // undocking, floating and a monitor change all resize the host, and not every one of
        // them raises an event a hosted control can subscribe to. This is one integer
        // comparison that does nothing at all in the normal case.
        if (nowSeconds >= nextFitCheckSeconds)
        {
            nextFitCheckSeconds = nowSeconds + 0.25;
            FitToParent();
        }

        if (!mouseLookEnabled)
        {
            ApplyCursorState();
            // Sampled BEFORE the movement keys are examined, so this tick's sample still
            // predates any tool change the trigger key is about to cause.
            SampleCurrentTool();
            TryStartFromMovementKey(nowSeconds);
            TryRearm(nowSeconds);
            return;
        }

        // A low level keyboard hook swallows input for the whole desktop, so never hold
        // capture once Navisworks stops being the foreground application. This applies even
        // in default-navigation mode: whatever the settings say, the plugin must not eat
        // the keyboard of the app the user just switched to.
        if (!IsHostForeground())
        {
            var wantsRearm = IsDefaultNavigation;
            Stop();

            // Set AFTER Stop, which clears it: this is the one release the plugin is
            // allowed to undo by itself.
            rearmAfterFocusLoss = wantsRearm;
            SetStatus(wantsRearm
                ? "Released (Navisworks lost focus). Comes back when you return."
                : "Released (Navisworks lost focus).");
            return;
        }

        // Clicking into a text box while walking hands the keyboard over, for the same
        // reason the start is blocked: the hook is swallowing keys desktop-wide, and the
        // person now has a caret blinking at them. Treated like losing focus rather than
        // like Escape, so walking resumes by itself once they click back into the model.
        if (TypingGuard.IsTextEntryFocused())
        {
            var wantsRearmAfterTyping = IsDefaultNavigation;
            Stop();
            rearmAfterFocusLoss = wantsRearmAfterTyping;
            SetStatus(wantsRearmAfterTyping
                ? "Released so you can type. Click back in the model to walk again."
                : "Released so you can type.");
            return;
        }

        // Escape is deliberately never swallowed by the hook, so both routes work: the
        // hook records the press, and Windows still updates the raw key state.
        var escapeDown = IsPhysicallyDown(Keys.Escape);
        var release = ClassifyEscape(
            inputBlocker.ConsumeReleaseRequest(),
            escapeDown,
            escapeLatched,
            IsPhysicallyDown(Keys.ShiftKey));

        escapeLatched = escapeDown;

        // Escape ALWAYS stops. It is the one key everybody reaches for without thinking,
        // and it is pressed precisely when something already feels wrong - so it must never
        // mean something clever. Deselecting is the right mouse button's job now.
        //
        // Shift+Esc additionally stays stopped: with WASD-starts-first-person switched on,
        // plain Escape would otherwise be undone by the next W. Shift+Esc means "and leave
        // me alone", until Start is pressed again.
        if (release != InputBlocker.ReleaseRequest.None)
        {
            hardExitThisSession = release == InputBlocker.ReleaseRequest.Hard;
            Stop();
            SetStatus(hardExitThisSession
                ? "Stopped. Press Start, or Shift is released - W A S D will not restart it."
                : ReadyStatus());
            return;
        }

        // Clamp AFTER reading the real elapsed time. A stalled redraw must slow the
        // camera down, never launch it across the model.
        deltaSeconds = Math.Min(MaxStepSeconds, Math.Max(0.0005, deltaSeconds));

        DispatchSectionCommands();

        ApplyCursorState();

        // A document can be closed or replaced while capture is running. Driving a camera
        // that no longer exists throws once per frame, and the tick's own error handler
        // would stop capture anyway - but with an error message that blames the user's
        // last keystroke rather than the file they just closed.
        if (Autodesk.Navisworks.Api.Application.ActiveDocument is null)
        {
            Stop();
            SetStatus("Released: no document is open.");
            return;
        }

        // Standing still means the mouse belongs to Navisworks. Nothing below this runs:
        // no cursor clip, no warp to centre, no mouse-look - so the pointer behaves exactly
        // as it does outside the plugin, over the ribbon, the selection tree and every
        // docked panel. Pressing a movement key is what takes it back.
        if (mouseFree)
        {
            UpdateSectionSlide(deltaSeconds);

            if (!AnyMovementKeyHeld())
            {
                if (SectionOverlay.ToastPending)
                {
                    SectionOverlay.RequestRedraw();
                }

                return;
            }

            CaptureMouse();
        }

        var bounds = NavigationBoundsScreenRectangle();
        if (!bounds.IsEmpty)
        {
            // Re-assert every tick: the window can move or resize, and Windows drops the
            // clip on focus changes. Any other process can clear it too.
            System.Windows.Forms.Cursor.Clip = bounds;
        }

        var center = NavigationCenterScreenPoint();
        var cursor = System.Windows.Forms.Cursor.Position;

        // Measured against where the cursor ACTUALLY ended up last frame, not against where
        // it was asked to go. Those are not the same point: Cursor.Position writes through
        // SetCursorPos in physical pixels while WinForms works in scaled ones, so on any
        // display with scaling the warp lands a pixel off - consistently, in the same
        // direction, sixty times a second. That is a steady one-way yaw drift, and which
        // way it leans depends on where the centre falls against the rounding, which is
        // exactly the "sometimes left, sometimes right" symptom. Cursor.Clip can bite the
        // same way by clamping the warp at an edge.
        var mouseDx = cursor.X - cursorAnchor.X;
        var mouseDy = cursor.Y - cursorAnchor.Y;

        // A delta larger than half the view is never a real mouse movement - it means the
        // cursor was clamped or warped. Discard rather than snap the camera.
        if (!bounds.IsEmpty &&
            (Math.Abs(mouseDx) > bounds.Width / 2 || Math.Abs(mouseDy) > bounds.Height / 2))
        {
            mouseDx = 0;
            mouseDy = 0;
        }

        if (suppressNextMouseMove)
        {
            mouseDx = 0;
            mouseDy = 0;
            suppressNextMouseMove = false;
        }

        CenterCursor(center);

        // Read back rather than assuming it took. This one line is what stops the drift.
        cursorAnchor = System.Windows.Forms.Cursor.Position;

        var forward = ForwardFromAngles();
        var movementInput = ReadMovementInput(forward);
        var hasLookChange = mouseDx != 0 || mouseDy != 0;
        var hasMovement = !movementInput.IsZero;

        UpdateSectionSlide(deltaSeconds);

        if (!hasLookChange && !hasMovement)
        {
            if (nowSeconds - lastInputSeconds > InteractiveIdleSeconds)
            {
                EndInteractiveIfHeld();
            }

            // Only when asked for. Standing still handing the mouse back is useful - it is
            // what makes Ctrl+click multi-select reachable without leaving - but a mode
            // that changes while the user is not touching anything is hard to trust, and
            // the cursor reappearing reads as the plugin having dropped out. Escape is
            // instant and unambiguous, so by default first person stays first person.
            if (FreeMouseWhenIdle && nowSeconds - lastInputSeconds > IdleFreeMouseSeconds)
            {
                FreeMouse();
            }

            // A toast has to be repainted to vanish, and nothing else is asking for a
            // redraw once the user stops moving.
            if (SectionOverlay.ToastPending)
            {
                SectionOverlay.RequestRedraw();
            }

            return;
        }

        lastInputSeconds = nowSeconds;

        var sensitivity = (double)lookSensitivityBox.Value;

        // Navisworks world axes are right handed with +Z up, and ForwardFromAngles measures
        // yaw counter-clockwise from +X when viewed from above. Moving the mouse right must
        // therefore DECREASE yaw, otherwise looking right turns the camera left.
        var yawSign = invertLookXBox.Checked ? 1.0 : -1.0;
        var pitchSign = invertLookYBox.Checked ? 1.0 : -1.0;

        yaw += yawSign * mouseDx * sensitivity;
        pitch += pitchSign * mouseDy * sensitivity;
        pitch = Clamp(pitch, -89, 89);

        if (hasLookChange)
        {
            forward = ForwardFromAngles();
            movementInput = ReadMovementInput(forward);
        }

        var document = Autodesk.Navisworks.Api.Application.ActiveDocument;
        if (document is null)
        {
            return;
        }

        BeginInteractiveIfNeeded(document);

        var viewpoint = document.CurrentViewpoint.CreateCopy();
        try
        {
            ConfigureFirstPersonViewpoint(viewpoint);

            if (!movementInput.IsZero)
            {
                var speed = (double)walkSpeedBox.Value;
                if (Held(Keys.ShiftKey))
                {
                    speed *= (double)sprintMultiplierBox.Value;
                }

                var step = Normalize(movementInput) * speed * deltaSeconds;
                viewpoint.Position = viewpoint.Position + step;
            }

            viewpoint.AlignDirection(forward);
            viewpoint.AlignUp(Vector3D.UnitZ);
            document.CurrentViewpoint.CopyFrom(viewpoint);

            // The Tab cycle is sampled from one viewpoint and belongs to it. Dropping it
            // here means the first Tab after any movement re-samples where you are now
            // looking, and only consecutive Tabs from a standstill walk deeper - which is
            // the behaviour people expect from Tab in Revit.
            DepthPick.Invalidate();


            // AFTER the write, so the projection reads the camera we just set rather than
            // the previous frame's - and only while the view is still, so a measurement
            // never lands mid-turn.
            var activeView = document.ActiveView;
            if (activeView is not null)
            {
                ViewCentre.Update(
                    activeView,
                    viewpoint.Position,
                    forward,
                    viewpoint.HasFocalDistance ? viewpoint.FocalDistance : 0.0,
                    !hasLookChange);
            }
        }
        finally
        {
            // Viewpoint wraps an unmanaged handle. At 60 Hz, leaving these to the
            // finalizer builds up native memory the GC cannot see or schedule against.
            (viewpoint as IDisposable)?.Dispose();
        }
    }

    /// <summary>
    /// Reads movement keys from the physical keyboard rather than from hook events.
    ///
    /// This is what stops the camera drifting after the user lets go. Hook delivery can be
    /// dropped entirely during a redraw stall, so any state built from key up/down events
    /// can get stuck. Hook state is authoritative here, with a poll as fallback.
    /// </summary>
    private Vector3D ReadMovementInput(Vector3D forward)
    {
        // right = forward x up for a right handed, Z-up world. The reverse order gives the
        // LEFT vector, which is what swapped A and D.
        var right = Normalize(forward.Cross(Vector3D.UnitZ));
        var up = Vector3D.UnitZ;

        // Read through the key map, so a rebinding takes effect here without touching this
        // method. Space, C and Ctrl stay fixed aliases: they are conventions rather than
        // choices, and leaving them unbindable keeps the map short enough to read.
        var movement = Vector3D.Zero;
        if (Held(KeyBindings.Get(BindableAction.Forward))) movement = movement + forward;
        if (Held(KeyBindings.Get(BindableAction.Back))) movement = movement - forward;
        if (Held(KeyBindings.Get(BindableAction.Right))) movement = movement + right;
        if (Held(KeyBindings.Get(BindableAction.Left))) movement = movement - right;
        if (Held(Keys.Space) || Held(KeyBindings.Get(BindableAction.FlyUp))) movement = movement + up;

        // Ctrl is NOT a fly-down alias any more. It was a convenience - one more way to say
        // C - and it cost the modifier Navisworks uses for multi-select. Ctrl+click now adds
        // to the selection the way it does everywhere else in Navisworks, which is worth far
        // more than a second key for going down.
        if (Held(KeyBindings.Get(BindableAction.FlyDown)) || Held(Keys.C))
        {
            movement = movement - up;
        }

        return movement;
    }

    /// <summary>
    /// Edge-detects the section shortcuts on the timer thread.
    ///
    /// These deliberately do NOT run inside the hook callback: placing a clip plane calls
    /// into the COM API and requests a redraw, which can easily exceed the low level hook
    /// timeout and get the hook silently uninstalled.
    /// </summary>
    private void DispatchSectionCommands()
    {
        while (inputBlocker.TryDequeueCommand(out var queued))
        {
            // Latch here too, otherwise a hook torn down mid-press lets the poll below
            // re-fire the same toggle and cancel the plane just placed.
            latchedKeys.Add(queued);

            if (!SkipWhileMouseFree(queued))
            {
                HandleSectionCommand(queued);
            }
        }

        // Also poll, for the same reason Held() ORs its two sources: a key the hook is
        // really swallowing is invisible here, so this cannot double-fire, but it keeps
        // the shortcuts alive if the hook has been torn down.
        //
        // The "cannot double-fire" guarantee holds only for input the hook SWALLOWS, and
        // that is why the mouse button is excluded. Once the mouse is handed back while
        // standing still, clicks pass through untouched - so GetAsyncKeyState sees every
        // one of them, this poll fires SelectUnderCrosshair, and the selection the user
        // just made by clicking is instantly overwritten by whatever the crosshair happens
        // to be pointing at. That is the "it keeps re-selecting the original element" bug.
        // The mouse has a hook of its own and needs no fallback.
        foreach (var key in CommandKeys)
        {
            if (key is Keys.LButton or Keys.RButton)
            {
                latchedKeys.Remove(key);
                continue;
            }

            if (SkipWhileMouseFree(key))
            {
                latchedKeys.Remove(key);
                continue;
            }

            if (IsPhysicallyDown(key))
            {
                if (latchedKeys.Add(key))
                {
                    HandleSectionCommand(key);
                }
            }
            else
            {
                latchedKeys.Remove(key);
            }
        }
    }

    /// <summary>
    /// Slides the active plane, accelerating the longer the key is held.
    ///
    /// A fixed rate is a poor fit for BIM: nudging a plane through a duct wants millimetres
    /// while crossing a tower wants metres per second. The rate ramps quadratically from
    /// 1x to <see cref="SlideRampMaxFactor"/>x over <see cref="SlideRampSeconds"/> seconds
    /// of continuous holding, and resets the moment the key is released or reversed, so a
    /// short tap is still precise.
    /// </summary>
    private void UpdateSectionSlide(double deltaSeconds)
    {
        var direction = 0;
        if (Held(KeyBindings.Get(BindableAction.SectionUp))) direction += 1;
        if (Held(KeyBindings.Get(BindableAction.SectionDown))) direction -= 1;

        if (direction == 0 || direction != slideHoldDirection)
        {
            slideHoldSeconds = 0;
            slideHoldDirection = direction;
        }

        if (direction == 0 || !sectionController.HasActivePlane)
        {
            return;
        }

        var wasHeld = slideHoldSeconds > 0;
        slideHoldSeconds += deltaSeconds;
        lastInputSeconds = clock.Elapsed.TotalSeconds;

        double step;
        double ramp;

        if (!wasHeld)
        {
            // A TAP is a single fixed nudge, not a slice of a rate. Rate times frame time
            // makes the smallest possible movement depend on how fast the machine happens
            // to be drawing, which is why nudging a plane through a duct was so fiddly:
            // one tap moved a different amount every time. A tap is now the same distance
            // always, and small enough to place a cut precisely.
            ramp = 1.0;
            step = direction * (double)sectionStepBox.Value * TapStepFraction;
        }
        else if (slideHoldSeconds < SlideHoldThresholdSeconds)
        {
            // Between the tap and the slide there is a short dead zone, so a slightly long
            // press does not add a lurch on top of the nudge the user already got.
            return;
        }
        else
        {
            ramp = SlideRampFactor(slideHoldSeconds - SlideHoldThresholdSeconds);
            step = direction * (double)sectionStepBox.Value * ramp * deltaSeconds;
        }

        if (Held(Keys.ShiftKey))
        {
            step *= (double)sprintMultiplierBox.Value;
        }

        sectionController.Slide(step);
        ReportSectionState(ramp);
    }

    internal static double SlideRampFactor(double heldSeconds)
    {
        if (heldSeconds <= 0)
        {
            return 1.0;
        }

        var progress = Math.Min(1.0, heldSeconds / SlideRampSeconds);
        return 1.0 + ((SlideRampMaxFactor - 1.0) * progress * progress);
    }

    private void BeginInteractiveIfNeeded(Document document)
    {
        if (interactiveModeHeld)
        {
            return;
        }

        try
        {
            // Held across the whole movement gesture, not per frame. This is the same
            // level-of-detail drop-out Navisworks uses for its own mouse navigation, and
            // it is the single biggest win against stutter on large federated models.
            document.ActiveView?.StartInteractive();
            interactiveModeHeld = true;
        }
        catch
        {
            interactiveModeHeld = false;
        }
    }

    private void EndInteractiveIfHeld()
    {
        if (!interactiveModeHeld)
        {
            return;
        }

        interactiveModeHeld = false;
        try
        {
            Autodesk.Navisworks.Api.Application.ActiveDocument?.ActiveView?.EndInteractive();
        }
        catch
        {
            // Counter is already unbalanced at this point; nothing useful to do.
        }
    }

    private void HandleSectionCommand(Keys key)
    {
        var document = Autodesk.Navisworks.Api.Application.ActiveDocument;
        if (document is null)
        {
            return;
        }

        // The mouse buttons are not bindable - they are the pointer, not a key map entry.
        if (key == Keys.LButton)
        {
            Report(ModelActions.SelectUnderCrosshair(Held(Keys.ControlKey)));
            return;
        }

        if (key == Keys.RButton)
        {
            ClearSelectionAndSelectTool();
            return;
        }

        var action = KeyBindings.ActionFor(key);
        if (action is null)
        {
            return;
        }

        var eye = document.CurrentViewpoint.Value.Position;

        switch (action.Value)
        {
            case BindableAction.CutHorizontal:
                sectionController.ToggleHorizontal(eye);
                break;
            case BindableAction.CutVertical:
                sectionController.ToggleVertical(eye, ForwardFromAngles());
                break;
            case BindableAction.FlipPlane:
                sectionController.FlipActive();
                break;
            case BindableAction.ClearCuts:
                sectionController.ClearAll();
                break;

            // Model actions do not touch the section state, so they report directly.
            case BindableAction.Select:
                Report(ModelActions.SelectUnderCrosshair(Held(Keys.ControlKey)));
                return;
            case BindableAction.CopyId:
                Report(ModelActions.CopyIdentityToClipboard());
                return;
            case BindableAction.SaveViewpoint:
                Report(ModelActions.SaveViewpoint());
                return;

            case BindableAction.Hide:
                Report(ModelActions.HideSelectionOrCrosshair());
                return;
            case BindableAction.Isolate:
                Report(ModelActions.IsolateSelectionOrCrosshair());
                return;
            case BindableAction.Unhide:
                Report(ModelActions.Unhide(Held(Keys.ShiftKey)));
                return;

            case BindableAction.DepthCycle:
                Report(ModelActions.CycleDepth(Held(Keys.ShiftKey) ? -1 : 1));
                return;

            case BindableAction.Help:
                ShowHelpPopup();
                return;

            default:
                return;
        }

        ReportSectionState(1.0);
    }

    /// <summary>
    /// Reports to both places: the panel's status line, and on screen next to the
    /// crosshair. Only the second one is any use while capturing, because that is where
    /// the user is actually looking.
    /// </summary>
    private void Report(string message)
    {
        SetStatus(message);
        SectionOverlay.Notify(message);
    }

    private void ReportSectionState(double ramp)
    {
        string text;
        if (sectionController.LastError.Length > 0)
        {
            text = "Sectioning: " + sectionController.LastError;
        }
        else
        {
            text = sectionController.Describe();
            if (ramp > 1.05)
            {
                text += $"  slide x{ramp:0.#}";
            }
        }

        SetStatus(text);

        // Slide updates fire every tick, so only announce discrete section changes.
        if (ramp <= 1.05)
        {
            SectionOverlay.Notify(text);
        }
    }

    /// <summary>
    /// Assigns the status text only when it actually changes. Sliding a plane calls this
    /// every tick, and assigning Label.Text unconditionally invalidates and repaints the
    /// control 60 times a second for no reason.
    /// </summary>
    private void SetStatus(string text)
    {
        if (!string.Equals(statusLabel.Text, text, StringComparison.Ordinal))
        {
            statusLabel.Text = text;
        }
    }

    /// <summary>
    /// Opens the command reference in its own window, where it can be sized properly
    /// instead of fighting the docked pane for width.
    /// </summary>
    /// <summary>
    /// Opens the command reference. Static, and reached from the ribbon, because the
    /// panel is a docked pane of user-chosen size - there is no width at which a
    /// monospace reference reliably fits inside it.
    /// </summary>
    /// <summary>
    /// The two persisted options, in their own window.
    ///
    /// They are also checkboxes in the panel, but the panel is a dock pane the user sizes
    /// freely and those checkboxes have now failed to appear twice. A dialog sizes itself,
    /// cannot be clipped by a parent, and is reachable from the ribbon - so there is always
    /// a way to reach these settings that does not depend on the panel laying out correctly.
    /// </summary>
    internal static void ShowSettings(System.Windows.Forms.Control? owner)
    {
        try
        {
            using var dialog = new Form
            {
                Text = "First Person View - settings",
                StartPosition = FormStartPosition.CenterParent,
                FormBorderStyle = FormBorderStyle.FixedToolWindow,
                MinimizeBox = false,
                MaximizeBox = false,
                ClientSize = new Size(460, 290),
            };

            var defaultNav = new CheckBox
            {
                Text = "Use first person as the default navigation",
                AutoSize = true,
                Location = new Point(16, 18),
                Checked = DefaultNavigationEnabled,
            };

            var defaultNavNote = new Label
            {
                Text = "Esc clears the selection and stays in first person.\r\nShift+Esc is the way out.",
                AutoSize = true,
                Location = new Point(36, 42),
                ForeColor = SystemColors.GrayText,
            };

            var autoStart = new CheckBox
            {
                Text = "Start on Navisworks start",
                AutoSize = true,
                Location = new Point(16, 92),
                Checked = PluginSettings.GetBool(PluginSettings.StartWithNavisworksKey),
            };

            var autoStartNote = new Label
            {
                Text = "Begins capture once a model is open - never over an empty scene.",
                AutoSize = true,
                Location = new Point(36, 116),
                ForeColor = SystemColors.GrayText,
            };

            var freeMouse = new CheckBox
            {
                Text = "Free the mouse when standing still",
                AutoSize = true,
                Location = new Point(16, 148),
                Checked = FreeMouseWhenIdle,
            };

            var freeMouseNote = new Label
            {
                Text = "Off: first person stays on until Esc.  On: standing still gives the\r\n"
                       + "cursor back so you can click and Ctrl+click; W A S D takes it again.",
                AutoSize = true,
                Location = new Point(36, 172),
                ForeColor = SystemColors.GrayText,
            };

            freeMouse.CheckedChanged += (_, _) =>
            {
                PluginSettings.SetBool(PluginSettings.FreeMouseWhenIdleKey, freeMouse.Checked);
                if (Active is { IsDisposed: false } live)
                {
                    live.OnSettingsChanged();
                }
            };

            var pathNote = new Label
            {
                Text = "Stored in " + PluginSettings.FilePath,
                AutoSize = false,
                Location = new Point(16, 216),
                Size = new Size(428, 32),
                ForeColor = SystemColors.GrayText,
            };

            var close = new Button
            {
                Text = "Close",
                Location = new Point(370, 254),
                Size = new Size(75, 26),
                DialogResult = DialogResult.OK,
            };

            defaultNav.CheckedChanged += (_, _) =>
            {
                PluginSettings.SetBool(PluginSettings.DefaultNavigationKey, defaultNav.Checked);
                if (Active is { IsDisposed: false } panel)
                {
                    panel.OnSettingsChanged();
                }
            };

            autoStart.CheckedChanged += (_, _) =>
                PluginSettings.SetBool(PluginSettings.StartWithNavisworksKey, autoStart.Checked);

            dialog.Controls.Add(defaultNav);
            dialog.Controls.Add(defaultNavNote);
            dialog.Controls.Add(autoStart);
            dialog.Controls.Add(autoStartNote);
            dialog.Controls.Add(freeMouse);
            dialog.Controls.Add(freeMouseNote);
            dialog.Controls.Add(pathNote);
            dialog.Controls.Add(close);
            dialog.AcceptButton = close;

            if (owner is null)
            {
                dialog.ShowDialog();
            }
            else
            {
                dialog.ShowDialog(owner);
            }
        }
        catch
        {
            // Never let a settings window take Navisworks down with it.
        }
    }

    /// <summary>Re-reads the settings after something else changed them.</summary>
    internal void OnSettingsChanged()
    {
        try
        {
            // Turning the mode on again clears a previous Shift+Esc, which would otherwise
            // keep suppressing the re-arm for the rest of the session.
            hardExitThisSession = false;

            defaultNavigationBox.Checked = DefaultNavigationEnabled;
            startWithNavisworksBox.Checked = PluginSettings.GetBool(PluginSettings.StartWithNavisworksKey);
            freeMouseBox.Checked = FreeMouseWhenIdle;

            if (!FreeMouseWhenIdle && mouseLookEnabled && mouseFree)
            {
                CaptureMouse();
            }

            ApplyModeSettings();
            SetStatus(mouseLookEnabled ? CapturingStatus() : ReadyStatus());
        }
        catch
        {
            // Cosmetic refresh; never worth throwing over.
        }
    }

    /// <summary>
    /// The idle status line. It names the build and both settings, so "which build is this
    /// and is default navigation actually on?" is answerable without finding a checkbox.
    /// </summary>
    internal static string ReadyStatus()
    {
        var defaultNav = DefaultNavigationEnabled ? "on" : "off";
        var autoStart = PluginSettings.GetBool(PluginSettings.StartWithNavisworksKey) ? "on" : "off";

        // Two short lines rather than one long one: the label is only as wide as the pane,
        // and a single line wrapped mid-value read as corrupted text.
        return "Ready.  Press Start, or W.\r\n"
             + BuildInfo.Stamp + "\r\n"
             + "W-start " + defaultNav + "   autostart " + autoStart;
    }

    /// <summary>
    /// P opens the controls in a window rather than painting them over the model.
    ///
    /// WHY IT STOPS FIRST. The mouse belongs to first person: it is hidden, clipped to the
    /// view and re-centred every frame. A window you cannot click, scroll or select text in
    /// is not help, so P hands the mouse back and the window behaves like any other window.
    /// Closing it leaves you where you were standing; W walks again.
    ///
    /// The old behaviour drew the list over the view, which kept your hands on the keys but
    /// could not be read on a busy model and could not be copied from.
    /// </summary>
    private void ShowHelpPopup()
    {
        Stop();
        SetStatus("Help is open. Close it, then press W to walk again.");

        // W A S D must not restart first person behind the window. The dialog is a Form,
        // not a text field, so the typing guard has nothing to say about it - this is the
        // one case that needs its own flag.
        helpOpen = true;
        try
        {
            ShowHelp(this);
        }
        finally
        {
            helpOpen = false;
            SetStatus(ReadyStatus());
        }
    }

    /// <summary>True while the controls window is open. See ShowHelpPopup.</summary>
    private bool helpOpen;

    internal static void ShowHelp(System.Windows.Forms.Control? owner)
    {
        try
        {
            using var dialog = new Form
            {
                Text = "First Person View - controls",
                StartPosition = FormStartPosition.CenterParent,
                FormBorderStyle = FormBorderStyle.SizableToolWindow,
                MinimizeBox = false,
                MaximizeBox = false,
                ClientSize = new Size(400, 560),
            };

            var body = new Label
            {
                AutoSize = true,
                Font = new Font("Consolas", 9f),
                Padding = new Padding(12),
                Text = CommandReference,
            };

            // Scrolls only if the user shrinks the window below the text.
            var scroller = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
            scroller.Controls.Add(body);

            dialog.Controls.Add(scroller);

            if (owner is null)
            {
                dialog.ShowDialog();
            }
            else
            {
                dialog.ShowDialog(owner);
            }
        }
        catch
        {
            // Help is never important enough to interrupt anything.
        }
    }

    /// <summary>
    /// The key map: what each action is bound to, whether Navisworks claims it, and two
    /// ways to fix it - pick a key yourself, or let the plugin choose.
    ///
    /// Auto assign only moves bindings that actually collide, and reports every change. A
    /// keyboard that silently rearranged itself would be worse than the conflict.
    /// </summary>
    internal static void ShowKeyMap(System.Windows.Forms.Control? owner)
    {
        try
        {
            using var dialog = new Form
            {
                Text = "First Person View - keys",
                StartPosition = FormStartPosition.CenterParent,
                FormBorderStyle = FormBorderStyle.SizableToolWindow,
                MinimizeBox = false,
                MaximizeBox = false,
                ClientSize = new Size(560, 520),
            };

            var list = new ListBox
            {
                Location = new Point(12, 12),
                Size = new Size(536, 330),
                Font = new Font("Consolas", 9f),
            };

            var note = new Label
            {
                Location = new Point(12, 350),
                Size = new Size(536, 62),
                ForeColor = SystemColors.GrayText,
            };

            void Refresh()
            {
                var selected = list.SelectedIndex;
                list.Items.Clear();

                var conflicts = 0;
                foreach (var entry in KeyBindings.Catalogue)
                {
                    var key = KeyBindings.Get(entry.Action);
                    var taken = KeyConflicts.IsTakenByNavisworks(key);
                    if (taken)
                    {
                        conflicts++;
                    }

                    list.Items.Add(
                        (taken ? "!  " : "   ")
                        + KeyConflicts.Name(key).PadRight(12)
                        + entry.Description.PadRight(30)
                        + (taken ? "used by Navisworks" : string.Empty));
                }

                list.SelectedIndex = selected >= 0 && selected < list.Items.Count ? selected : -1;

                note.Text = conflicts == 0
                    ? "No conflicts with Navisworks' own shortcuts."
                    : conflicts + " binding(s) marked ! are also Navisworks shortcuts. While first "
                      + "person is running the plugin swallows them, so the clash only shows on the "
                      + "very first keypress - the one that starts first person.";
            }

            var reassign = new Button
            {
                Text = "Reassign...",
                Location = new Point(12, 420),
                Size = new Size(100, 26),
            };

            var auto = new Button
            {
                Text = "Auto assign",
                Location = new Point(120, 420),
                Size = new Size(100, 26),
            };

            var reset = new Button
            {
                Text = "Defaults",
                Location = new Point(228, 420),
                Size = new Size(90, 26),
            };

            var copy = new Button
            {
                Text = "Copy report",
                Location = new Point(326, 420),
                Size = new Size(100, 26),
            };

            var close = new Button
            {
                Text = "Close",
                Location = new Point(468, 420),
                Size = new Size(80, 26),
                DialogResult = DialogResult.OK,
            };

            reassign.Click += (_, _) =>
            {
                if (list.SelectedIndex < 0 || list.SelectedIndex >= KeyBindings.Catalogue.Length)
                {
                    note.Text = "Select a line first, then press Reassign.";
                    return;
                }

                var action = KeyBindings.Catalogue[list.SelectedIndex].Action;
                var chosen = PromptForKey(dialog, KeyBindings.DescriptionFor(action));
                if (chosen == Keys.None)
                {
                    return;
                }

                KeyBindings.Set(action, chosen);
                Active?.ApplyKeyBindings();
                Refresh();
            };

            auto.Click += (_, _) =>
            {
                var changes = KeyBindings.AutoAssign(KeyConflicts.IsTakenByNavisworks);
                Active?.ApplyKeyBindings();
                Refresh();

                if (changes.Count == 0)
                {
                    note.Text = "Nothing to move - no binding collides with a Navisworks shortcut.";
                    return;
                }

                var summary = new StringBuilder("Moved: ");
                foreach (var (action, from, to) in changes)
                {
                    summary.Append(KeyBindings.DescriptionFor(action))
                           .Append(' ').Append(KeyConflicts.Name(from))
                           .Append(" to ").Append(KeyConflicts.Name(to)).Append(".  ");
                }

                note.Text = summary.ToString();
            };

            reset.Click += (_, _) =>
            {
                KeyBindings.ResetDefaults();
                Active?.ApplyKeyBindings();
                Refresh();
                note.Text = "Every key is back to its default.";
            };

            copy.Click += (_, _) =>
            {
                note.Text = KeyConflicts.CopyToClipboard();
            };

            dialog.Controls.Add(list);
            dialog.Controls.Add(note);
            dialog.Controls.Add(reassign);
            dialog.Controls.Add(auto);
            dialog.Controls.Add(reset);
            dialog.Controls.Add(copy);
            dialog.Controls.Add(close);
            dialog.AcceptButton = close;

            Refresh();

            if (owner is null)
            {
                dialog.ShowDialog();
            }
            else
            {
                dialog.ShowDialog(owner);
            }
        }
        catch
        {
            // A key map window is never worth taking Navisworks down for.
        }
    }

    /// <summary>
    /// Asks the user to press the key they want. Returns Keys.None if they cancel.
    ///
    /// Reads the keypress rather than offering a drop-down of key names, because a person
    /// knows which key they want by pressing it, not by finding "OemOpenBrackets" in a list.
    /// </summary>
    private static Keys PromptForKey(System.Windows.Forms.Control owner, string actionName)
    {
        var chosen = Keys.None;

        using var prompt = new Form
        {
            Text = "Press a key",
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedToolWindow,
            MinimizeBox = false,
            MaximizeBox = false,
            ClientSize = new Size(360, 110),
            KeyPreview = true,
        };

        var message = new Label
        {
            Text = "Press the key for:  " + actionName
                   + Environment.NewLine + Environment.NewLine
                   + "Escape cancels.",
            Location = new Point(16, 16),
            Size = new Size(330, 70),
        };

        prompt.Controls.Add(message);

        prompt.KeyDown += (_, e) =>
        {
            // Escape cancels rather than binding, because Escape is how you stop first
            // person and binding it here would take away the way out.
            if (e.KeyCode == Keys.Escape)
            {
                prompt.Close();
                return;
            }

            if (e.KeyCode is Keys.ShiftKey or Keys.ControlKey or Keys.Menu)
            {
                return;
            }

            chosen = e.KeyCode;
            prompt.Close();
        };

        prompt.ShowDialog(owner);
        return chosen;
    }

    /// <summary>Rebuilds everything derived from the key map after a rebinding.</summary>
    internal void ApplyKeyBindings()
    {
        try
        {
            inputBlocker.Reconfigure(KeyBindings.BoundMovementKeys(), KeyBindings.BoundCommandKeys());
            latchedKeys.Clear();
            movementKeysLatched.Clear();
        }
        catch
        {
            // A failed reconfigure leaves the previous map in force, which still works.
        }
    }

    private void CopySectionDiagnostics()
    {
        // Both reports in one place: the button is the only diagnostics affordance, and a
        // key conflict is exactly the sort of thing someone reaches for it to explain.
        // The pane's own measurements go in too. "The settings are swallowed with gaps of
        // grey background" took several rounds to explain because nothing reported what size
        // anything actually was - a host that silently declines to resize its child looks
        // exactly like a layout bug in the child.
        // The pick path goes in too. Which node in the tree a click should land on differs
        // per exporter, and "our tool selects a hundred pipes where Navisworks selects one"
        // is unanswerable without seeing the actual hierarchy of the actual model - a
        // description of what the tree probably looks like is what caused that bug.
        var report = sectionController.DumpDiagnostics()
                   + Environment.NewLine
                   + DescribeLayout()
                   + Environment.NewLine
                   + Environment.NewLine
                   + ModelActions.DescribePickPath()
                   + Environment.NewLine
                   + ViewDirection.Describe()
                   + Environment.NewLine
                   + TypingGuard.Describe()
                   + Environment.NewLine
                   + Environment.NewLine
                   + KeyConflicts.Build();
        try
        {
            Clipboard.SetText(report);
            SetStatus("Section diagnostics copied to clipboard.");
        }
        catch (Exception ex)
        {
            SetStatus("Could not copy diagnostics: " + ex.Message);
        }
    }

    /// <summary>
    /// True for commands that must not run while the mouse belongs to Navisworks.
    ///
    /// These three act on the crosshair, and while the mouse is free there is no crosshair:
    /// the user is choosing things by clicking, and an action that silently redirects to
    /// the centre of the view fights whatever they just picked. The visibility commands are
    /// deliberately NOT in this list - H, I and U act on the selection, which is exactly
    /// what clicking builds.
    /// </summary>
    private bool SkipWhileMouseFree(Keys key)
    {
        return mouseFree && key is Keys.LButton or Keys.RButton or Keys.R or Keys.Tab;
    }

    /// <summary>True if any key that means "I am driving" is currently down.</summary>
    private bool AnyMovementKeyHeld()
    {
        foreach (var key in MovementKeys)
        {
            if (Held(key))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Takes the mouse back: hide it, clip it, and resume mouse-look.</summary>
    private void CaptureMouse()
    {
        mouseFree = false;
        inputBlocker.MouseCaptureEnabled = true;

        // The cursor has been wherever the user left it. Without this the first frame back
        // would read one enormous delta and spin the camera.
        suppressNextMouseMove = true;
        SetCursorVisible(false);
        ReanchorCursor();

        SectionOverlay.ShowCrosshair = true;
        SectionOverlay.MouseFree = false;
        SectionOverlay.RequestRedraw();

        lastInputSeconds = clock.Elapsed.TotalSeconds;
        SetStatus(CapturingStatus());
    }

    /// <summary>Hands the mouse back to Navisworks without leaving first person.</summary>
    private void FreeMouse()
    {
        mouseFree = true;
        inputBlocker.MouseCaptureEnabled = false;

        // Drop every key the hook thinks is held and everything queued but not yet run.
        // Two reasons. A key whose key-up went missing during the handover would otherwise
        // read as held forever and re-capture the mouse the instant it was released, which
        // looks like the plugin refusing to let go. And a command queued a moment before
        // the handover would fire against a crosshair that is no longer on screen.
        inputBlocker.FlushInput();
        latchedKeys.Clear();

        System.Windows.Forms.Cursor.Clip = Rectangle.Empty;
        SetCursorVisible(true);
        EndInteractiveIfHeld();

        // No crosshair while the mouse is free: the crosshair promises that keys act on the
        // centre of the view, and here they act on what the user clicked instead.
        SectionOverlay.ShowCrosshair = false;
        SectionOverlay.MouseFree = true;
        SectionOverlay.RequestRedraw();

        SetStatus("Mouse free - click and Ctrl+click as usual.  W A S D to walk again.");
    }

    /// <summary>
    /// Reconciles the real cursor with the state the plugin wants, once per frame.
    ///
    /// The cursor was appearing and disappearing unpredictably because three different
    /// places changed it - Start, Stop, and the free-mouse handover - and any path that
    /// missed one left the counter unbalanced. Cursor.Show and Cursor.Hide are COUNTED by
    /// Windows: two Hides need two Shows, and there is no way to query the count. So
    /// nothing calls them directly any more. One rule, evaluated every tick: the cursor is
    /// hidden exactly while capture is running and the mouse has not been handed back.
    /// </summary>
    private void ApplyCursorState()
    {
        SetCursorVisible(!(mouseLookEnabled && !mouseFree));
    }

    /// <summary>
    /// Balanced cursor visibility. Cursor.Show and Cursor.Hide keep an internal counter, so
    /// calling Hide twice needs two Shows - miss one and the user is left with no pointer
    /// anywhere in Windows until they restart Navisworks.
    /// </summary>
    private void SetCursorVisible(bool visible)
    {
        if (visible && cursorHidden)
        {
            System.Windows.Forms.Cursor.Show();
            cursorHidden = false;
        }
        else if (!visible && !cursorHidden)
        {
            System.Windows.Forms.Cursor.Hide();
            cursorHidden = true;
        }
    }

    /// <summary>The capturing line, so the suite can check it fits the pane. Tests.</summary>
    internal string CapturingStatusText => CapturingStatus();

    private string CapturingStatus()
    {
        // The stamp goes here as well as in the ready line, because the screenshots that
        // arrive when something is wrong are taken WHILE it is wrong - that is, while
        // capturing. Without it, "is this even the build with the fix in it?" costs a round
        // trip every time, and it has.
        return "Capturing. Esc stops. Right click deselects.\r\n"
             + BuildInfo.Stamp;
    }

    /// <summary>
    /// True when the user has made first person the default navigation mode.
    ///
    /// Read from the stored setting rather than from the checkbox on purpose. A control
    /// that fails to lay out - and in a dock pane the user can resize to anything, that
    /// happens - would otherwise silently pin this to false and there would be no way to
    /// turn the mode on at all. The setting is the single source of truth; the checkbox and
    /// the settings dialog are two views onto it, and the file is a third.
    /// </summary>
    internal bool IsDefaultNavigation => DefaultNavigationEnabled;

    /// <summary>
    /// Whether W A S D starts first person on its own, rather than only after Start.
    /// The same answer as <see cref="IsDefaultNavigation"/> without needing a panel
    /// instance, so it is testable.
    ///
    /// ON BY DEFAULT, and the default is the whole feature. This was asked for as "make this
    /// plugin the default navigation", the README has described it as on by default since it
    /// was written, and the panel's own help text says W A S D starts the mode - while the
    /// code defaulted it to OFF. So a fresh install did nothing when somebody pressed W, the
    /// documentation said it should, and there was no error to look at. Nobody reads a
    /// settings checkbox to find out why the thing they were told would happen did not.
    /// </summary>
    internal static bool DefaultNavigationEnabled =>
        PluginSettings.GetBool(PluginSettings.DefaultNavigationKey, true);

    /// <summary>Whether standing still hands the mouse back. Off by default.</summary>
    internal static bool FreeMouseWhenIdle =>
        PluginSettings.GetBool(PluginSettings.FreeMouseWhenIdleKey, false);

    /// <summary>
    /// What plain Escape does in default-navigation mode: drop the selection and leave
    /// Navisworks on the plain Select tool, so a left click picks rather than doing
    /// whatever the last-used tool did.
    /// </summary>
    /// <summary>Drops the selection and leaves Navisworks on the plain Select tool.</summary>
    private void ClearSelectionAndSelectTool()
    {
        try
        {
            var document = Autodesk.Navisworks.Api.Application.ActiveDocument;
            if (document is null)
            {
                return;
            }

            document.CurrentSelection.Clear();

            // Setting Value to CustomToolPlugin throws by design; Select never does.
            document.Tool.Value = Tool.Select;

            Report("Selection cleared.");
        }
        catch (Exception ex)
        {
            SetStatus("Could not clear the selection: " + ex.Message);
        }
    }

    /// <summary>
    /// Puts capture back on after something outside the user's control took it away -
    /// almost always an Alt+Tab away and back.
    ///
    /// Only ever runs in default-navigation mode, never after a Shift+Esc, and never while
    /// Navisworks is in the background. Polled at 4Hz rather than per frame: it is a
    /// recovery path, and a foreground check sixty times a second for a state that changes
    /// once a minute is waste.
    /// </summary>
    /// <summary>
    /// Starts first person when the user presses a movement key while it is off.
    ///
    /// This is what "use as default navigation" now means, and it is a much better meaning
    /// than the one it had: pressing W is how you say "I want to walk", so nothing else
    /// should be required. Escape stops, W starts, and there is no mode to remember.
    ///
    /// Edge-triggered on purpose. Level-triggered, an Escape pressed while W was still held
    /// would be undone on the very next frame and the plugin would look like it was
    /// refusing to stop.
    /// </summary>
    private void TryStartFromMovementKey(double nowSeconds)
    {
        // Any modifier means the keystroke belongs to something else - Ctrl+S is a save,
        // not a walk backwards.
        var modified = IsPhysicallyDown(Keys.ControlKey) || IsPhysicallyDown(Keys.Menu);

        // Tracked per key rather than "is any of them down", so the transition that starts
        // capture is attributable to a specific key. That attribution is what makes it safe
        // to seed: a key seen going up-to-down here is genuinely held, whatever the
        // asynchronous table says about the others.
        var edge = false;
        observedKeyDowns.Clear();

        foreach (var key in MovementKeys)
        {
            var down = !modified && IsPhysicallyDown(key);

            if (down && movementKeysLatched.Add(key))
            {
                edge = true;
                observedKeyDowns.Add(key);
            }
            else if (!down)
            {
                movementKeysLatched.Remove(key);
            }
        }

        if (!edge || hardExitThisSession || !IsDefaultNavigation || helpOpen)
        {
            observedKeyDowns.Clear();
            return;
        }

        if (!IsHostForeground() || IsDisposed || !IsHandleCreated)
        {
            return;
        }

        // THE ONE THAT WAS MISSING. W A S D Q E are letters before they are directions, and
        // a review comment is full of them. Starting first person because somebody typed
        // "was damaged" swallows the sentence and walks the camera off - and the harder they
        // retype it, the further it goes.
        if (TypingGuard.IsTextEntryFocused())
        {
            SetStatus("Typing - W A S D will not start first person. Press Start if you meant to walk.");
            return;
        }

        var document = Autodesk.Navisworks.Api.Application.ActiveDocument;
        if (document is null || document.IsClear || document.Models.Count == 0)
        {
            return;
        }

        startedByMovementKey = true;
        Start();
        startedByMovementKey = false;
    }

    private void TryRearm(double nowSeconds)
    {
        if (nowSeconds < nextRearmCheckSeconds)
        {
            return;
        }

        nextRearmCheckSeconds = nowSeconds + 0.25;

        if (IsDisposed || !IsHandleCreated || helpOpen)
        {
            return;
        }

        var document = Autodesk.Navisworks.Api.Application.ActiveDocument;
        var hasModel = document is not null && !document.IsClear && document.Models.Count > 0;

        if (ShouldRearm(rearmAfterFocusLoss, IsDefaultNavigation, hardExitThisSession,
                        IsHostForeground(), hasModel, TypingGuard.IsTextEntryFocused()))
        {
            Start();
        }
    }

    /// <summary>
    /// Whether capture may be taken back automatically. Pure, so every combination can be
    /// enumerated in the test suite rather than argued about.
    /// </summary>
    /// <param name="afterFocusLoss">
    /// The decisive one, and its absence was a real bug. Re-arming may ONLY restore capture
    /// that something outside the user's control took away. Without it, and with default
    /// navigation on by default, the plugin grabbed the mouse and keyboard a quarter of a
    /// second after the panel first appeared - no Start pressed, nothing asking for it -
    /// and everything looked normal until the first click went somewhere unexpected.
    /// Auto-start at launch is a separate feature with its own visible setting.
    /// </param>
    /// <param name="hardExit">Shift+Esc. Means "out", and must not be undone.</param>
    /// <param name="foreground">
    /// A low-level hook swallows input for the whole desktop, so capture must never be
    /// taken while another application is in front.
    /// </param>
    /// <param name="hasModel">
    /// Grabbing the mouse over an empty scene would leave the user unable to click
    /// File > Open.
    /// </param>
    internal static bool ShouldRearm(
        bool afterFocusLoss, bool defaultNavigation, bool hardExit, bool foreground, bool hasModel,
        bool typing = false)
    {
        // TYPING IS THE ONE THAT ALMOST GOT AWAY. Releasing capture so somebody can write a
        // comment sets afterFocusLoss, and Navisworks is still the foreground window while
        // they type - so without this the re-arm fired a quarter of a second later and took
        // the keyboard straight back, mid-word. The fix for the report would have contained
        // the report.
        return afterFocusLoss && defaultNavigation && !hardExit && foreground && hasModel && !typing;
    }

    /// <summary>
    /// What an Escape press means this frame. Pure for the same reason as ShouldRearm.
    /// </summary>
    /// <param name="hookRequest">What the keyboard hook recorded, if anything.</param>
    /// <param name="escapeDown">Raw key state, the fallback for when the hook is gone.</param>
    /// <param name="escapeLatched">
    /// True if Escape was already down last frame. The fallback has to be edge-triggered:
    /// polled level-triggered, holding Escape fired sixty deselects a second.
    /// </param>
    internal static InputBlocker.ReleaseRequest ClassifyEscape(
        InputBlocker.ReleaseRequest hookRequest, bool escapeDown, bool escapeLatched, bool shiftDown)
    {
        if (hookRequest != InputBlocker.ReleaseRequest.None)
        {
            return hookRequest;
        }

        if (!escapeDown || escapeLatched)
        {
            return InputBlocker.ReleaseRequest.None;
        }

        return shiftDown ? InputBlocker.ReleaseRequest.Hard : InputBlocker.ReleaseRequest.Soft;
    }

    /// <summary>Pushes the current mode into the overlay so the badge matches reality.</summary>
    private void ApplyModeSettings()
    {
        SectionOverlay.DefaultNavigationMode = IsDefaultNavigation;
        SectionOverlay.ShowModeBadge = mouseLookEnabled;
        SectionOverlay.RequestRedraw();
    }

    /// <summary>
    /// What the Stop button does: stop, and stay stopped.
    ///
    /// A CLICK ON A BUTTON LABELLED STOP MEANS STOP. This used to be a bare call to Stop(),
    /// so with W A S D starting first person - now the default - the very next keystroke
    /// brought it back. From the user's side the button did nothing at all, which is exactly
    /// how it was reported.
    ///
    /// Deliberate and explicit, so it is at least as strong as Shift+Esc: it stays stopped
    /// until Start is pressed again.
    /// </summary>
    internal void StopFromButton()
    {
        hardExitThisSession = true;
        Stop();
        SetStatus("Stopped. W A S D will not restart it - press Start when you want it back.");
    }

    /// <summary>Whether something has said "stay stopped". Tests.</summary>
    internal bool StaysStopped => hardExitThisSession;

    private bool IsHostForeground()
    {
        var foreground = GetForegroundWindow();
        if (foreground == IntPtr.Zero)
        {
            return false;
        }

        var mainWindow = Autodesk.Navisworks.Api.Application.Gui?.MainWindow?.Handle ?? IntPtr.Zero;
        if (mainWindow != IntPtr.Zero && foreground == mainWindow)
        {
            return true;
        }

        // Docked in Navisworks the pane is not a top level window, so also accept the
        // top level window this control belongs to.
        var owner = TopLevelControl;
        return owner is not null && foreground == owner.Handle;
    }

    private Vector3D ForwardFromAngles()
    {
        var yawRadians = DegreesToRadians(yaw);
        var pitchRadians = DegreesToRadians(pitch);
        var horizontal = Math.Cos(pitchRadians);
        return Normalize(new Vector3D(
            horizontal * Math.Cos(yawRadians),
            horizontal * Math.Sin(yawRadians),
            Math.Sin(pitchRadians)));
    }

    private void CenterCursor()
    {
        var bounds = NavigationBoundsScreenRectangle();
        if (!bounds.IsEmpty)
        {
            System.Windows.Forms.Cursor.Clip = bounds;
        }

        CenterCursor(NavigationCenterScreenPoint());
    }

    private static void CenterCursor(Point center)
    {
        System.Windows.Forms.Cursor.Position = center;
    }

    /// <summary>
    /// Warps the cursor to the centre and records where it truly landed, so the next
    /// frame's delta is measured from reality.
    /// </summary>
    private void ReanchorCursor()
    {
        var center = NavigationCenterScreenPoint();
        CenterCursor(center);
        cursorAnchor = System.Windows.Forms.Cursor.Position;
    }

    private Point NavigationCenterScreenPoint()
    {
        var bounds = NavigationBoundsScreenRectangle();
        if (!bounds.IsEmpty)
        {
            return new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
        }

        return PointToScreen(new Point(ClientSize.Width / 2, ClientSize.Height / 2));
    }

    private Rectangle NavigationBoundsScreenRectangle()
    {
        var handle = Autodesk.Navisworks.Api.Application.Gui?.MainWindow?.Handle ?? IntPtr.Zero;
        if (handle == IntPtr.Zero || !GetClientRect(handle, out var clientRect))
        {
            return Rectangle.Empty;
        }

        var topLeft = new NativePoint { X = clientRect.Left, Y = clientRect.Top };
        var bottomRight = new NativePoint { X = clientRect.Right, Y = clientRect.Bottom };
        if (!ClientToScreen(handle, ref topLeft) || !ClientToScreen(handle, ref bottomRight))
        {
            return Rectangle.Empty;
        }

        return Rectangle.FromLTRB(topLeft.X, topLeft.Y, bottomRight.X, bottomRight.Y);
    }

    private static double DegreesToRadians(double degrees) => degrees * Math.PI / 180.0;

    private void ConfigureFirstPersonViewpoint(Viewpoint viewpoint)
    {
        viewpoint.ViewerCameraMode = CameraMode.FirstPerson;
        viewpoint.Tool = Tool.None;
        viewpoint.LinearSpeed = (double)walkSpeedBox.Value;
        viewpoint.AngularSpeed = (double)lookSensitivityBox.Value;
    }

    /// <summary>
    /// Remembers the camera state Navisworks was in before capture changed it.
    ///
    /// This exists because leaving it changed is dangerous, not merely untidy. Capture puts
    /// the viewpoint into FirstPerson camera mode with LinearSpeed set to the walk speed,
    /// and writes that every frame. Nothing used to put it back - so after capture ended,
    /// Navisworks was still in a continuous-motion navigation mode, and a single click in
    /// the view would fly the camera away and keep flying. The plugin looked idle while
    /// having left a loaded gun on the table.
    /// </summary>
    /// <summary>Keeps the last two ticks' worth of "which tool was the user on".</summary>
    private void SampleCurrentTool()
    {
        try
        {
            var document = Autodesk.Navisworks.Api.Application.ActiveDocument;
            if (document is null)
            {
                return;
            }

            var now = document.Tool.Value;

            // CustomToolPlugin cannot be assigned back, so it is not a tool this can
            // restore. Treating it as Select is the honest fallback.
            if (now == Tool.CustomToolPlugin)
            {
                now = Tool.Select;
            }

            toolTickBefore = toolLastTick;
            toolLastTick = now;
            toolHistoryKnown = true;
        }
        catch
        {
            // A tool that cannot be read is one that will not be restored. Never fatal.
        }
    }

    /// <summary>
    /// The tool to hand back on the way out: the one from before the trigger keystroke.
    ///
    /// Pure so the reasoning can be tested. <paramref name="atStart"/> is what the document
    /// reported when Start ran, which is already contaminated when a movement key started
    /// us; <paramref name="beforeKeystroke"/> is the sample from a tick earlier.
    /// </summary>
    internal static Tool ToolToRestore(
        Tool atStart, Tool beforeKeystroke, bool historyKnown, bool startedByKey)
    {
        // An explicit Start press changes no tool, so what the document said is right.
        if (!startedByKey || !historyKnown)
        {
            return atStart == Tool.CustomToolPlugin ? Tool.Select : atStart;
        }

        return beforeKeystroke == Tool.CustomToolPlugin ? Tool.Select : beforeKeystroke;
    }

    private void RememberCameraState()
    {
        cameraStateSaved = false;

        try
        {
            var viewpoint = Autodesk.Navisworks.Api.Application.ActiveDocument?.CurrentViewpoint.Value;
            if (viewpoint is null)
            {
                return;
            }

            savedCameraMode = viewpoint.ViewerCameraMode;
            savedTool = ToolToRestore(
                viewpoint.Tool, toolTickBefore, toolHistoryKnown, startedByMovementKey);
            savedLinearSpeed = viewpoint.LinearSpeed;
            savedAngularSpeed = viewpoint.AngularSpeed;
            cameraStateSaved = true;
        }
        catch
        {
            // Without a saved state, Restore falls back to plain Select, which is safe.
        }
    }

    /// <summary>Puts the camera back the way it was, and Navisworks back on Select.</summary>
    private void RestoreCameraState()
    {
        try
        {
            var document = Autodesk.Navisworks.Api.Application.ActiveDocument;
            if (document is null)
            {
                return;
            }

            if (cameraStateSaved)
            {
                var viewpoint = document.CurrentViewpoint.CreateCopy();
                try
                {
                    viewpoint.ViewerCameraMode = savedCameraMode;
                    viewpoint.LinearSpeed = savedLinearSpeed;
                    viewpoint.AngularSpeed = savedAngularSpeed;

                    // THE TOOL COMES BACK, whatever it was. This used to force Select for
                    // every navigation tool, so somebody who was in Walk, pressed Escape,
                    // and expected to be back in Walk found themselves in Select instead -
                    // reported as "escaping the tool always returns him to select mode".
                    //
                    // The old reason was a real one: the key-down that started capture
                    // reached Navisworks, so in Walk it started ITS continuous motion, and
                    // the matching key-up was then swallowed by the hook - a camera driving
                    // itself with no way to be told to stop. That is now handled where it
                    // belongs. Stop calls ReleaseConsumedKeys BEFORE this runs, so every key
                    // Windows still believes is held has already been let go by the time a
                    // navigation tool comes back.
                    viewpoint.Tool = savedTool;

                    document.CurrentViewpoint.CopyFrom(viewpoint);
                }
                finally
                {
                    (viewpoint as IDisposable)?.Dispose();
                }
            }

            // The document tool follows the same rule as the viewpoint's. Forcing Select
            // here was the other half of always landing in Select.
            document.Tool.Value = savedTool == Tool.CustomToolPlugin ? Tool.Select : savedTool;
            cameraStateSaved = false;
        }
        catch
        {
            // Never throw out of Stop: Stop is the escape hatch.
        }
    }

    private void SetSetupControlsEnabled(bool enabled)
    {
        walkSpeedBox.Enabled = enabled;
        sprintMultiplierBox.Enabled = enabled;
        lookSensitivityBox.Enabled = enabled;
        sectionStepBox.Enabled = enabled;
        planeOpacityBox.Enabled = enabled;
        invertLookXBox.Enabled = enabled;
        invertLookYBox.Enabled = enabled;
        showPlaneBox.Enabled = enabled;
        // Deliberately left enabled while capturing: turning default navigation off is a
        // second way out, reachable with the mouse if the keyboard ever misbehaves.
        defaultNavigationBox.Enabled = true;
        startWithNavisworksBox.Enabled = true;
        freeMouseBox.Enabled = true;
        planeColourBox.Enabled = enabled;
        sectionDiagnosticsButton.Enabled = enabled;
        settingsButton.Enabled = true;
        // commandsBox stays readable while capturing.
        startButton.Enabled = enabled;
        stopButton.Enabled = !enabled;
    }

    /// <summary>The panel's own command list. Test seam for the coherence check.</summary>
    internal static Keys[] PanelCommandKeys() => (Keys[])CommandKeys.Clone();

    internal static bool IsCommandKeyForTest(Keys key) => IsCommandKey(key);

    private static bool IsCommandKey(Keys key)
    {
        if (key is Keys.LButton or Keys.RButton)
        {
            return true;
        }

        foreach (var bound in KeyBindings.BoundCommandKeys())
        {
            if (bound == key)
            {
                return true;
            }
        }

        return false;
    }

    private static Keys NormalizeKey(Keys key)
    {
        return key switch
        {
            Keys.LShiftKey or Keys.RShiftKey => Keys.ShiftKey,
            Keys.LControlKey or Keys.RControlKey => Keys.ControlKey,
            _ => key,
        };
    }

    /// <summary>
    /// Hook state is authoritative. Swallowing a key in a WH_KEYBOARD_LL hook stops
    /// Windows updating the asynchronous key state table, so any key the hook blocks is
    /// permanently invisible to GetAsyncKeyState. Polling is therefore only a fallback for
    /// the case where the hook failed to install - in which case nothing is blocked and
    /// polling does work.
    /// </summary>
    private bool Held(Keys key)
    {
        // While the hook is alive it is the ONLY source for a key it swallows, and this is
        // not a preference - it is the difference between working and moving forever.
        //
        // Blocking a key in a WH_KEYBOARD_LL hook stops Windows updating that key's entry
        // in the asynchronous state table. The old code ORed the two sources on the theory
        // that a blocked key always reads UP from GetAsyncKeyState, so the OR could only
        // ever recover a dead hook. That theory holds only if the key was up when the hook
        // installed. It no longer is: W is now what STARTS first person, so the hook always
        // installs while a movement key is physically down, the async bit is already set,
        // and every event that would have cleared it - including the key-up - is swallowed.
        // The bit stays set for the rest of the session, the OR keeps returning true, and
        // the camera moves forever with nothing the user can press to stop it.
        //
        // The fallback still exists, and still recovers a hook Windows tore down silently:
        // it just no longer overrides a working hook that says the key is up.
        return IsHeld(
            inputBlocker.IsRunning,
            InputBlocker.IsConsumedKey(key),
            inputBlocker.IsDown(key),
            IsPhysicallyDown(key));
    }

    /// <summary>
    /// Whether a key counts as held. Pure, so the case that caused runaway movement can be
    /// stated as a test rather than as a comment.
    /// </summary>
    /// <param name="asyncSaysDown">
    /// GetAsyncKeyState. Trustworthy only for keys the hook is not swallowing - for a
    /// blocked key it freezes at whatever it was when blocking began, which is DOWN when
    /// that key is the one that started capture.
    /// </param>
    internal static bool IsHeld(bool hookRunning, bool consumed, bool hookSaysDown, bool asyncSaysDown)
    {
        if (hookRunning && consumed)
        {
            return hookSaysDown;
        }

        return hookSaysDown || asyncSaysDown;
    }

    // A stuck-key watchdog used to live here, timing out any key that had not reported an
    // auto-repeat for 1.5 s. It had to go: Windows auto-repeats only the MOST RECENTLY
    // pressed key, so holding W and then pressing Shift stops W repeating entirely. The
    // watchdog read that silence as a lost key-up and force-released W mid-stride, which
    // is why sprinting while walking sometimes killed the walk. Any timeout on repeat
    // silence has the same flaw, including a global one, because modifier keys never
    // repeat at all.
    //
    // What covers the original risk instead: Held() ORs hook state with the polled state,
    // which fully handles a hook that Windows tore down; Escape, losing focus, and Stop
    // all clear every key; and the hook now runs on its own thread, which is what was
    // actually dropping key-ups in the first place.

    private static bool IsPhysicallyDown(Keys key)
    {
        return (GetAsyncKeyState((int)key) & 0x8000) != 0;
    }

    private void InitializeAnglesFromCurrentView()
    {
        var document = Autodesk.Navisworks.Api.Application.ActiveDocument;
        if (document is null)
        {
            return;
        }

        // Read from the camera's own rotation, not from the pivot point.
        //
        // PivotPoint is the point the orbit tools turn around. It was the wrong thing to
        // ask twice over: a viewpoint often has none, in which case this used to give up
        // and leave the angles wherever they were - so starting first person swung the
        // model - and Navisworks 2026 removed the property from Viewpoint altogether, so
        // the plugin no longer compiled for it at all.
        //
        // ViewDirection works from Viewpoint.Rotation, which every release has and which
        // is always set. See that file for why the matrix convention is measured rather
        // than assumed.
        var forward = ViewDirection.Current();
        if (forward is null || !ViewDirection.TryAngles(forward, out var readYaw, out var readPitch))
        {
            // NOT reading the direction is a reason to refuse, never a reason to carry on
            // with whatever yaw and pitch happen to be left over. Carrying on is what threw
            // the camera east on a fresh session and read as "an arbitrary view, as if
            // rotated 180". A refusal costs one keystroke and explains itself; a swing
            // costs the view the user had lined up.
            anglesKnown = false;
            return;
        }

        yaw = readYaw;
        pitch = readPitch;
        anglesKnown = true;
    }

    /// <summary>Whether the starting angles were actually read from the camera.</summary>
    private bool anglesKnown;

    private static double Clamp(double value, double min, double max)
    {
        return Math.Min(max, Math.Max(min, value));
    }

    private static Vector3D Normalize(Vector3D vector)
    {
        return vector.IsZero ? Vector3D.Zero : vector.Normalize();
    }

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr hWnd, out NativeRect lpRect);

    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(IntPtr hWnd, ref NativePoint lpPoint);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }
}
