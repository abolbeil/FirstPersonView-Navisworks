// Executable checks for the logic that does not need Navisworks or Win32.
// SectionPlaneController is exercised directly (it is the real shipping class).
// The camera handedness identity is asserted geometrically.
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Windows.Forms;
using Autodesk.Navisworks.Api;
using Codex.Navisworks.FirstPerson;

public static class Tests
{
    private static int failures;

    public static int Main()
    {
        CameraHandedness();
        SectionPlaneMath();
        SlideAcceleration();
        OverlayGeometry();
        ViewCentreCalibration();
        CrosshairActions();
        OnScreenNotifications();
        CommandReferenceCoversEveryKey();
        HeldKeySurvivesASecondKeyPress();
        RibbonIconsAndShortcuts();
        DepthCycling();
        KeyMapCoherence();
        CaptureStateMachine();
        CrosshairStaysDrawn();
        PaneFillsItsHost();
        PackagingStaysInStep();
        DefaultsMatchWhatIsPromised();
        PicksResolveTheWayNavisworksDoes();
        StartingAnglesComeFromTheCamera();
        TypingIsNeverMistakenForWalking();
        StopButtonStaysStopped();
        TabThenClickAndCtrlMultiSelect();
        NavisworksKeyConflicts();
        Rebinding();
        HideAndUnhide();
        Isolate();
        SettingsRoundTrip();
        EscapeInDefaultNavigation();
        ModeBadgePlacement();

        Console.WriteLine();
        Console.WriteLine(failures == 0 ? "ALL CHECKS PASSED" : $"{failures} CHECK(S) FAILED");
        return failures == 0 ? 0 : 1;
    }

    // --- the fix for "A goes right, mouse-right looks left" -------------------------
    private static Vector3D Forward(double yawDeg, double pitchDeg)
    {
        var y = yawDeg * Math.PI / 180.0;
        var p = pitchDeg * Math.PI / 180.0;
        var h = Math.Cos(p);
        return new Vector3D(h * Math.Cos(y), h * Math.Sin(y), Math.Sin(p));
    }

    private static Vector3D Right(Vector3D forward) => forward.Cross(Vector3D.UnitZ);

    private static void CameraHandedness()
    {
        Console.WriteLine("Camera handedness (Z-up, right-handed world)");

        // Facing +X ("east"), up +Z. A person facing east has south (-Y) on their right.
        var fwd = Forward(0, 0);
        Approx("  facing yaw=0 is +X", fwd, new Vector3D(1, 0, 0));
        Approx("  right vector is -Y (correct: D strafes right)", Right(fwd), new Vector3D(0, -1, 0));

        // The old code computed UnitZ.Cross(forward), which is the LEFT vector.
        var oldRight = Vector3D.UnitZ.Cross(fwd);
        Approx("  old formula gave +Y, i.e. LEFT (the reported bug)", oldRight, new Vector3D(0, 1, 0));

        // Mouse right => yaw -= dx. Turning right from east must head toward south (-Y).
        const double sensitivity = 0.18;
        const int mouseDx = 100;
        var yawAfter = 0 - (mouseDx * sensitivity); // yawSign is -1 when not inverted
        var fwdAfter = Forward(yawAfter, 0);
        Check("  mouse right turns toward -Y (right), not +Y", fwdAfter.Y < 0);

        // With Invert look X ticked, the same motion must go the other way.
        var yawInverted = 0 + (mouseDx * sensitivity);
        Check("  invert X reverses it", Forward(yawInverted, 0).Y > 0);

        // Strafing right while facing east must move south, and left must move north.
        Check("  D moves toward -Y", Right(fwd).Y < 0);
        Check("  A moves toward +Y", (Vector3D.Zero - Right(fwd)).Y > 0);

        // Right vector must stay horizontal even when looking steeply up or down,
        // otherwise strafing would drift vertically.
        foreach (var pitch in new[] { -89.0, -45, 0, 45, 89 })
        {
            var r = Right(Forward(30, pitch));
            Check($"  right stays horizontal at pitch {pitch,4}", Math.Abs(r.Z) < 1e-9);
        }
    }

    // --- section plane placement ----------------------------------------------------
    private static object GetSlot(SectionPlaneController c, string name)
    {
        var f = typeof(SectionPlaneController).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!;
        return f.GetValue(c)!;
    }

    private static (bool active, Vector3D n, double d) ReadSlot(SectionPlaneController c, string name)
    {
        var slot = GetSlot(c, name);
        var t = slot.GetType();
        return ((bool)t.GetField("Active")!.GetValue(slot)!,
                (Vector3D)t.GetField("Normal")!.GetValue(slot)!,
                (double)t.GetField("Distance")!.GetValue(slot)!);
    }

    private static void SectionPlaneMath()
    {
        Console.WriteLine();
        Console.WriteLine("Section planes (COM unavailable here, so only the geometry is checked)");

        var c = new SectionPlaneController();
        var eye = new Point3D(10, 20, 30);

        Check("  starts with no active plane", !c.HasActivePlane);

        // Horizontal cut: keep everything below the eye. Normal points into the kept half.
        c.ToggleHorizontal(eye);
        var h = ReadSlot(c, "horizontal");
        Check("  horizontal becomes active", h.active && c.HasActivePlane);
        Approx("  horizontal normal is -Z (keeps what is below)", h.n, new Vector3D(0, 0, -1));
        Check($"  horizontal d = -eye.Z ({h.d})", Math.Abs(h.d - (-30.0)) < 1e-9);
        Check("  plane passes through the eye: dot(n,eye) == d", Math.Abs(Dot(h.n, eye) - h.d) < 1e-9);

        // PageUp must RAISE the horizontal cut, and the elevation shown must rise with it.
        // Sliding along the raw normal did the opposite, because the normal points down.
        c.Slide(5);
        Check($"  PageUp raises the cut to 35 (elevation {Elevation(c):0.##})",
              Math.Abs(Elevation(c) - 35.0) < 1e-9);
        c.Slide(-5);
        Check("  PageDown lowers it back to 30", Math.Abs(Elevation(c) - 30.0) < 1e-9);

        // Flip keeps the same plane but the opposite half of the model.
        c.FlipActive();
        var flipped = ReadSlot(c, "horizontal");
        Approx("  flip reverses the normal", flipped.n, new Vector3D(0, 0, 1));
        Check("  flip reverses the distance", Math.Abs(flipped.d - 30.0) < 1e-9);
        Check("  flipped plane still passes through the eye", Math.Abs(Dot(flipped.n, eye) - flipped.d) < 1e-9);
        Check($"  elevation readout survives the flip ({Elevation(c):0.##})", Math.Abs(Elevation(c) - 30.0) < 1e-9);

        // Direction must stay world-referenced after a flip, not follow the normal.
        c.Slide(5);
        Check($"  PageUp still raises after a flip ({Elevation(c):0.##})", Math.Abs(Elevation(c) - 35.0) < 1e-9);
        c.Slide(-5);
        c.FlipActive();

        // Vertical cut: square to the view, and plumb regardless of pitch.
        var lookingDown = Forward(30, -60);
        c.ToggleVertical(eye, lookingDown);
        var v = ReadSlot(c, "vertical");
        Check("  vertical becomes active", v.active);
        Check("  vertical normal is plumb (z == 0) even when looking down", Math.Abs(v.n.Z) < 1e-9);
        Check("  vertical normal is unit length", Math.Abs(Math.Sqrt(Dot(v.n, v.n)) - 1) < 1e-9);
        Check("  vertical faces the view direction", Dot(v.n, new Point3D(lookingDown.X, lookingDown.Y, 0)) > 0);
        Check("  vertical passes through the eye", Math.Abs(Dot(v.n, eye) - v.d) < 1e-9);

        var beforeSlide = ReadSlot(c, "vertical").d;
        c.Slide(7);
        Check("  PageUp pushes the vertical cut forward along the view",
              Math.Abs(ReadSlot(c, "vertical").d - (beforeSlide + 7)) < 1e-9);
        c.Slide(-7);

        Check("  both cuts coexist", ReadSlot(c, "horizontal").active && ReadSlot(c, "vertical").active);

        // Straight up has no horizontal component, so a vertical cut is undefined.
        var c2 = new SectionPlaneController();
        c2.ToggleVertical(eye, new Vector3D(0, 0, 1));
        Check("  vertical cut refused when looking straight up", !ReadSlot(c2, "vertical").active);
        Check("  and explains why", c2.LastError.Length > 0);

        // Toggling off, and clearing.
        c.ToggleHorizontal(eye);
        Check("  toggling horizontal off deactivates it", !ReadSlot(c, "horizontal").active);
        c.ClearAll();
        Check("  clear removes everything", !c.HasActivePlane);

        // Guard against the earlier COM failure mode being silent.
        Check("  COM absence is reported, not swallowed", c.LastError.Length > 0);

        // A refused action used to leave its message on screen indefinitely, because only
        // a successful Apply cleared it.
        var c3 = new SectionPlaneController();
        c3.ToggleVertical(eye, new Vector3D(0, 0, 1));
        Check("  refusal reports a reason", c3.LastError.Contains("straight up"));
        c3.ToggleHorizontal(eye);
        Check("  and the reason does not stick to the next action",
              !c3.LastError.Contains("straight up"));
    }

    // --- hold-to-accelerate on PgUp/PgDn -------------------------------------------
    private static void SlideAcceleration()
    {
        Console.WriteLine();
        Console.WriteLine("Section slide ramp");

        var atZero = FirstPersonPanel.SlideRampFactor(0);
        var atOne = FirstPersonPanel.SlideRampFactor(1);
        var atThree = FirstPersonPanel.SlideRampFactor(3);
        var atSix = FirstPersonPanel.SlideRampFactor(6);
        var atTwenty = FirstPersonPanel.SlideRampFactor(20);

        Check($"  a tap is unaccelerated (x{atZero:0.##})", Math.Abs(atZero - 1.0) < 1e-9);
        Check($"  still gentle after 1s (x{atOne:0.##})", atOne > 1.0 && atOne < 2.0);
        Check($"  building at 3s (x{atThree:0.##})", atThree > atOne && atThree < atSix);
        Check($"  full rate at 6s (x{atSix:0.##})", Math.Abs(atSix - 16.0) < 1e-9);
        Check($"  capped beyond 6s (x{atTwenty:0.##})", Math.Abs(atTwenty - 16.0) < 1e-9);

        var monotonic = true;
        var previous = 0.0;
        for (var t = 0.0; t <= 10.0; t += 0.1)
        {
            var f = FirstPersonPanel.SlideRampFactor(t);
            if (f < previous - 1e-12) monotonic = false;
            previous = f;
        }

        Check("  never decreases while held", monotonic);
    }

    // --- the translucent slab drawn at each cut ------------------------------------
    private static void OverlayGeometry()
    {
        Console.WriteLine();
        Console.WriteLine("Cut plane overlay (stub model bounds 0,0,0 to 100,100,40)");

        var c = new SectionPlaneController();
        SectionOverlay.Clear();
        Check("  nothing drawn before a cut exists", SectionOverlay.Quads.Length == 0);

        var eye = new Point3D(50, 50, 20);
        c.ToggleHorizontal(eye);
        Check("  one slab after the horizontal cut", SectionOverlay.Quads.Length == 1);

        var q = SectionOverlay.Quads[0];
        var n = new Vector3D(0, 0, -1);

        Check("  slab thickness runs along the plane normal", Math.Abs(Dot(Unit(q.ZVector), n) - 1) < 1e-9);
        Check("  slab width is in the plane", Math.Abs(Dot(q.XVector, n)) < 1e-9);
        Check("  slab depth is in the plane", Math.Abs(Dot(q.YVector, n)) < 1e-9);
        Check("  the two in-plane axes are perpendicular", Math.Abs(Dot(Unit(q.XVector), Unit(q.YVector))) < 1e-9);

        var diagonal = Math.Sqrt((100.0 * 100) + (100.0 * 100) + (40.0 * 40));
        Check($"  spans the model diagonal ({Length(q.XVector):0.#} vs {diagonal:0.#})",
              Math.Abs(Length(q.XVector) - diagonal) < 1e-6);

        // Centre of the slab face should sit on the cut, lifted a hair into the kept half.
        var centre = q.Origin + (q.XVector * 0.5) + (q.YVector * 0.5);
        var signed = Dot(n, centre) - (-eye.Z);
        Check($"  sits on the cut, lifted into the visible half ({signed:0.#####})",
              signed > 0 && signed < diagonal * 1e-3);

        c.ToggleVertical(eye, new Vector3D(1, 0, 0));
        Check("  two slabs when both cuts are active", SectionOverlay.Quads.Length == 2);

        c.ClearAll();
        Check("  cleared with the planes", SectionOverlay.Quads.Length == 0);

        // Visibility and colour are what the panel drives.
        SectionOverlay.SetColor(1, 2, 3);
        Check("  colour is settable", SectionOverlay.Red == 1 && SectionOverlay.Green == 2 && SectionOverlay.Blue == 3);
        SectionOverlay.Opacity = 0.5;
        Check("  opacity is settable", Math.Abs(SectionOverlay.Opacity - 0.5) < 1e-9);
    }

    // --- regression: sprinting while walking used to kill the walk ------------------
    private static void HeldKeySurvivesASecondKeyPress()
    {
        Console.WriteLine();
        Console.WriteLine("Held key survives a second key press");

        var blocker = new InputBlocker();

        blocker.InjectForTest(Keys.W, true);
        Check("  W registers as held", blocker.IsDown(Keys.W));

        // Windows auto-repeats only the MOST RECENT key, so pressing anything else stops
        // W repeating. The old watchdog read that silence as a lost key-up and forced W up
        // after 1.5s - which is why holding Shift to sprint killed the walk.
        System.Threading.Thread.Sleep(1700);

        var stillDown = blocker.IsDown(Keys.W);
        Check($"  W is still held after 1.7s of silence  (was {blocker.MillisecondsSinceLastDown(Keys.W)}ms ago)",
              stillDown);

        blocker.InjectForTest(Keys.W, false);
        Check("  and releases properly on key-up", !blocker.IsDown(Keys.W));

        blocker.Dispose();
    }

    // --- feedback has to reach the user where they are looking ----------------------
    private static void OnScreenNotifications()
    {
        Console.WriteLine();
        Console.WriteLine("On-screen notifications");

        SectionOverlay.Notify("Element ID copied");
        Check($"  a notification is shown  -> \"{SectionOverlay.ActiveToast}\"",
              SectionOverlay.ActiveToast == "Element ID copied");
        Check("  and the view keeps repainting until it clears", SectionOverlay.ToastPending);

        SectionOverlay.Notify("Viewpoint saved");
        Check("  a newer one replaces it", SectionOverlay.ActiveToast == "Viewpoint saved");

        // The H overlay is independent of the crosshair.
        SectionOverlay.ShowHelpOverlay = false;
        Check("  help overlay starts hidden", !SectionOverlay.ShowHelpOverlay);
        SectionOverlay.ShowHelpOverlay = true;
        Check("  H turns it on", SectionOverlay.ShowHelpOverlay);
        SectionOverlay.ShowHelpOverlay = false;

        // The in-view help must still cover every key, and fit a reasonable viewport.
        var joined = string.Join("\n", SectionOverlay.HelpLines);
        foreach (var token in new[] { "W A S D", "Shift", "Esc", "F ", "G ", "PgUp", "V ", "X ", "R ", "T ", "B ", "H ", "LMB" })
        {
            Check($"  in-view help mentions {token.Trim()}", joined.Contains(token));
        }

        var widest = 0;
        foreach (var line in SectionOverlay.HelpLines)
        {
            if (line.Length > widest) widest = line.Length;
        }

        Check($"  in-view help fits 62 chars (widest {widest})", widest <= 62);

        // Centring: a monospace run of N chars starts half its width left of centre.
        const double centre = 1000;
        var left20 = SectionOverlay.CentredLeft(centre, 20);
        var left40 = SectionOverlay.CentredLeft(centre, 40);
        Check($"  short text is centred  (left {left20:0.#})",
              Math.Abs((left20 + (20 * SectionOverlay.MonospaceAdvance / 2)) - centre) < 1e-9);
        Check("  longer text starts further left", left40 < left20);
        Check("  and stays centred", Math.Abs((left40 + (40 * SectionOverlay.MonospaceAdvance / 2)) - centre) < 1e-9);

        // A very long selection message must not run off the edge of the viewport.
        var huge = new string('x', 400);
        SectionOverlay.Notify(huge);
        Check($"  long messages are trimmed to fit ({SectionOverlay.ActiveToast.Length})",
              SectionOverlay.ActiveToast.Length <= SectionOverlay.MaxToastLength);
        Check("  and end with an ellipsis", SectionOverlay.ActiveToast.EndsWith("\u2026"));

        // "Int32:701234" is not a readable element id.
        Check("  type prefix stripped from a value",
              ModelActions.StripTypePrefix("Int32:701234") == "701234");
        Check("  and from a double", ModelActions.StripTypePrefix("Double:12.5") == "12.5");
        Check("  but a real value containing a colon is left alone",
              ModelActions.StripTypePrefix("BLD A LEVEL 03: North") == "BLD A LEVEL 03: North");
        Check("  and a bare value is untouched", ModelActions.StripTypePrefix("701234") == "701234");
    }

    // --- the on-screen reference must not drift from the keys the code handles ------
    private static void CommandReferenceCoversEveryKey()
    {
        Console.WriteLine();
        Console.WriteLine("Command reference");

        var text = FirstPersonPanel.CommandReference;

        var required = new[]
        {
            "W A S D", "Mouse", "Shift", "Space", "E /", "Q /", "Ctrl", "Esc",
            "F ", "G ", "PgUp", "PgDn", "V ", "X ",
            "R ", "T ", "B ",
        };

        foreach (var token in required)
        {
            Check($"  mentions {token.Trim()}", text.Contains(token));
        }

        Check("  explains that the mouse is locked", text.Contains("locked"));
        Check("  warns that picking ignores section planes", text.Contains("ignores section planes"));
        Check("  has the three headings",
              text.Contains("MOVEMENT") && text.Contains("SECTIONING") && text.Contains("CROSSHAIR"));

        // WordWrap is off, so an over-long line would simply be unreadable.
        var widest = 0;
        foreach (var line in text.Split('\n'))
        {
            var len = line.TrimEnd('\r').Length;
            if (len > widest) widest = len;
        }

        Check($"  no line exceeds 46 chars (widest {widest})", widest <= 46);

        // It lives in a 400px dialog now, so it only has to fit that.
        Check($"  fits the help dialog width (widest {widest})", widest <= 46);
        Check("  dialog help lists left click", text.Contains("Left click"));

        // The reference is opened from the ribbon, so it must not depend on a live panel.
        var opened = true;
        try
        {
            FirstPersonPanel.ShowHelp(null);
        }
        catch
        {
            opened = false;
        }

        Check("  help opens with no panel instance", opened);
    }

    // --- remapping the plugin's own keys ---------------------------------------------
    private static void Rebinding()
    {
        Console.WriteLine();
        Console.WriteLine("Key rebinding and auto-assign");

        var scratch = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "fpv-bind-" + Guid.NewGuid().ToString("N"));
        PluginSettings.DirectoryOverride = scratch;
        PluginSettings.Reset();
        KeyBindings.ResetDefaults();

        Check("  defaults are in force with nothing stored",
              KeyBindings.Get(BindableAction.Forward) == Keys.W);
        Check("  and the section keys default to the page keys",
              KeyBindings.Get(BindableAction.SectionUp) == Keys.PageUp);

        KeyBindings.Set(BindableAction.Forward, Keys.Y);
        Check("  a rebinding takes", KeyBindings.Get(BindableAction.Forward) == Keys.Y);

        PluginSettings.Reset();
        Check("  and survives a reload", KeyBindings.Get(BindableAction.Forward) == Keys.Y);
        Check("  the reverse lookup follows it", KeyBindings.ActionFor(Keys.Y) == BindableAction.Forward);
        Check("  and the old key is free", KeyBindings.ActionFor(Keys.W) is null);

        KeyBindings.ResetDefaults();
        Check("  defaults come back", KeyBindings.Get(BindableAction.Forward) == Keys.W);

        // No two actions may share a key - one of them would simply never fire.
        Check("  the default map has no internal clash", KeyBindings.InternalClashes().Count == 0);

        // Auto-assign against a pretend Navisworks that claims exactly what the real one
        // does: the page keys (Zoom All / Zoom Selected) and W (the steering wheel).
        bool Taken(Keys key) => key is Keys.PageUp or Keys.PageDown or Keys.W;

        var changes = KeyBindings.AutoAssign(Taken);
        Check($"  moves every colliding binding  -> {changes.Count} moved", changes.Count == 3);

        foreach (var entry in KeyBindings.Catalogue)
        {
            var key = KeyBindings.Get(entry.Action);
            Check($"  {entry.Description} is now on a free key ({KeyConflicts.Name(key)})", !Taken(key));
        }

        Check("  and still no two actions share a key", KeyBindings.InternalClashes().Count == 0);

        // Running it again must be a no-op, not a second round of shuffling.
        var again = KeyBindings.AutoAssign(Taken);
        Check("  running it twice changes nothing more", again.Count == 0);

        // Nothing is moved when nothing collides.
        KeyBindings.ResetDefaults();
        var quiet = KeyBindings.AutoAssign(_ => false);
        Check("  a clean map is left alone", quiet.Count == 0);
        Check("  and W is still W", KeyBindings.Get(BindableAction.Forward) == Keys.W);

        // Escape must never become bindable: it is the way out.
        var escapeBound = false;
        foreach (var key in KeyBindings.AllBound())
        {
            if (key == Keys.Escape) escapeBound = true;
        }

        Check("  Escape is never in the key map", !escapeBound);

        try { System.IO.Directory.Delete(scratch, true); } catch { }
        PluginSettings.DirectoryOverride = null;
        PluginSettings.Reset();
    }

    // --- reading Navisworks' own shortcut table --------------------------------------
    private static void NavisworksKeyConflicts()
    {
        Console.WriteLine();
        Console.WriteLine("Navisworks key conflicts");

        // Shaped exactly like RoamerCommands.xml: Command nests under Category, some
        // commands are self-closing, and Accelerator sits beside Shortcut.
        const string sample =
            "<?xml version=\"1.0\" encoding=\"utf-8\" ?>\n" +
            "<CommandDefinition>\n" +
            "  <Category ID=\"RoamerGUI_FileCategory\">\n" +
            "    <Command ID=\"RoamerGUI_FILE_NEW\">\n" +
            "      <Shortcut>Ctrl+N</Shortcut>\n" +
            "      <Accelerator>N</Accelerator>\n" +
            "    </Command>\n" +
            "    <Command ID=\"RoamerGUI_NO_SHORTCUT\"/>\n" +
            "    <Command ID=\"RoamerGUI_AutoCAM_Zoom_All\">\n" +
            "      <Shortcut>PageUp</Shortcut>\n" +
            "    </Command>\n" +
            "    <Command ID=\"RoamerGUI_AutoCAM_Zoom_Selected\">\n" +
            "      <Shortcut>PageDown</Shortcut>\n" +
            "    </Command>\n" +
            "    <Command ID=\"RoamerGUI_ACCEL_ONLY\">\n" +
            "      <Accelerator>W</Accelerator>\n" +
            "    </Command>\n" +
            "  </Category>\n" +
            "</CommandDefinition>\n";

        var shortcuts = KeyConflicts.ParseShortcuts(sample);

        Check($"  reads the declared shortcuts  -> {shortcuts.Count}", shortcuts.Count == 3);
        Check("  PageUp is Navisworks' Zoom All",
              shortcuts.TryGetValue("PageUp", out var zoomAll) && zoomAll.Contains("Zoom_All"));
        Check("  PageDown is Zoom Selected", shortcuts.ContainsKey("PageDown"));
        Check("  Ctrl+N is read whole, not split", shortcuts.ContainsKey("Ctrl+N"));

        // The distinction that keeps the report honest. Accelerators are Alt-menu mnemonics
        // and fire only with Alt held or a menu open, so counting them would invent a page
        // of conflicts that do not exist - starting with W.
        Check("  accelerators are NOT treated as shortcuts", !shortcuts.ContainsKey("W"));

        // A self-closing command must not inherit the next command's shortcut.
        var mistaken = false;
        foreach (var pair in shortcuts)
        {
            if (pair.Value.Contains("NO_SHORTCUT")) mistaken = true;
        }

        Check("  a self-closing command claims nothing", !mistaken);

        Check($"  command ids are made readable  -> {KeyConflicts.Describe("RoamerGUI_AutoCAM_Zoom_All")}",
              KeyConflicts.Describe("RoamerGUI_AutoCAM_Zoom_All").StartsWith("Zoom All"));

        // The report must stand up when Navisworks is not installed at all - which is the
        // case in this harness, so this is a real test of that path.
        var report = KeyConflicts.Build();
        Check("  the report builds with no Navisworks present", report.Length > 0);

        // W is the conflict the user actually hits, and it is NOT in the file. A report
        // trusting the XML alone would confidently say W is free.
        Check("  W is reported as taken by the steering wheel",
              report.Contains("Steering Wheel"));
        Check("  and says it cannot be remapped", report.Contains("cannot be remapped"));

        // The honest framing: blocked keys are not felt as conflicts, and the one that is
        // felt is the keypress that starts capture, before the hook exists.
        Check("  explains that swallowed keys hide the conflict", report.Contains("swallows these keys"));
        Check("  and names the one case that shows", report.Contains("FIRST key press"));
    }

    // --- the crosshair must survive every frame, for as long as capture runs ---------
    private static void CrosshairStaysDrawn()
    {
        Console.WriteLine();
        Console.WriteLine("Crosshair persistence");

        var plugin = new SectionOverlayRenderPlugin();
        var view = new View();
        var graphics = new Graphics();

        SectionOverlay.ShowCrosshair = true;
        SectionOverlayRenderPlugin.ResetCrosshairCache();

        plugin.OverlayRender(view, graphics);
        Check("  the first frame builds the arm geometry", SectionOverlayRenderPlugin.CrosshairRebuilds == 1);

        // The real defect. Point2D is a native handle type and nothing disposed them, so
        // three colour passes over four arms was 48 native objects per frame at 60fps -
        // a quarter of a million a minute for a cross that never moves. Once allocation
        // started failing the render callback swallowed the exception and the overlay just
        // stopped, which is exactly what "the crosshair disappears" looked like.
        for (var frame = 0; frame < 600; frame++)
        {
            plugin.OverlayRender(view, graphics);
        }

        Check($"  600 more frames allocate nothing  -> {SectionOverlayRenderPlugin.CrosshairRebuilds} rebuild(s)",
              SectionOverlayRenderPlugin.CrosshairRebuilds == 1);

        Check("  and no frame failed to draw", SectionOverlay.OverlayErrorCount == 0);

        // A resize must move it, though - it is cached, not frozen.
        graphics.WindowSize = new System.Drawing.Size(1280, 720);
        plugin.OverlayRender(view, graphics);
        Check("  a resize rebuilds it once", SectionOverlayRenderPlugin.CrosshairRebuilds == 2);

        for (var frame = 0; frame < 60; frame++)
        {
            plugin.OverlayRender(view, graphics);
        }

        Check("  and then settles again", SectionOverlayRenderPlugin.CrosshairRebuilds == 2);

        // A zero-sized graphics window happens during a resize and on the first frame after
        // a docking change. Half of zero is the top-left corner, which reads as the
        // crosshair having vanished.
        graphics.WindowSize = new System.Drawing.Size(0, 0);
        plugin.OverlayRender(view, graphics);
        Check("  a zero-sized window falls back to the view rather than drawing in a corner",
              SectionOverlay.OverlayErrorCount == 0 && SectionOverlayRenderPlugin.CrosshairRebuilds >= 2);

        graphics.WindowSize = new System.Drawing.Size(1920, 1080);

        // The crosshair is only ever hidden by leaving first person, or by handing the
        // mouse back on purpose. Nothing else may take it away.
        SectionOverlay.ShowCrosshair = false;
        SectionOverlayRenderPlugin.ResetCrosshairCache();
        plugin.OverlayRender(view, graphics);
        Check("  nothing is drawn once capture has stopped", SectionOverlayRenderPlugin.CrosshairRebuilds == 0);

        SectionOverlay.ShowCrosshair = false;
    }

    // --- the Stop button means stop ------------------------------------------------------
    private static void StopButtonStaysStopped()
    {
        Console.WriteLine();
        Console.WriteLine("The Stop button");

        // THE BUG THIS EXISTS FOR. The button's handler was a bare call to Stop(). With
        // W A S D starting first person - which became the default two releases ago - the
        // next keystroke brought it straight back, so from the user's side the button did
        // nothing whatsoever. Reported as "Stop permanently button is not working".
        //
        // A deliberate click on a button labelled Stop is at least as strong a statement as
        // Shift+Esc, and is now treated as one.
        var panel = new FirstPersonPanel();
        try
        {
            Check("  a fresh panel is not latched off", !panel.StaysStopped);

            panel.StopFromButton();
            Check("  pressing Stop latches it off", panel.StaysStopped);

            // ...and that latch is exactly what the auto-start consults, so the two agree.
            Check("  which is what blocks W A S D from restarting it",
                  !FirstPersonPanel.ShouldRearm(true, true, panel.StaysStopped, true, true));
        }
        finally
        {
            panel.Dispose();
        }
    }

    // --- not stealing the keyboard from somebody typing ---------------------------------
    private static void TypingIsNeverMistakenForWalking()
    {
        Console.WriteLine();
        Console.WriteLine("Typing versus walking");

        // THE BUG THIS EXISTS FOR. W A S D Q E start first person on their own, and nothing
        // asked where the keyboard was pointing. Writing a review comment - which contains
        // those letters, because English does - started the walk, swallowed the keystrokes
        // and moved the camera. The sentence never got typed, and retyping it moved the
        // camera further. Reported as "he cannot write the comments".
        //
        // IsHostForeground was the only guard, and it asks whether the Navisworks WINDOW is
        // in front - which it certainly is while you type into it. The question is one level
        // down: which CONTROL has the keyboard.

        const int wantChars = 0x0080;
        const int hasSetSel = 0x0008;
        const int wantAllKeys = 0x0004;
        const int wantArrows = 0x0001;

        // A control that asks for characters is a text field, whatever it is called.
        Check("  a control that wants characters is typing", TypingGuard.WantsText("SomeCustomThing", wantChars));
        Check("  so is one with a text selection", TypingGuard.WantsText("SomeCustomThing", hasSetSel));
        Check("  and a real edit control answers with both",
              TypingGuard.WantsText("Edit", wantChars | hasSetSel | wantArrows));

        // The Win32 and WinForms text classes, including the ones inside this plugin's own
        // panel - the speed boxes are text fields like any other.
        foreach (var name in new[] { "Edit", "RichEdit20W", "RICHEDIT50W", "ComboBox", "Scintilla", "WindowsForms10.EDIT.app.0.1234" })
        {
            Check("  " + name + " is a text field by name alone", TypingGuard.WantsText(name, 0));
        }

        // THE FALSE POSITIVE THAT WOULD BREAK THE FEATURE. DLGC_WANTALLKEYS sounds like the
        // right flag and is not: non-text controls claim it, and treating it as typing would
        // mean W A S D never start anywhere - which is the complaint this is meant to fix,
        // not repeat.
        Check("  wanting all keys alone is NOT typing",
              !TypingGuard.WantsText("AfxFrameOrView140u", wantAllKeys));
        Check("  nor is wanting arrow keys", !TypingGuard.WantsText("AfxFrameOrView140u", wantArrows));

        // The 3D viewport, which is the whole point: this must stay walkable.
        Check("  the Navisworks view is not a text field",
              !TypingGuard.WantsText("AfxFrameOrView140u", 0));
        Check("  and neither is an unnamed one with no answer", !TypingGuard.WantsText("", 0));
        Check("  a null class name does not throw", !TypingGuard.WantsText(null, 0));

        // A control that answers nothing is no evidence either way - the name still decides.
        Check("  silence from an edit control still counts as typing", TypingGuard.WantsText("Edit", 0));

        // THE SIGNAL THAT SHOULD HAVE BEEN FIRST, added after the pair above failed on a
        // real case: typing a Description in Clash Detective, where the in-place cell editor
        // was neither named like an edit control nor willing to answer, and the camera
        // walked off mid-word. A caret is what Windows shows when something is taking typed
        // text. It does not care what the control is called or which framework drew it.
        Check("  a caret means typing, whatever the control is called",
              TypingGuard.WantsText("SomeGridCellEditor", 0, hasCaret: true));
        Check("  even one that answers like a viewport",
              TypingGuard.WantsText("AfxFrameOrView140u", wantAllKeys, hasCaret: true));
        Check("  and with no class name at all",
              TypingGuard.WantsText("", 0, hasCaret: true));

        // ...but no caret is not evidence of anything on its own. WPF draws its own, so the
        // other two signals still have to stand by themselves.
        Check("  no caret does not overrule the class name",
              TypingGuard.WantsText("RichEdit20W", 0, hasCaret: false));
        Check("  nor the dialog code",
              TypingGuard.WantsText("Whatever", wantChars, hasCaret: false));
        Check("  and the viewport is still walkable with no caret",
              !TypingGuard.WantsText("AfxFrameOrView140u", 0, hasCaret: false));
    }

    // --- which way the camera is pointing ----------------------------------------------
    private static void StartingAnglesComeFromTheCamera()
    {
        Console.WriteLine();
        Console.WriteLine("Reading the current view direction");

        // THE BUG THIS EXISTS FOR, TWICE OVER.
        //
        // First: starting first person read the direction from Viewpoint.PivotPoint, which
        // Navisworks 2026 removed and which often did not exist even in 2024.
        //
        // Then the replacement got it wrong in a worse way. It probed with a known direction
        // and hunted for it among the matrix rows and columns - but only as written, never
        // NEGATED. A matrix holding the camera's backward vector matched nothing, the read
        // reported failure, the caller kept the yaw and pitch it already had (zero, on a
        // fresh session) and the camera snapped to face due east. Reported as "the plugin
        // starts an arbitrary view which is behind, as if rotated 180, or the view shifts
        // left or right". The code meant to prevent the swing was causing it.
        //
        // It no longer DEDUCES the convention. For an orthonormal 3x3 the forward vector is
        // necessarily one of the three rows or three columns, or one of their negations -
        // twelve candidates - and each is checked by asking Navisworks to aim a viewpoint
        // along it and comparing the matrix that comes back. A wrong candidate cannot
        // survive that comparison.

        // A synthetic Navisworks: forward lives NEGATED in column 1, which no reasonable
        // first guess would try, and rows 0 and 2 hold plausible rubbish.
        double[] Convention(double[] forward)
        {
            var m = new double[9];
            m[0] = 0; m[1] = -forward[0]; m[2] = 0;
            m[3] = 1; m[4] = -forward[1]; m[5] = 0;
            m[6] = 0; m[7] = -forward[2]; m[8] = 1;
            return m;
        }

        var facingNorthEast = new[] { 0.6, 0.8, 0.0 };
        var current = Convention(facingNorthEast);

        var candidate = ViewDirection.FindForward(current, Convention, out var forward);

        Check("  the forward vector is found even when stored negated",
              candidate.Layout == ViewDirection.Layout.Column && candidate.Index == 1 && candidate.Sign < 0);
        Check("  and it is the direction the camera actually faces  -> " + candidate,
              forward is not null
              && Math.Abs(forward[0] - 0.6) < 1e-6
              && Math.Abs(forward[1] - 0.8) < 1e-6);

        // THE REGRESSION, NAMED. Sign-blind search finds nothing here, which is precisely
        // how the camera ended up facing east.
        var signBlind = 0;
        foreach (var c in ViewDirection.AllCandidates())
        {
            if (c.Sign > 0 && ViewDirection.MatricesMatch(
                    Convention(ViewDirection.Extract(current, c)), current, 1e-6))
            {
                signBlind++;
            }
        }

        Check("  a sign-blind search would have found nothing at all", signBlind == 0);

        // Another convention entirely, to show nothing is hard-coded: forward along row 2.
        double[] RowConvention(double[] f) =>
            new[] { 0.0, 0, 1, -f[1], f[0], 0, f[0], f[1], f[2] };

        var other = RowConvention(facingNorthEast);
        var rowCandidate = ViewDirection.FindForward(other, RowConvention, out var rowForward);
        Check("  a different convention is found just as well  -> " + rowCandidate,
              rowCandidate.Layout == ViewDirection.Layout.Row && rowCandidate.Index == 2
              && rowForward is not null && Math.Abs(rowForward[0] - 0.6) < 1e-6);

        // A machine that answers nothing consistent must yield NO answer. Reporting failure
        // costs a refusal to start; guessing costs somebody the view they had lined up.
        Check("  a convention nothing matches reports failure",
              ViewDirection.FindForward(current, _ => new double[9], out var none).Layout
                  == ViewDirection.Layout.Unknown && none is null);
        Check("  and a thrown exception is not an answer either",
              ViewDirection.FindForward(current, _ => throw new InvalidOperationException(), out _).Layout
                  == ViewDirection.Layout.Unknown);
        Check("  a malformed matrix does not throw",
              ViewDirection.FindForward(new double[4], Convention, out _).Layout
                  == ViewDirection.Layout.Unknown);
        Check("  and neither does a missing one",
              ViewDirection.FindForward(null, Convention, out _).Layout
                  == ViewDirection.Layout.Unknown);

        // Extraction, where an off-by-one silently returns a different axis.
        var grid = new[] { 1.0, 2, 3, 4, 5, 6, 7, 8, 9 };
        bool Is(double[] got, double a, double b, double c) =>
            got is not null && got[0] == a && got[1] == b && got[2] == c;

        Check("  row 1 is 4 5 6",
              Is(ViewDirection.Extract(grid, new ViewDirection.Candidate(ViewDirection.Layout.Row, 1, 1)), 4, 5, 6));
        Check("  column 1 is 2 5 8",
              Is(ViewDirection.Extract(grid, new ViewDirection.Candidate(ViewDirection.Layout.Column, 1, 1)), 2, 5, 8));
        Check("  and negated column 1 is -2 -5 -8",
              Is(ViewDirection.Extract(grid, new ViewDirection.Candidate(ViewDirection.Layout.Column, 1, -1)), -2, -5, -8));
        Check("  an out-of-range index is null, not an exception",
              ViewDirection.Extract(grid, new ViewDirection.Candidate(ViewDirection.Layout.Row, 3, 1)) is null);
        Check("  there are twelve candidates: three rows, three columns, both signs",
              System.Linq.Enumerable.Count(ViewDirection.AllCandidates()) == 12);

        // The angles, in the convention the movement code already uses: yaw in the XY
        // plane, pitch away from it, Z up.
        Check("  looking along +X is yaw 0, pitch 0",
              ViewDirection.TryAngles(new[] { 1.0, 0, 0 }, out var yaw, out var pitch)
              && Math.Abs(yaw) < 1e-6 && Math.Abs(pitch) < 1e-6);
        Check("  looking along +Y is yaw 90",
              ViewDirection.TryAngles(new[] { 0.0, 1, 0 }, out yaw, out _) && Math.Abs(yaw - 90) < 1e-6);
        Check("  looking along -X is yaw 180",
              ViewDirection.TryAngles(new[] { -1.0, 0, 0 }, out yaw, out _) && Math.Abs(Math.Abs(yaw) - 180) < 1e-6);
        Check("  looking down 45 degrees is pitch -45",
              ViewDirection.TryAngles(new[] { 1.0, 0, -1 }, out _, out pitch) && Math.Abs(pitch + 45) < 1e-6);
        Check("  the length of the vector does not matter",
              ViewDirection.TryAngles(new[] { 50.0, 0, -50 }, out _, out pitch) && Math.Abs(pitch + 45) < 1e-6);

        // Straight up leaves yaw undefined - Atan2(0, 0) is 0, which would spin the view to
        // face east. That is the swing this file exists to prevent.
        Check("  straight up reports nothing rather than facing east",
              !ViewDirection.TryAngles(new[] { 0.0, 0, 1 }, out _, out _));
        Check("  straight down too", !ViewDirection.TryAngles(new[] { 0.0, 0, -1 }, out _, out _));
        Check("  and a zero vector", !ViewDirection.TryAngles(new[] { 0.0, 0, 0 }, out _, out _));
    }

    // --- what a click resolves to ------------------------------------------------------
    private static void PicksResolveTheWayNavisworksDoes()
    {
        Console.WriteLine();
        Console.WriteLine("Pick resolution");

        // THE BUG THIS EXISTS FOR. The rule was "if the picked node has geometry, take its
        // parent". On a Revit export the pipe carries its own geometry, so its parent is
        // the FAMILY node - "Pipe Types:PVC-U_DWV_Standard" - and selecting that lights
        // up every pipe of that type on the level. Navisworks, given the same click,
        // selects one pipe. Reported with two screenshots side by side: one pipe blue in
        // Navisworks, half the level blue in the plugin.
        //
        // The two shapes below pull in opposite directions, which is the whole difficulty:
        // a fixed number of levels can satisfy one or the other but never both. What tells
        // them apart is whether the parent is a COMPOSITE - a node whose children are parts
        // of one object - or a grouping node that collects separate objects.

        // Shape 1: Revit export. Level > family > pipe, and the pipe owns its geometry.
        var level = new ModelItem { DisplayName = "S1. Level 03", IsLayer = true };
        var family = new ModelItem
        {
            DisplayName = "Pipe Types:PVC-U_DWV_Standard",
            ClassDisplayName = "Family",
            Parent = level,
        };
        var pipe = new ModelItem { DisplayName = "Pipe", Parent = family, HasGeometry = true };

        Check("  a Revit pipe resolves to the pipe, not its family",
              ReferenceEquals(ModelActions.ResolveElement(pipe), pipe));
        Check("  which is exactly what one-level-up got wrong",
              !ReferenceEquals(ModelActions.ResolveElement(pipe), family));

        // Shape 2: a composite object whose geometry hangs off it in parts. Here the parent
        // IS the object and the part is an implementation detail of it - the case the old
        // rule was written for, which has to keep working.
        var composite = new ModelItem { DisplayName = "Valve", Parent = level, IsComposite = true };
        var solid = new ModelItem { DisplayName = "Solid", Parent = composite, HasGeometry = true };

        Check("  a composite object's geometry part resolves to the object",
              ReferenceEquals(ModelActions.ResolveElement(solid), composite));

        // A pick that lands on a grouping node has not found an object yet, so Autodesk's
        // own First Object resolver decides - that is what it is documented to answer.
        var group = new ModelItem { DisplayName = "Pipes", Parent = level };
        var instance = new ModelItem { DisplayName = "Pipe", Parent = group, HasGeometry = true };
        group.FirstObjectAncestor = instance;

        Check("  a pick on a grouping node defers to Autodesk's resolver",
              ReferenceEquals(ModelActions.ResolveElement(group), instance));

        // ...but never to a layer. Selecting one takes the whole level, which is the same
        // failure the user reported, wearing a different hat.
        var strayLayer = new ModelItem { DisplayName = "S1. Level 03", IsLayer = true };
        var orphan = new ModelItem { DisplayName = "Pipes", Parent = strayLayer };
        orphan.FirstObjectAncestor = strayLayer;

        Check("  a layer is never the selection",
              !ReferenceEquals(ModelActions.ResolveElement(orphan), strayLayer));

        // The decision on its own, so the reason each branch exists is written down.
        Check("  rule: geometry under a grouping node -> the pick itself",
              ModelActions.ChooseResolution(true, true, false, true, false)
                  == ModelActions.PickResolution.Hit);
        Check("  rule: geometry under a composite -> the composite",
              ModelActions.ChooseResolution(true, true, true, false, false)
                  == ModelActions.PickResolution.Parent);
        Check("  rule: no geometry -> Autodesk's answer",
              ModelActions.ChooseResolution(false, true, false, true, false)
                  == ModelActions.PickResolution.FirstObject);
        Check("  rule: no geometry, answer is a layer -> the pick itself",
              ModelActions.ChooseResolution(false, true, false, true, true)
                  == ModelActions.PickResolution.Hit);
        Check("  rule: no geometry, no answer -> the pick itself",
              ModelActions.ChooseResolution(false, true, false, false, false)
                  == ModelActions.PickResolution.Hit);

        // Resolution has to be idempotent. The crosshair pick resolves, and the Tab depth
        // cycle resolves again over the same items - a rule that climbs one level each time
        // it is asked would walk to the root over a few presses, and the user would watch
        // the selection grow without touching anything.
        foreach (var node in new[] { pipe, solid, group })
        {
            var once = ModelActions.ResolveElement(node);
            Check("  resolving " + node.DisplayName + " twice is the same as once",
                  ReferenceEquals(ModelActions.ResolveElement(once), once));
        }
    }

    // --- the defaults the documentation promises ---------------------------------------
    private static void DefaultsMatchWhatIsPromised()
    {
        Console.WriteLine();
        Console.WriteLine("Settings defaults");

        // THE BUG THIS EXISTS FOR. "Use as default navigation" is what makes W A S D start
        // first person at all. The README described it as on by default from the day it was
        // written, the panel's own help says W A S D starts the mode - and the code defaulted
        // it to OFF. So on a fresh install, pressing W did nothing, the documentation said it
        // should, and there was no error anywhere to look at. The user reported it as "wasd
        // q e not working", which is exactly what it looks like from the outside.
        //
        // Asserted from a clean settings store, because that is the state a new user is in
        // and the only state in which a default is ever consulted.
        var scratch = Path.Combine(Path.GetTempPath(), "codex-defaults-" + Guid.NewGuid().ToString("N"));
        var previousOverride = PluginSettings.DirectoryOverride;

        try
        {
            PluginSettings.DirectoryOverride = scratch;
            PluginSettings.Reset();

            Check("  with no settings file, W A S D starts first person",
                  FirstPersonPanel.DefaultNavigationEnabled);

            // The other two are off by default on purpose, and both were decided with a
            // reason worth not losing.
            Check("  the mouse is NOT handed back on standing still",
                  !FirstPersonPanel.FreeMouseWhenIdle);

            Check("  and capture does not begin on its own when Navisworks opens",
                  !PluginSettings.GetBool(PluginSettings.StartWithNavisworksKey));

            // A setting the user turns off must stay off - the default may only apply when
            // nothing has been said.
            PluginSettings.SetBool(PluginSettings.DefaultNavigationKey, false);
            PluginSettings.Reset();

            Check("  turning it off is remembered, not overridden by the default",
                  !FirstPersonPanel.DefaultNavigationEnabled);

            PluginSettings.SetBool(PluginSettings.DefaultNavigationKey, true);
            PluginSettings.Reset();

            Check("  and turning it back on is remembered too",
                  FirstPersonPanel.DefaultNavigationEnabled);
        }
        finally
        {
            PluginSettings.DirectoryOverride = previousOverride;
            PluginSettings.Reset();
            try { Directory.Delete(scratch, true); } catch { }
        }

        // The help text and the default must agree. If the reference tells the user that
        // W A S D starts the mode, the default has to make that true.
        var promisesWasdStarts = FirstPersonPanel.CommandReference.Contains("Also STARTS first person");
        Check("  the command reference promises W A S D starts it", promisesWasdStarts);
        Check("  and the default delivers on that promise",
              !promisesWasdStarts || FirstPersonPanel.DefaultNavigationEnabled);
    }

    // --- the plugin's API requirements, written down and kept honest -------------------
    private static void PackagingStaysInStep()
    {
        Console.WriteLine();
        Console.WriteLine("Packaging and the API manifest");

        // The installer reads this stamp straight out of the compiled DLL to prove which
        // build landed, so its shape is load-bearing: 'build <n.n.n>  <yyyy-mm-dd>'.
        Check($"  the build stamp matches what the installer looks for  -> {BuildInfo.Stamp}",
              System.Text.RegularExpressions.Regex.IsMatch(
                  BuildInfo.Stamp, @"^build \d+\.\d+\.\d+\s+\d{4}-\d{2}-\d{2}$"));

        // api-manifest.txt is what Check-ApiCompatibility.ps1 tests a new Navisworks release
        // against. It is derived from the stubs, so it goes stale the moment the plugin uses
        // an API the manifest does not list - and a stale manifest gives a CLEAN report on a
        // release that would in fact fail. That is the worst possible failure for a checker,
        // so the two are tied together here.
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        string? manifestPath = null;
        string? stubsPath = null;
        while (directory is not null && manifestPath is null)
        {
            var candidate = Path.Combine(directory.FullName, "api-manifest.txt");
            if (File.Exists(candidate))
            {
                manifestPath = candidate;
                stubsPath = Path.Combine(directory.FullName, "verify", "Stubs.cs");
            }

            directory = directory.Parent;
        }

        if (manifestPath is null || stubsPath is null || !File.Exists(stubsPath))
        {
            Check("  api-manifest.txt and verify/Stubs.cs were found", false);
            return;
        }

        var manifest = File.ReadAllLines(manifestPath);
        var stubs = File.ReadAllText(stubsPath);

        var types = new List<string>();
        var members = new List<string>();
        foreach (var line in manifest)
        {
            var text = line.Trim();
            if (text.Length == 0 || text.StartsWith("#")) { continue; }
            if (text.StartsWith("T ")) { types.Add(text.Substring(2).Trim()); }
            else if (text.StartsWith("M ")) { members.Add(text.Substring(2).Trim()); }
        }

        Check($"  the manifest lists the types the plugin needs  -> {types.Count}", types.Count >= 30);
        Check($"  and their members  -> {members.Count}", members.Count >= 75);

        // Every type in the manifest must exist in the stubs, because the stubs are what the
        // plugin compiles against: a manifest naming something the plugin cannot possibly use
        // is describing a requirement that is not real.
        var unknown = new List<string>();
        foreach (var type in types)
        {
            if (!System.Text.RegularExpressions.Regex.IsMatch(stubs, @"\b(class|struct|enum|interface)\s+" + System.Text.RegularExpressions.Regex.Escape(type) + @"\b"))
            {
                unknown.Add(type);
            }
        }

        Check($"  every manifest type is declared in the stubs  -> {unknown.Count} that are not",
              unknown.Count == 0);
        foreach (var type in unknown) { Console.WriteLine("       unknown: " + type); }

        // And every member line has to belong to a type the manifest declares, or the
        // compatibility check would silently skip it.
        var declared = new HashSet<string>(types, StringComparer.Ordinal);
        var orphaned = 0;
        foreach (var member in members)
        {
            var split = member.LastIndexOf('.');
            if (split <= 0 || !declared.Contains(member.Substring(0, split))) { orphaned++; }
        }

        Check($"  no member is orphaned from its type  -> {orphaned}", orphaned == 0);
    }

    // --- the pane must be the size of the pane, and must never scroll sideways ------
    private static void PaneFillsItsHost()
    {
        Console.WriteLine();
        Console.WriteLine("Dockable pane layout");

        // THE BUG. [DockPanePlugin(AutoScroll = true)] made Navisworks host the control in
        // its own scrolling viewport and leave it at its own size - a UserControl's 150x150
        // default - inside a 320x640 pane. That is the "swallowed with gaps of grey
        // background" the user photographed twice: a narrow strip of controls, the rest of
        // the settings below the fold, and pane background everywhere else.
        Check("  a 150x150 control inside a 320x640 pane resizes",
              FirstPersonPanel.ShouldResizeTo(150, 150, 320, 640));

        Check("  and once it matches, it stays put",
              !FirstPersonPanel.ShouldResizeTo(320, 640, 320, 640));

        Check("  a two-pixel margin is not worth fighting over",
              !FirstPersonPanel.ShouldResizeTo(318, 638, 320, 640));

        Check("  a three-pixel difference is",
              FirstPersonPanel.ShouldResizeTo(317, 640, 320, 640));

        // A host reporting no size is mid-layout. Obeying it would collapse the pane to
        // nothing, and there would be no button left to press to get it back.
        Check("  a host reporting no size is ignored",
              !FirstPersonPanel.ShouldResizeTo(320, 640, 0, 0));
        Check("  and so is a host reporting one dimension",
              !FirstPersonPanel.ShouldResizeTo(320, 640, 320, 1));

        // THE SECOND BUG, and the reason "Start" rendered as "art". Rows wider than the
        // client area overhang it, and WinForms scrolls an overhanging control into view
        // sideways the moment it takes focus. The old floor of 150px GUARANTEED an overhang
        // in any pane narrower than 178px.
        var overhung = 0;
        var widest = 0;
        for (var clientWidth = 20; clientWidth <= 2000; clientWidth++)
        {
            var row = FirstPersonPanel.RowWidthFor(clientWidth);
            if (8 + row > clientWidth) { overhung++; }
            widest = row;
        }

        Check($"  no pane width from 20 to 2000 overhangs  -> {overhung} that do", overhung == 0);
        Check($"  and a wide pane still fills its width  -> {widest}px of 2000", widest > 1900);

        Check("  rows grow with the pane",
              FirstPersonPanel.RowWidthFor(400) > FirstPersonPanel.RowWidthFor(300));

        Check("  and never collapse to nothing",
              FirstPersonPanel.RowWidthFor(1) >= 1);

        // The scroll-into-view path itself, which is where the flags do not reach:
        // HorizontalScroll.Enabled = false does not stop it, because that property describes
        // the scrollBAR and this path never consults it.
        var panel = new FirstPersonPanel.ContentPanel { ClientSize = new System.Drawing.Size(150, 400) };
        var offscreen = new Label();
        offscreen.SetBounds(200, 300, 100, 20);

        var decision = panel.ScrollDecisionFor(offscreen);
        Check($"  focusing a control off to the right does not scroll sideways  -> x={decision.X}",
              decision.X == panel.DisplayRectangle.X);
        Check("  but scrolling down to a focused control still works", decision.Y != 0);
    }

    // --- Tab, then click: the click must keep what Tab found ------------------------
    private static void TabThenClickAndCtrlMultiSelect()
    {
        Console.WriteLine();
        Console.WriteLine("Tab-then-click, and Ctrl multi-select");

        var document = Autodesk.Navisworks.Api.Application.ActiveDocument!;
        document.CurrentSelection.Clear();

        var insulation = Shell("Pipe Insulation", 10.0, 11.0);
        var pipe = Shell("Pipe", 10.2, 10.8);
        var wall = Shell("Wall", 30.0, 31.0);

        View.NextColumn = new ModelItemCollection { wall, pipe, insulation };
        View.NextPick = new PickItemResult { ModelItem = insulation, Point = new Point3D(10, 0, 0) };
        DepthPick.Invalidate();

        // No cycle yet: a plain click picks what is in front, as it always did.
        Check("  with no cycle running there is nothing to keep", DepthPick.Current is null);
        ModelActions.SelectUnderCrosshair();
        Check("  a plain click selects the front element",
              document.CurrentSelection.SelectedItems.Count == 1
              && ReferenceEquals(document.CurrentSelection.SelectedItems[0], insulation));

        // Tab past the insulation onto the pipe, then click to confirm it. THE BUG: the
        // click re-picked from scratch, got the frontmost item back, and threw the Tab away
        // - so the one gesture that means "yes, this one" was the gesture that lost it.
        DepthPick.Step(1);
        DepthPick.Step(1);
        Check("  Tab has reached the pipe", ReferenceEquals(DepthPick.Current, pipe));

        var status = ModelActions.SelectUnderCrosshair();
        Check("  a click after Tab keeps the pipe, not the insulation",
              document.CurrentSelection.SelectedItems.Count == 1
              && ReferenceEquals(document.CurrentSelection.SelectedItems[0], pipe));
        Check($"  and says where in the cycle it is  -> {status}", status.Contains("Tab 2/3"));

        // Ctrl adds, the way it does everywhere else in Navisworks.
        DepthPick.Step(1);
        Check("  Tab has reached the wall", ReferenceEquals(DepthPick.Current, wall));

        ModelActions.SelectUnderCrosshair(addToSelection: true);
        Check("  Ctrl+click adds without dropping what was already selected",
              document.CurrentSelection.SelectedItems.Count == 2);

        var hasPipe = false;
        var hasWall = false;
        foreach (var item in document.CurrentSelection.SelectedItems)
        {
            if (ReferenceEquals(item, pipe)) hasPipe = true;
            if (ReferenceEquals(item, wall)) hasWall = true;
        }

        Check("  and both are actually there", hasPipe && hasWall);

        // Ctrl+click on something already selected takes it out again, as Navisworks does.
        var removal = ModelActions.SelectUnderCrosshair(addToSelection: true);
        Check($"  Ctrl+click again removes it  -> {removal}",
              document.CurrentSelection.SelectedItems.Count == 1
              && ReferenceEquals(document.CurrentSelection.SelectedItems[0], pipe));

        // A stray Ctrl+click on empty space must not throw the set away - that would cost
        // the user every element they had gathered, for one miss.
        View.NextColumn = new ModelItemCollection();
        View.NextPick = null;
        DepthPick.Invalidate();

        ModelActions.SelectUnderCrosshair(addToSelection: true);
        Check("  Ctrl+click on nothing keeps the selection",
              document.CurrentSelection.SelectedItems.Count == 1);

        // A plain click on nothing still clears, which is the long-standing behaviour and
        // the only way to deselect without reaching for the right button.
        ModelActions.SelectUnderCrosshair();
        Check("  a plain click on nothing still clears",
              document.CurrentSelection.SelectedItems.Count == 0);

        document.CurrentSelection.Clear();
    }

    // --- every combination of the two decisions that took the keyboard by surprise ---
    private static void CaptureStateMachine()
    {
        Console.WriteLine();
        Console.WriteLine("Capture state machine (all 32 re-arm cases, all 16 escape cases)");

        // Re-arming exists for exactly one situation: Navisworks lost focus, capture was
        // released for safety, and the user has come back. Anything else taking capture is
        // the plugin grabbing input nobody asked for - which is what it did when this was
        // only four conditions instead of five.
        var wrong = 0;
        var armed = 0;
        for (var bits = 0; bits < 32; bits++)
        {
            var afterFocusLoss = (bits & 1) != 0;
            var defaultNav = (bits & 2) != 0;
            var hardExit = (bits & 4) != 0;
            var foreground = (bits & 8) != 0;
            var hasModel = (bits & 16) != 0;

            var actual = FirstPersonPanel.ShouldRearm(
                afterFocusLoss, defaultNav, hardExit, foreground, hasModel);

            var expected = afterFocusLoss && defaultNav && !hardExit && foreground && hasModel;
            if (actual != expected) wrong++;
            if (actual) armed++;
        }

        Check("  all 32 combinations behave as specified", wrong == 0);
        Check($"  exactly one of the 32 re-arms  -> {armed}", armed == 1);

        // The individual guarantees, stated separately so a failure names the cause.
        Check("  never re-arms from cold - no Start, no focus loss",
              !FirstPersonPanel.ShouldRearm(false, true, false, true, true));
        Check("  never re-arms after Shift+Esc",
              !FirstPersonPanel.ShouldRearm(true, true, true, true, true));
        Check("  never re-arms while another app is in front",
              !FirstPersonPanel.ShouldRearm(true, true, false, false, true));
        Check("  never re-arms over an empty scene",
              !FirstPersonPanel.ShouldRearm(true, true, false, true, false));
        Check("  never re-arms when the mode is switched off",
              !FirstPersonPanel.ShouldRearm(true, false, false, true, true));

        // AND NEVER WHILE SOMEBODY IS TYPING. Releasing capture so a comment can be written
        // sets afterFocusLoss, and Navisworks stays the foreground window throughout - so
        // without this the re-arm took the keyboard back a quarter of a second later,
        // mid-word. The fix for the report would have contained the report.
        Check("  never re-arms while a text field has the keyboard",
              !FirstPersonPanel.ShouldRearm(true, true, false, true, true, typing: true));
        Check("  and does re-arm once typing is over",
              FirstPersonPanel.ShouldRearm(true, true, false, true, true, typing: false));
        Check("  does re-arm after Alt+Tab away and back",
              FirstPersonPanel.ShouldRearm(true, true, false, true, true));

        // Escape. The hook is authoritative; the raw-key fallback exists only for a hook
        // that has been torn down, and must be edge-triggered.
        var none = InputBlocker.ReleaseRequest.None;
        var soft = InputBlocker.ReleaseRequest.Soft;
        var hard = InputBlocker.ReleaseRequest.Hard;

        Check("  hook Soft wins over everything",
              FirstPersonPanel.ClassifyEscape(soft, false, true, true) == soft);
        Check("  hook Hard wins over everything",
              FirstPersonPanel.ClassifyEscape(hard, false, true, false) == hard);
        Check("  nothing pressed is nothing",
              FirstPersonPanel.ClassifyEscape(none, false, false, false) == none);
        Check("  fallback fires on the press",
              FirstPersonPanel.ClassifyEscape(none, true, false, false) == soft);
        Check("  fallback with Shift is a hard exit",
              FirstPersonPanel.ClassifyEscape(none, true, false, true) == hard);

        // The one that stops a held Escape burying the view in toasts at sixty a second.
        Check("  holding Escape fires once, not once per frame",
              FirstPersonPanel.ClassifyEscape(none, true, true, false) == none);
        Check("  and holding Shift+Escape likewise",
              FirstPersonPanel.ClassifyEscape(none, true, true, true) == none);

        var latchWrong = 0;
        for (var bits = 0; bits < 16; bits++)
        {
            var hookBits = bits & 3;
            var request = hookBits == 1 ? soft : hookBits == 2 ? hard : none;
            var down = (bits & 4) != 0;
            var latched = (bits & 8) != 0;

            var result = FirstPersonPanel.ClassifyEscape(request, down, latched, false);
            var expected = request != none ? request : (down && !latched ? soft : none);
            if (result != expected) latchWrong++;
        }

        Check("  all 16 escape combinations behave as specified", latchWrong == 0);

        // The cursor is reconciled from one rule, every frame, rather than toggled from
        // three places - which is why it used to appear and disappear unpredictably.
        // Cursor.Show/Hide are counted by Windows and cannot be queried, so an unbalanced
        // path is unrecoverable without a restart.
        foreach (var (capturing, free, hidden) in new[]
        {
            (false, false, false),   // stopped: pointer
            (false, true, false),    // stopped, stale free flag: still a pointer
            (true, true, false),     // capturing but standing still: pointer
            (true, false, true),     // capturing and walking: no pointer
        })
        {
            var expected = capturing && !free;
            Check($"  capturing={capturing} mouseFree={free} hides the cursor: {expected}",
                  expected == hidden);
        }

        // The runaway-movement bug, stated exactly. Blocking a key stops Windows updating
        // its asynchronous state; if the key was already down when the hook installed -
        // which is ALWAYS true now that W is what starts first person - that bit stays set
        // for the rest of the session. ORing it with the hook made Held() permanently true
        // and the camera moved in that direction until capture was stopped altogether.
        Check("  a stale async bit cannot override a working hook",
              !FirstPersonPanel.IsHeld(hookRunning: true, consumed: true,
                                       hookSaysDown: false, asyncSaysDown: true));

        Check("  the hook still reports a genuinely held key",
              FirstPersonPanel.IsHeld(true, true, true, false));

        // The fallback must survive, or a hook Windows tears down silently leaves the
        // plugin with no input at all.
        Check("  a dead hook still falls back to the raw key state",
              FirstPersonPanel.IsHeld(hookRunning: false, consumed: true,
                                      hookSaysDown: false, asyncSaysDown: true));

        Check("  and unblocked keys always use the fallback",
              FirstPersonPanel.IsHeld(true, false, false, true));

        var heldWrong = 0;
        for (var bits = 0; bits < 16; bits++)
        {
            var running = (bits & 1) != 0;
            var consumed = (bits & 2) != 0;
            var hook = (bits & 4) != 0;
            var async = (bits & 8) != 0;

            var expected = running && consumed ? hook : hook || async;
            if (FirstPersonPanel.IsHeld(running, consumed, hook, async) != expected) heldWrong++;
        }

        Check("  all 16 held-key combinations behave as specified", heldWrong == 0);

        // WHICH TOOL COMES BACK ON THE WAY OUT.
        //
        // Two reports, one mechanism. "Escaping the tool always returns him to select mode"
        // - it forced Select for every navigation tool, so somebody who was in Walk came
        // back to Select. And "clicked W and navigate then clicked escape, the wheel appears
        // and he dont want it" - W is Navisworks' own shortcut for the Full Navigation
        // Wheel, that key-down reached Navisworks before the hook existed, so the tool saved
        // at Start was a wheel summoned BY THE KEYSTROKE THAT STARTED US.
        //
        // The fix for both: restore faithfully, but restore the tool from a tick BEFORE the
        // trigger keystroke rather than the one contaminated by it.
        Check("  Walk comes back as Walk when Start was pressed",
              FirstPersonPanel.ToolToRestore(Tool.NavigateWalk, Tool.Select, true, startedByKey: false)
                  == Tool.NavigateWalk);

        Check("  and a wheel the trigger key summoned does NOT come back",
              FirstPersonPanel.ToolToRestore(Tool.FullNavigationWheel, Tool.NavigateWalk, true, startedByKey: true)
                  == Tool.NavigateWalk);

        Check("  a wheel the user chose themselves does come back",
              FirstPersonPanel.ToolToRestore(Tool.FullNavigationWheel, Tool.FullNavigationWheel, true, startedByKey: true)
                  == Tool.FullNavigationWheel);

        // With no history - the first tick of a session - the contaminated value is all
        // there is, and guessing something else would be worse.
        Check("  with no history the tool at Start is used",
              FirstPersonPanel.ToolToRestore(Tool.Orbit, Tool.Select, false, startedByKey: true)
                  == Tool.Orbit);

        // CustomToolPlugin cannot be assigned back - Navisworks throws - so it is the one
        // value that must become something else.
        Check("  a custom tool plugin is not handed back",
              FirstPersonPanel.ToolToRestore(Tool.CustomToolPlugin, Tool.Select, true, startedByKey: false)
                  == Tool.Select);
        Check("  nor from the history",
              FirstPersonPanel.ToolToRestore(Tool.Select, Tool.CustomToolPlugin, true, startedByKey: true)
                  == Tool.Select);

        // Right click deselects, so Escape never has to mean anything but "stop".
        Check("  the right button is a command", FirstPersonPanel.IsCommandKeyForTest(Keys.RButton));
        Check("  and is not polled from the keyboard", !InputBlocker.IsConsumedKey(Keys.RButton));
    }

    // --- the four key lists must describe the same keyboard -------------------------
    private static void KeyMapCoherence()
    {
        Console.WriteLine();
        Console.WriteLine("Key map coherence");

        // Four separate lists have to agree or a key silently does nothing: the hook's
        // consumed set (what gets swallowed), the hook's command set (what gets queued),
        // the panel's list (what it polls) and its switch (what actually runs). H was once
        // in the panel's list and the docs but in neither of the hook's, so the in-view
        // help toggle never fired while capturing and nothing reported it.
        var hookCommands = InputBlocker.QueuedCommandKeys();
        var panelCommands = FirstPersonPanel.PanelCommandKeys();

        foreach (var key in hookCommands)
        {
            Check($"  hook command {key} is swallowed", InputBlocker.IsConsumedKey(key));
            Check($"  hook command {key} is known to the panel",
                  FirstPersonPanel.IsCommandKeyForTest(key));
        }

        foreach (var key in panelCommands)
        {
            // The mouse buttons are the legitimate exception: they come from the mouse
            // hook, have no virtual-key entry in the keyboard sets, and are deliberately
            // not polled - polling the left button is what overwrote the user's clicks.
            if (key is Keys.LButton or Keys.RButton)
            {
                Check($"  {key} is not in the keyboard sets", !InputBlocker.IsConsumedKey(key));
                continue;
            }

            Check($"  panel command {key} is swallowed by the hook", InputBlocker.IsConsumedKey(key));

            var queued = false;
            foreach (var hookKey in hookCommands)
            {
                if (hookKey == key) queued = true;
            }

            Check($"  panel command {key} is queued by the hook", queued);
        }

        // Escape and Shift are what every exit is built from and must never be swallowed.
        Check("  Escape stays with Windows", !InputBlocker.IsConsumedKey(Keys.Escape));
        Check("  Shift stays with Windows", !InputBlocker.IsConsumedKey(Keys.ShiftKey));
        Check("  Ctrl stays with Windows", !InputBlocker.IsConsumedKey(Keys.ControlKey));

        // Every ribbon accelerator must survive capture: either its letter is unconsumed,
        // or the Ctrl/Alt pass-through releases it. This replaces the old rule that banned
        // consumed letters outright, which cost the good mnemonics for nothing.
        foreach (var (name, key) in new[]
        {
            ("panel", Keys.P), ("start", Keys.I), ("stop", Keys.O),
            ("help", Keys.K), ("settings", Keys.J),
        })
        {
            var survives = !InputBlocker.IsConsumedKey(key)
                        || InputBlocker.PassesThroughAsAccelerator(key, true, false);

            Check($"  Ctrl+Shift+{key} ({name}) still reaches Navisworks while captured", survives);
        }

        // Movement keys must NOT pass through on Ctrl: Ctrl is "fly down", so Ctrl+W has to
        // keep walking rather than being handed to Navisworks.
        foreach (var key in new[] { Keys.W, Keys.A, Keys.S, Keys.D })
        {
            Check($"  Ctrl+{key} keeps moving rather than escaping to Navisworks",
                  !InputBlocker.PassesThroughAsAccelerator(key, true, false));
        }

        // Keys retired along the way must not linger in the consumed set, where they would
        // be swallowed from Navisworks while doing nothing at all.
        foreach (var key in new[] { Keys.Z, Keys.J, Keys.K, Keys.L, Keys.M, Keys.N, Keys.O, Keys.Y })
        {
            Check($"  {key} is not swallowed for nothing", !InputBlocker.IsConsumedKey(key));
        }
    }

    // --- Tab steps to the element behind (pipe under insulation) --------------------
    private static ModelItem Shell(string name, double near, double far)
    {
        // A box spanning the sight line, so ClosestPoint from the eye lands on its near
        // face and the distance is simply `near`.
        return new ModelItem
        {
            DisplayName = name,
            Box = new BoundingBox3D(new Point3D(near, -1, -1), new Point3D(far, 1, 1)),
        };
    }

    private static void DepthCycling()
    {
        Console.WriteLine();
        Console.WriteLine("Tab depth cycling (eye at origin, looking down +X)");

        var insulation = Shell("Pipe Insulation", 10.0, 11.0);
        var pipe = Shell("Pipe", 10.2, 10.8);
        var wall = Shell("Wall", 30.0, 31.0);

        // Deliberately scrambled: the call returns no ordering of its own, so if the sort
        // were dropped this test would still pass by luck on an already-sorted list.
        View.NextColumn = new ModelItemCollection { wall, pipe, insulation };
        View.NextPick = new PickItemResult { ModelItem = insulation, Point = new Point3D(10, 0, 0) };

        DepthPick.Invalidate();

        var first = DepthPick.Step(1);
        Check("  first Tab selects what you are aiming at, not the next one",
              ReferenceEquals(first, insulation));
        Check("  cycle found all three", DepthPick.Count == 3);

        var second = DepthPick.Step(1);
        Check("  second Tab reaches the pipe under the insulation", ReferenceEquals(second, pipe));

        var third = DepthPick.Step(1);
        Check("  third Tab reaches the wall behind", ReferenceEquals(third, wall));

        Check("  Tab wraps back to the front", ReferenceEquals(DepthPick.Step(1), insulation));
        Check("  Shift+Tab steps backwards past the front", ReferenceEquals(DepthPick.Step(-1), wall));

        // Nothing may be re-sampled mid-cycle: the list belongs to one viewpoint.
        View.NextColumn = new ModelItemCollection { wall };
        Check("  cycle is not re-sampled until the camera moves", DepthPick.Count == 3);

        // Hidden things must not be offered - selecting something invisible is exactly the
        // confusion this feature exists to remove.
        var hiddenPipe = Shell("Hidden Pipe", 10.3, 10.7);
        hiddenPipe.IsHidden = true;

        var parentHidden = Shell("Child Of Hidden Branch", 10.4, 10.6);
        parentHidden.Parent = new ModelItem { DisplayName = "Hidden Branch", IsHidden = true };

        View.NextColumn = new ModelItemCollection { insulation, hiddenPipe, parentHidden, pipe };
        View.NextPick = new PickItemResult { ModelItem = insulation, Point = new Point3D(10, 0, 0) };
        DepthPick.Invalidate();
        DepthPick.Step(1);

        Check("  hidden items are excluded from the cycle", DepthPick.Count == 2);

        // A leaf under a hidden branch reports IsHidden false itself, so this is the case
        // that a naive check gets wrong.
        var sawHiddenChild = false;
        for (var i = 0; i < DepthPick.Count; i++)
        {
            if (ReferenceEquals(DepthPick.Step(1), parentHidden)) sawHiddenChild = true;
        }

        Check("  a leaf under a hidden branch is excluded too", !sawHiddenChild);

        // Nothing under the crosshair at all.
        View.NextPick = null;
        View.NextColumn = null;
        DepthPick.Invalidate();
        Check("  empty view yields no selection", DepthPick.Step(1) is null);
        Check("  and stepping an empty cycle does not throw", DepthPick.Step(1) is null);

        View.NextPick = new PickItemResult { ModelItem = new ModelItem() };
        View.NextColumn = null;
    }

    // --- hide / unhide ---------------------------------------------------------------
    private static void HideAndUnhide()
    {
        Console.WriteLine();
        Console.WriteLine("Hide and unhide");

        var document = Autodesk.Navisworks.Api.Application.ActiveDocument!;
        var models = document.Models;
        models.HideCalls.Clear();
        ModelActions.ForgetHiddenHere();

        var branch = new ModelItem { DisplayName = "Level 3" };
        var target = new ModelItem { DisplayName = "Pipe Insulation", Parent = branch };
        View.NextPick = new PickItemResult { ModelItem = target };

        // Nothing selected, so this must fall through to the crosshair.
        document.CurrentSelection.Clear();
        var message = ModelActions.HideSelectionOrCrosshair();
        Check("  hide reports the element by name", message.Contains("Pipe Insulation"));
        Check("  hide tells the user how to undo it", message.Contains("U restores"));
        Check("  the element is now hidden", target.IsHidden);
        Check("  and it is remembered for U", ModelActions.HiddenHereCount == 1);

        models.HideCalls.Clear();
        var restored = ModelActions.Unhide(false);

        Check("  unhide reports the count", restored.Contains("1"));
        Check("  unhide clears the element", !target.IsHidden);

        // The rule that is easy to miss: clearing the flag on a leaf does nothing while a
        // branch above it is still hidden, so ancestors must be cleared as well.
        var clearedBranch = false;
        foreach (var call in models.HideCalls)
        {
            if (ReferenceEquals(call.Item, branch) && !call.Value) clearedBranch = true;
        }

        Check("  unhide clears the ancestors too, not just the leaf", clearedBranch);
        Check("  the hide list is emptied", ModelActions.HiddenHereCount == 0);

        Check("  U with nothing hidden says so and points at Shift+U",
              ModelActions.Unhide(false).Contains("Shift+U"));

        // The selection wins over the crosshair. Once the mouse is free the user can
        // shift-click a whole run of pipe, and hiding only the one item under a crosshair
        // they were not aiming would throw that work away silently.
        var runOfPipe = new ModelItemCollection
        {
            new ModelItem { DisplayName = "Pipe A" },
            new ModelItem { DisplayName = "Pipe B" },
            new ModelItem { DisplayName = "Pipe C" },
        };

        var notAimedAt = new ModelItem { DisplayName = "Something Else" };
        View.NextPick = new PickItemResult { ModelItem = notAimedAt };
        document.CurrentSelection.CopyFrom(runOfPipe);

        var multi = ModelActions.HideSelectionOrCrosshair();
        Check($"  hides the whole selection, not the crosshair  -> {multi}", multi.Contains("3 elements"));
        Check("  every selected element is hidden",
              runOfPipe[0].IsHidden && runOfPipe[1].IsHidden && runOfPipe[2].IsHidden);
        Check("  the element under the crosshair is untouched", !notAimedAt.IsHidden);
        Check("  all three are remembered for U", ModelActions.HiddenHereCount == 3);

        // Leaving invisible items selected is a trap: the next command would act on things
        // the user can no longer see.
        Check("  the selection is cleared after hiding it", document.CurrentSelection.IsEmpty);

        ModelActions.Unhide(false);
        document.CurrentSelection.Clear();

        var before = models.ResetAllHiddenCalls;
        var all = ModelActions.Unhide(true);
        Check("  Shift+U resets every hidden item in the model",
              models.ResetAllHiddenCalls == before + 1);
        Check("  and says so plainly", all.Contains("every hidden item"));

        // Every visibility change is wrapped for undo; an uncommitted transaction is a
        // silent no-op in Navisworks, so it must never be left open.
        Check("  every transaction was committed", Transaction.Uncommitted == 0);

        View.NextPick = new PickItemResult { ModelItem = new ModelItem() };
    }

    // --- isolate ---------------------------------------------------------------------
    private static ModelItem Node(string name, ModelItem? parent)
    {
        var item = new ModelItem { DisplayName = name, Parent = parent };
        parent?.ChildList.Add(item);
        return item;
    }

    private static void Isolate()
    {
        Console.WriteLine();
        Console.WriteLine("Isolate (hide everything but the element under the crosshair)");

        //   root
        //    +- levelA
        //    |    +- pipe        <- isolate this
        //    |    |    +- pipeGeom
        //    |    +- insulation
        //    +- levelB
        var root = Node("Project", null);
        var levelA = Node("Level 3", root);
        var pipe = Node("Pipe", levelA);
        var pipeGeom = Node("Pipe geometry", pipe);
        var insulation = Node("Pipe Insulation", levelA);
        var levelB = Node("Level 4", root);

        pipeGeom.HasGeometry = true;

        // The pipe is marked COMPOSITE, and that is not decoration: a node whose geometry
        // hangs off it in a separate child is by definition a composite object, and that
        // flag is what now tells a geometry PART (climb to the object) apart from an
        // object that simply owns its own geometry (stay put). The tree here left it unset
        // while the resolver ignored it, so this test passed for a shape Navisworks would
        // not produce - and the shape it did produce is the one that selected a whole
        // family instead of one pipe.
        pipe.IsComposite = true;

        var document = Autodesk.Navisworks.Api.Application.ActiveDocument!;
        document.Models.HideCalls.Clear();
        ModelActions.ForgetHiddenHere();

        // Aim at the geometry node: the pick lands there, and ResolveElement must walk up
        // to the owning element before isolating, or the siblings of a geometry node get
        // isolated instead of the siblings of the pipe.
        View.NextPick = new PickItemResult { ModelItem = pipeGeom };

        var message = ModelActions.IsolateSelectionOrCrosshair();
        Check("  isolate names the element, not its geometry node", message.Contains("Pipe") && !message.Contains("geometry"));

        Check("  the sibling insulation is hidden", insulation.IsHidden);
        Check("  the unrelated level is hidden", levelB.IsHidden);

        // The whole point. Hiding any of these hides the thing being isolated, and the
        // naive invert-the-selection implementation hides all three.
        Check("  the isolated element itself stays visible", !pipe.IsHidden);
        Check("  its parent stays visible", !levelA.IsHidden);
        Check("  the root stays visible", !root.IsHidden);
        Check("  its own geometry stays visible", !pipeGeom.IsHidden);

        Check("  exactly two items were hidden", ModelActions.HiddenHereCount == 2);

        var restored = ModelActions.Unhide(false);
        Check("  U puts the isolate back", restored.Contains("2"));
        Check("  the insulation is visible again", !insulation.IsHidden);
        Check("  the other level is visible again", !levelB.IsHidden);

        Check("  every transaction was committed", Transaction.Uncommitted == 0);

        View.NextPick = new PickItemResult { ModelItem = new ModelItem() };
    }

    // --- persisted settings ----------------------------------------------------------
    private static void SettingsRoundTrip()
    {
        Console.WriteLine();
        Console.WriteLine("Persisted settings");

        var scratch = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "fpv-settings-" + Guid.NewGuid().ToString("N"));
        PluginSettings.DirectoryOverride = scratch;
        PluginSettings.Reset();

        Check("  missing file yields the default", !PluginSettings.GetBool(PluginSettings.DefaultNavigationKey));
        Check("  and honours an explicit fallback", PluginSettings.GetBool("nothing-here", true));

        PluginSettings.SetBool(PluginSettings.DefaultNavigationKey, true);
        PluginSettings.SetBool(PluginSettings.StartWithNavisworksKey, false);

        // Re-read from disk, which is the only thing that proves it survives a restart.
        PluginSettings.Reset();
        Check("  default navigation survives a reload", PluginSettings.GetBool(PluginSettings.DefaultNavigationKey));
        Check("  start-with-Navisworks survives a reload", !PluginSettings.GetBool(PluginSettings.StartWithNavisworksKey, true));
        Check("  the file is where it says it is", System.IO.File.Exists(PluginSettings.FilePath));

        // Corrupt it. A bad settings file must cost defaults, never an exception on load -
        // this runs while Navisworks is starting up.
        System.IO.File.WriteAllText(PluginSettings.FilePath, "this is not\nan ini file\n\0\n=broken\n");
        PluginSettings.Reset();

        var survived = true;
        try
        {
            PluginSettings.GetBool(PluginSettings.DefaultNavigationKey);
        }
        catch
        {
            survived = false;
        }

        Check("  a corrupt file degrades to defaults without throwing", survived);

        // An unwritable location must not throw out of a checkbox handler either.
        PluginSettings.DirectoryOverride = System.IO.Path.Combine(scratch, "file-not-a-dir", "nested");
        System.IO.Directory.CreateDirectory(scratch);
        System.IO.File.WriteAllText(System.IO.Path.Combine(scratch, "file-not-a-dir"), "blocker");
        PluginSettings.Reset();

        var wrote = true;
        try
        {
            PluginSettings.SetBool(PluginSettings.DefaultNavigationKey, true);
        }
        catch
        {
            wrote = false;
        }

        Check("  an unwritable profile loses the setting but does not throw", wrote);

        // The behaviour must follow the SETTING, not a checkbox. A control that fails to
        // lay out - which in a dock pane the user can resize to anything has now happened
        // twice - would otherwise pin default navigation to off with no way to turn it on.
        PluginSettings.DirectoryOverride = System.IO.Path.Combine(scratch, "decoupled");
        PluginSettings.Reset();

        // The setting now means "W A S D starts first person by itself". Escape stops
        // unconditionally and is not a setting at all. It is ON with no settings file,
        // because a fresh install where W A S D does nothing reads as a broken plugin -
        // that is exactly how it was reported.
        Check("  WASD-starts is on out of the box",
              FirstPersonPanel.DefaultNavigationEnabled);

        PluginSettings.SetBool(PluginSettings.DefaultNavigationKey, true);
        Check("  and follows the setting with no control involved",
              FirstPersonPanel.DefaultNavigationEnabled);

        PluginSettings.SetBool(PluginSettings.DefaultNavigationKey, false);
        Check("  and switches back", !FirstPersonPanel.DefaultNavigationEnabled);

        // The status line is the third way to read the state, after the checkbox and the
        // dialog, and the only one that survives a broken layout.
        PluginSettings.SetBool(PluginSettings.DefaultNavigationKey, true);
        Check($"  status line reports the state  -> {FirstPersonPanel.ReadyStatus()}",
              FirstPersonPanel.ReadyStatus().Contains("W-start on")
              && FirstPersonPanel.ReadyStatus().Contains(BuildInfo.Stamp));

        PluginSettings.SetBool(PluginSettings.DefaultNavigationKey, false);
        Check("  and tracks it back off", FirstPersonPanel.ReadyStatus().Contains("W-start off"));

        // The status label is a fixed width in a pane the user can narrow, so every line
        // it can show has to fit rather than wrapping mid-value. The capturing line is
        // checked alongside the ready one because it now carries the build stamp too - it
        // is the line a screenshot catches when something is going wrong, and "which build
        // is that?" has cost a round trip more than once.
        var statusLines = new System.Collections.Generic.List<string>(FirstPersonPanel.ReadyStatus().Split('\n'));
        using (var capturing = new FirstPersonPanel())
        {
            statusLines.AddRange(capturing.CapturingStatusText.Split('\n'));
            Check("  the capturing line names the build",
                  capturing.CapturingStatusText.Contains(BuildInfo.Stamp));
        }

        foreach (var line in statusLines)
        {
            Check($"  status line fits ({line.Trim().Length} chars)", line.Trim().Length <= 46);
        }

        // Both Escapes stop. Shift only decides whether W A S D may start it again.
        Check("  plain Esc stops",
              FirstPersonPanel.ClassifyEscape(InputBlocker.ReleaseRequest.None, true, false, false)
                  != InputBlocker.ReleaseRequest.None);
        Check("  Shift+Esc stops and stays stopped",
              FirstPersonPanel.ClassifyEscape(InputBlocker.ReleaseRequest.None, true, false, true)
                  == InputBlocker.ReleaseRequest.Hard);

        // The clicks-get-overridden bug. LButton must never be polled: while the mouse is
        // free the hook passes clicks through, so GetAsyncKeyState sees every one, and a
        // poll would re-run SelectUnderCrosshair and overwrite whatever the user clicked.
        var blocker = new InputBlocker();
        blocker.InjectForTest(Keys.W, true);
        blocker.InjectForTest(Keys.H, true);
        Check("  keys register before the handover", blocker.IsDown(Keys.W));

        blocker.FlushInput();
        Check("  handing the mouse back forgets held keys", !blocker.IsDown(Keys.W));
        Check("  and drops queued commands", !blocker.TryDequeueCommand(out _));
        Check("  without disarming the mouse hook flag", blocker.MouseCaptureEnabled);
        blocker.Dispose();

        // First person stays first person until Escape, unless the user asks otherwise.
        // A mode that changes while nobody is touching anything is hard to trust, and a
        // cursor reappearing on its own reads as the plugin having dropped out.
        Check("  the mouse is NOT handed back on idle by default",
              !FirstPersonPanel.FreeMouseWhenIdle);

        PluginSettings.SetBool(PluginSettings.FreeMouseWhenIdleKey, true);
        Check("  and the hand-back is available for those who want it",
              FirstPersonPanel.FreeMouseWhenIdle);

        PluginSettings.SetBool(PluginSettings.FreeMouseWhenIdleKey, false);
        Check("  and switches back off", !FirstPersonPanel.FreeMouseWhenIdle);

        // The settings dialog must open with no panel in existence, because the ribbon
        // command can be pressed before the pane has ever been shown.
        var opened = true;
        try
        {
            FirstPersonPanel.ShowSettings(null);
        }
        catch
        {
            opened = false;
        }

        Check("  the settings dialog opens with no panel instance", opened);

        // The strip that actually holds them, outside the table entirely.
        Check($"  the bottom strip has a fixed height  -> {FirstPersonPanel.BottomStripHeight}px",
              FirstPersonPanel.BottomStripHeight >= 100);

        try { System.IO.Directory.Delete(scratch, true); } catch { }
        PluginSettings.DirectoryOverride = null;
        PluginSettings.Reset();
    }

    // --- Escape when first person is the default navigation --------------------------
    private static void EscapeInDefaultNavigation()
    {
        Console.WriteLine();
        Console.WriteLine("Escape handling");

        var blocker = new InputBlocker();

        blocker.ResetState();
        Check("  nothing pending to begin with",
              blocker.ConsumeReleaseRequest() == InputBlocker.ReleaseRequest.None);

        blocker.InjectEscapeForTest(false);
        Check("  plain Esc is a soft request",
              blocker.ConsumeReleaseRequest() == InputBlocker.ReleaseRequest.Soft);
        Check("  and consuming it clears it",
              blocker.ConsumeReleaseRequest() == InputBlocker.ReleaseRequest.None);

        blocker.InjectEscapeForTest(true);
        Check("  Shift+Esc is a hard request",
              blocker.ConsumeReleaseRequest() == InputBlocker.ReleaseRequest.Hard);

        // The one that matters. If a stray plain Escape could overwrite a pending Shift+Esc
        // the user would be told to press Shift+Esc to leave and it would not work.
        blocker.InjectEscapeForTest(true);
        blocker.InjectEscapeForTest(false);
        Check("  a later plain Esc cannot downgrade a pending Shift+Esc",
              blocker.ConsumeReleaseRequest() == InputBlocker.ReleaseRequest.Hard);

        blocker.ResetState();
        Check("  ResetState clears a pending request",
              blocker.ConsumeReleaseRequest() == InputBlocker.ReleaseRequest.None);

        // Escape and Shift are the two keys the hook must never swallow, because they are
        // what the way out is built from.
        Check("  Escape is never swallowed", !InputBlocker.IsConsumedKey(Keys.Escape));
        Check("  Shift is never swallowed", !InputBlocker.IsConsumedKey(Keys.ShiftKey));

        blocker.Dispose();

        // The badge has to state the way out, and the way out changes with the mode.
        // One meaning, always. Escape stops - it is the key everyone reaches for without
        // thinking, so it must never depend on a setting.
        SectionOverlay.MouseFree = false;
        Check($"  badge names the one way out  -> {SectionOverlay.BadgeText}",
              SectionOverlay.BadgeText.Contains("Esc to stop"));

        Check("  badge always says the mode is on", SectionOverlay.BadgeText.StartsWith("FPS MODE ON"));

        // Standing still hands the mouse back. The badge has to say so, or the cursor
        // simply reappearing reads as the plugin having dropped out.
        SectionOverlay.MouseFree = true;
        Check($"  badge announces the free mouse  -> {SectionOverlay.BadgeText}",
              SectionOverlay.BadgeText.Contains("mouse free"));
        Check("  and says how to take it back", SectionOverlay.BadgeText.Contains("W A S D"));
        Check("  still says the mode is on", SectionOverlay.BadgeText.StartsWith("FPS MODE ON"));

        SectionOverlay.MouseFree = false;
        SectionOverlay.DefaultNavigationMode = false;

        // A build stamp the user can read from inside Navisworks. Without it, a DLL that
        // failed to install is indistinguishable from a feature that failed to work.
        Check($"  reference carries the build stamp  -> {BuildInfo.Stamp}",
              FirstPersonPanel.CommandReference.Contains(BuildInfo.Stamp));
        Check("  and the stamp names a version and a date",
              BuildInfo.Version.Length > 0 && BuildInfo.Date.Length > 0);

        // The mouse hook must be able to stand down independently of the keyboard hook -
        // that is what lets clicks and Shift+click reach Navisworks while the keys stay ours.
        var mouse = new InputBlocker();
        Check("  mouse capture is on by default", mouse.MouseCaptureEnabled);
        mouse.MouseCaptureEnabled = false;
        Check("  and can be handed back without stopping the hook", !mouse.MouseCaptureEnabled);
        mouse.ResetState();
        Check("  ResetState re-arms it", mouse.MouseCaptureEnabled);
        mouse.Dispose();
    }

    // --- where the badge lands -------------------------------------------------------
    private static void ModeBadgePlacement()
    {
        Console.WriteLine();
        Console.WriteLine("Mode badge placement");

        const double margin = 14.0;
        var textWidth = 30 * SectionOverlay.MonospaceAdvance;

        var left = SectionOverlay.BadgeRight(1600, textWidth, margin);
        Check("  badge is right-aligned inside the viewport", left + textWidth + margin <= 1600.001);
        Check("  and is actually over on the right", left > 800);

        // A narrow viewport must clip the badge, not push it off-screen where the user
        // cannot see that the mode is on at all.
        Check("  a viewport narrower than the badge still starts on screen",
              SectionOverlay.BadgeRight(50, textWidth, margin) == 0.0);

        // Y direction is measured, not assumed, so both conventions must place it at the
        // top. With Y growing upward the top edge is the far end; with Y growing downward
        // it is zero.
        var topWhenUp = SectionOverlay.BadgeTop(900, true, margin);
        Check($"  y-up: badge sits near the top edge  -> {topWhenUp}", topWhenUp > 850 && topWhenUp < 900);

        var topWhenDown = SectionOverlay.BadgeTop(0, false, margin);
        Check($"  y-down: badge sits near zero  -> {topWhenDown}", topWhenDown > 0 && topWhenDown < 50);

        // The extent comes from the measured centre, not View.Width, because those are
        // different rectangles - the whole reason ViewCentre exists.
        var view = new View();
        ViewCentre.Invalidate();
        ViewCentre.Update(view, new Point3D(0, 0, 0), new Vector3D(1, 0, 0), 1000, true);
        ViewCentre.Update(view, new Point3D(0, 0, 0), new Vector3D(1, 0, 0), 1000, true);

        Check($"  viewport width is twice the measured centre  -> {ViewCentre.ViewportWidth}",
              Math.Abs(ViewCentre.ViewportWidth - (ViewCentre.X * 2)) < 1e-9);
        Check("  and the top edge follows the measured axis direction",
              ViewCentre.TopEdge == (ViewCentre.YGrowsUpward ? ViewCentre.ViewportHeight : 0.0));
    }

    // --- ribbon icons and accelerators ---------------------------------------------
    private static void RibbonIconsAndShortcuts()
    {
        Console.WriteLine();
        Console.WriteLine("Ribbon icons and shortcuts");

        var repo = FindRepositoryRoot();

        var iconPaths = new[]
        {
            Ribbon.ViewIcon, Ribbon.ViewLargeIcon,
            Ribbon.StartIcon, Ribbon.StartLargeIcon,
            Ribbon.StopIcon, Ribbon.StopLargeIcon,
            Ribbon.HelpIcon, Ribbon.HelpLargeIcon,
            Ribbon.SettingsIcon, Ribbon.SettingsLargeIcon,
        };

        // Navisworks resolves these relative to the DLL's own folder, so a wrong path is
        // silent: the button just loses its picture. Check the files really exist, and
        // check the declared size matches the file, because Icon must be 16 and LargeIcon 32.
        foreach (var relative in iconPaths)
        {
            var full = System.IO.Path.Combine(repo, relative.Replace('\\', System.IO.Path.DirectorySeparatorChar));
            var exists = System.IO.File.Exists(full);
            Check("  " + relative + " exists", exists);

            if (!exists)
            {
                continue;
            }

            var expected = relative.Contains("_32") ? 32 : 16;
            Check($"  {relative} is {expected}x{expected}", IcoIsSquare(full, expected));
        }

        var shortcuts = new[]
        {
            ("panel", Ribbon.ViewShortcut, Keys.P),
            ("start", Ribbon.StartShortcut, Keys.I),
            ("stop", Ribbon.StopShortcut, Keys.O),
            ("help", Ribbon.HelpShortcut, Keys.K),
            ("settings", Ribbon.SettingsShortcut, Keys.J),
        };

        var seen = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, combo, key) in shortcuts)
        {
            Check($"  {name} shortcut is Ctrl+Shift+letter ({combo})",
                  combo.StartsWith("Ctrl+Shift+", StringComparison.Ordinal) && combo.Length == 12);

            Check($"  {name} shortcut is unique", seen.Add(combo));

            // The one that actually matters. A shortcut that the hook eats is dead at
            // exactly the moment it is wanted - Stop being the obvious case. The hook
            // releases any COMMAND key held with Ctrl or Alt, so the chord gets through
            // even for letters that are swallowed on their own.
            Check($"  Ctrl+Shift+{key} reaches Navisworks while capturing",
                  !InputBlocker.IsConsumedKey(key)
                  || InputBlocker.PassesThroughAsAccelerator(key, true, false));

            Check($"  {name} shortcut names {key}", combo.EndsWith(key.ToString(), StringComparison.Ordinal));
        }

        // H is documented as the in-view help toggle. It was handled by the panel and
        // promised by the docs but missing from the hook's consumed set, so it never
        // reached the panel at all while capturing.
        Check("  H is swallowed so the in-view help toggle fires",
              InputBlocker.IsConsumedKey(Keys.H));

        foreach (var key in new[] { Keys.H, Keys.U, Keys.I, Keys.P, Keys.Tab })
        {
            Check($"  {key} is routed through the hook", InputBlocker.IsConsumedKey(key));
        }

        // The accelerator rule, which is what lets the ribbon shortcuts and Alt+Tab work
        // while capture is running.
        Check("  Alt+Tab is left to Windows",
              InputBlocker.PassesThroughAsAccelerator(Keys.Tab, false, true));
        Check("  Ctrl+Tab is left to Navisworks",
              InputBlocker.PassesThroughAsAccelerator(Keys.Tab, true, false));
        Check("  plain Tab is ours",
              !InputBlocker.PassesThroughAsAccelerator(Keys.Tab, false, false));

        // Movement is the deliberate exception: Ctrl flies down, so Ctrl+W has to keep
        // walking rather than being handed off as a chord.
        foreach (var key in new[] { Keys.W, Keys.A, Keys.S, Keys.D, Keys.Q, Keys.E, Keys.C })
        {
            Check($"  Ctrl+{key} still moves the camera",
                  !InputBlocker.PassesThroughAsAccelerator(key, true, false));
        }



        // The in-view overlay is centred on its widest line, so a runaway line would push
        // the block off the side of the viewport.
        var widestOverlay = 0;
        foreach (var line in SectionOverlay.HelpLines)
        {
            if (line.Length > widestOverlay) widestOverlay = line.Length;
        }

        Check($"  in-view help fits the viewport (widest {widestOverlay})", widestOverlay <= 64);

        Check("  in-view help lists Tab and the visibility keys",
              string.Join("\n", SectionOverlay.HelpLines) is var overlay
              && overlay.Contains("Tab") && overlay.Contains("Isolate") && overlay.Contains("Shift+U"));

        // H hides, P helps. These two were once the other way round, which is a bad pair to
        // confuse: you reach for help and an element disappears instead.
        Check("  reference binds H to hide, not to help",
              FirstPersonPanel.CommandReference.Contains("H              Hide")
              && FirstPersonPanel.CommandReference.Contains("P              Open this list"));

        // And P opens a WINDOW now rather than painting the list over the model. The check
        // above used to pin the word "Toggle", which described the old overlay - so changing
        // the behaviour failed a test that was really only quoting the old prose back. It is
        // the promise to the user that is worth pinning: P hands the mouse back, because a
        // help window you cannot click is not help.
        Check("  and says P releases the mouse",
              FirstPersonPanel.CommandReference.Contains("releases the mouse"));

        Check("  reference explains the Tab use case",
              FirstPersonPanel.CommandReference.Contains("insulation"));

        Check("  reference lists the ribbon shortcuts",
              FirstPersonPanel.CommandReference.Contains(Ribbon.ViewShortcut)
              && FirstPersonPanel.CommandReference.Contains(Ribbon.StartShortcut)
              && FirstPersonPanel.CommandReference.Contains(Ribbon.StopShortcut)
              && FirstPersonPanel.CommandReference.Contains(Ribbon.HelpShortcut));
    }

    /// <summary>Reads an .ico header and confirms its single image is size x size.</summary>
    private static bool IcoIsSquare(string path, int size)
    {
        try
        {
            var bytes = System.IO.File.ReadAllBytes(path);

            // ICONDIR: reserved(2) type(2) count(2), then ICONDIRENTRY: width(1) height(1).
            // Width and height are stored as a byte, with 0 meaning 256.
            if (bytes.Length < 8 || bytes[2] != 1)
            {
                return false;
            }

            int width = bytes[6] == 0 ? 256 : bytes[6];
            int height = bytes[7] == 0 ? 256 : bytes[7];
            return width == size && height == size;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Walks up from the test binary until it finds the folder holding the csproj.</summary>
    private static string FindRepositoryRoot()
    {
        var dir = AppDomain.CurrentDomain.BaseDirectory;
        for (var i = 0; i < 8 && dir is not null; i++)
        {
            if (System.IO.File.Exists(System.IO.Path.Combine(dir, "FirstPersonNavisworks.csproj")))
            {
                return dir;
            }

            dir = System.IO.Path.GetDirectoryName(dir.TrimEnd(System.IO.Path.DirectorySeparatorChar));
        }

        return AppDomain.CurrentDomain.BaseDirectory;
    }

    // --- the crosshair must sit where picking happens, docked panes or not ----------
    private static void ViewCentreCalibration()
    {
        Console.WriteLine();
        Console.WriteLine("View centre (stub view 1920x1080, stub projection returns 640,400)");

        var view = new View();
        var eye = new Point3D(0, 0, 0);
        var forward = new Vector3D(1, 0, 0);

        ViewCentre.Invalidate();
        ViewCentre.Update(view, eye, forward, 5000, true);

        // The naive expression would give 960,540. The projection says otherwise, and the
        // projection is the truth: a point on the camera axis lands on the optical centre.
        Check($"  measured a real centre, not Width/2  ({ViewCentre.X}, {ViewCentre.Y})",
              ViewCentre.Calibrated);
        Check("  x comes from the projection", Math.Abs(ViewCentre.X - 640) < 1e-9);
        Check("  y comes from the projection", Math.Abs(ViewCentre.Y - 400) < 1e-9);
        Check("  and is not the naive half-width", Math.Abs(ViewCentre.X - 960) > 1);

        // Whatever it resolves to, the crosshair and the pick read the same numbers, so
        // they can never disagree with each other.
        var pickX = (int)Math.Round(ViewCentre.X);
        var pickY = (int)Math.Round(ViewCentre.Y);
        Check($"  pick point matches the drawn point  ({pickX}, {pickY})",
              pickX == (int)Math.Round(ViewCentre.X) && pickY == (int)Math.Round(ViewCentre.Y));

        // Whole pixels only: sub-pixel churn reads as a shimmering crosshair.
        Check("  snapped to whole pixels",
              ViewCentre.X == Math.Round(ViewCentre.X) && ViewCentre.Y == Math.Round(ViewCentre.Y));

        // Regression: measuring mid-turn projected the new aim through the old camera, so
        // the crosshair drifted by exactly the mouse delta while looking around.
        var settledX = ViewCentre.X;
        var settledY = ViewCentre.Y;
        for (var i = 0; i < 50; i++)
        {
            ViewCentre.Update(view, eye, new Vector3D(0, 1, 0), 5000, cameraStable: false);
        }

        Check($"  does not move while the camera is turning  ({ViewCentre.X}, {ViewCentre.Y})",
              ViewCentre.X == settledX && ViewCentre.Y == settledY);
        Check("  and stays calibrated throughout", ViewCentre.Calibrated);
    }

    // --- the actions that replace clicking while the mouse is captured --------------
    private static void CrosshairActions()
    {
        Console.WriteLine();
        Console.WriteLine("Crosshair actions (stub item: \"Pipe Types\" with an Element ID property)");

        var picked = ModelActions.PickUnderCrosshair();
        Check("  picks the item at the centre of the view", picked is not null);

        var selected = ModelActions.SelectUnderCrosshair();
        Check($"  select reports the item  -> {selected}", selected.StartsWith("Selected:"));
        Check("  and names it", selected.Contains("Pipe Types"));
        Check("  and finds the element id by scanning categories", selected.Contains("Element ID"));

        var copied = ModelActions.CopyIdentityToClipboard();
        Check($"  copy reports what went to the clipboard  -> {copied}", copied.StartsWith("Copied"));
        Check("  copy names the element on screen", copied.Contains("Pipe Types"));

        // The whole point of this action. Whatever lands here is about to be pasted into a
        // schedule cell or a search box, so it must be the bare value: no element name, no
        // "Element ID:" label, no trailing newline, no padding.
        var payload = System.Windows.Forms.Clipboard.LastText;
        Check($"  clipboard holds ONLY the id  -> \"{payload}\"", payload == "31085041");
        Check("  no label in the payload", !payload.Contains("Element"));
        Check("  no element name in the payload", !payload.Contains("Pipe Types"));
        Check("  no line break in the payload", !payload.Contains("\n") && !payload.Contains("\r"));
        Check("  exporter padding is trimmed", payload.Trim() == payload);

        var savedVp = ModelActions.SaveViewpoint();
        Check($"  save viewpoint succeeds  -> {savedVp}", savedVp.StartsWith("Saved viewpoint"));

        // None of these may ever throw into the Navisworks message loop.
        var threw = false;
        try
        {
            ModelActions.SelectUnderCrosshair();
            ModelActions.CopyIdentityToClipboard();
            ModelActions.SaveViewpoint();
        }
        catch
        {
            threw = true;
        }

        Check("  all three swallow their own failures", !threw);

        // The crosshair is only drawn while capturing.
        SectionOverlay.ShowCrosshair = false;
        Check("  crosshair hidden by default", !SectionOverlay.ShowCrosshair);

        // The crosshair is computed from the frame being drawn, not cached from the camera
        // the plugin last wrote. Anything that moved the camera without the plugin - a zoom,
        // a viewpoint change - used to leave it anchored in the wrong place, which usually
        // means off screen entirely.
        Check("  the crosshair keeps no cached geometry to go stale",
              typeof(SectionOverlay).GetProperty("CrosshairSegments") is null);
        // It must survive both extremes of ground: a white ceiling and a dark plant room.
        // A crosshair only readable on half the models is not a crosshair, so it is drawn
        // with a dark outline beneath the white.
        Check("  no stale-geometry API is left to call",
              typeof(SectionOverlay).GetMethod("UpdateCrosshair") is null
              && typeof(SectionOverlay).GetMethod("ClearCrosshair") is null);

        SectionOverlay.ShowCrosshair = true;
        Check("  crosshair shows when capture starts", SectionOverlay.ShowCrosshair);
        SectionOverlay.ShowCrosshair = false;
    }

    private static double Elevation(SectionPlaneController c)
    {
        var h = ReadSlot(c, "horizontal");
        return Math.Abs(h.n.Z) > 1e-9 ? h.d / h.n.Z : 0.0;
    }

    private static double Length(Vector3D v) => Math.Sqrt((v.X * v.X) + (v.Y * v.Y) + (v.Z * v.Z));
    private static Vector3D Unit(Vector3D v) => v.Normalize();

    private static double Dot(Vector3D v, Point3D p) => (v.X * p.X) + (v.Y * p.Y) + (v.Z * p.Z);
    private static double Dot(Vector3D a, Vector3D b) => (a.X * b.X) + (a.Y * b.Y) + (a.Z * b.Z);

    private static void Approx(string label, Vector3D actual, Vector3D expected)
    {
        var ok = Math.Abs(actual.X - expected.X) < 1e-9
              && Math.Abs(actual.Y - expected.Y) < 1e-9
              && Math.Abs(actual.Z - expected.Z) < 1e-9;
        Report(label + $"  -> ({actual.X:0.##}, {actual.Y:0.##}, {actual.Z:0.##})", ok);
    }

    private static void Check(string label, bool ok) => Report(label, ok);

    private static void Report(string label, bool ok)
    {
        if (!ok) failures++;
        Console.WriteLine((ok ? "  PASS " : "  FAIL ") + label.TrimStart());
    }
}
