using System;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Plugins;

namespace Codex.Navisworks.FirstPerson;

/// <summary>
/// A pre-computed slab to draw at a section plane. Built once whenever a plane moves,
/// never per frame, because the render callback runs on the Navisworks UI thread.
/// </summary>
internal readonly struct OverlayQuad
{
    public OverlayQuad(Point3D origin, Vector3D xVector, Vector3D yVector, Vector3D zVector)
    {
        Origin = origin;
        XVector = xVector;
        YVector = yVector;
        ZVector = zVector;
    }

    public Point3D Origin { get; }
    public Vector3D XVector { get; }
    public Vector3D YVector { get; }
    public Vector3D ZVector { get; }
}

/// <summary>
/// Shared state between the controller (which decides where the planes are) and the
/// render plugin (which draws them). Navisworks gives no way to pass data into a
/// RenderPlugin, so a static hand-off is the accepted pattern.
/// </summary>
internal static class SectionOverlay
{
    private static OverlayQuad[] quads = Array.Empty<OverlayQuad>();

    public static bool Visible { get; set; } = true;

    /// <summary>Drawn only while capturing: it marks where the key actions will pick.</summary>
    public static bool ShowCrosshair { get; set; }

    /// <summary>Toggled with P. The command list, drawn in the view rather than the pane.</summary>
    public static bool ShowHelpOverlay { get; set; }

    /// <summary>
    /// Drawn in the top-right corner while capture is running, so there is never any doubt
    /// about which navigation mode the keyboard is in.
    ///
    /// This matters much more once first person is the DEFAULT navigation: Escape no longer
    /// leaves, so the badge is the only thing telling the user why their keys behave
    /// differently, and it carries the way out.
    /// </summary>
    public static bool ShowModeBadge { get; set; }

    /// <summary>True when Escape deselects rather than leaving. Changes the badge text.</summary>
    public static bool DefaultNavigationMode { get; set; }

    /// <summary>True while the user is standing still and the mouse is Navisworks'.</summary>
    public static bool MouseFree { get; set; }

    internal static string BadgeText
    {
        get
        {
            if (MouseFree)
            {
                // Says what changed and how to undo it. Without this the cursor simply
                // reappearing looks like the plugin dropped out.
                return "FPS MODE ON   mouse free - W A S D to walk";
            }

            return "FPS MODE ON   Esc to stop";
        }
    }

    /// <summary>Point size of the overlay text. Consolas is monospace, so its advance
    /// width is a fixed fraction of this - which is what makes centring possible without
    /// a text measuring call.</summary>
    internal const int OverlayFontSize = 13;

    internal const double MonospaceAdvance = OverlayFontSize * 0.55;

    /// <summary>Longest toast that still fits a modest viewport.</summary>
    internal const int MaxToastLength = 88;

    private static readonly System.Diagnostics.Stopwatch toastClock = System.Diagnostics.Stopwatch.StartNew();
    private static string toastText = string.Empty;
    private static long toastExpiresMs;

    /// <summary>
    /// A short confirmation drawn near the crosshair - "Element ID copied", "Viewpoint
    /// saved". The panel's status label is no use here: the user is looking at the model.
    /// </summary>
    public static void Notify(string text)
    {
        toastText = Shorten(text ?? string.Empty, MaxToastLength);
        toastExpiresMs = toastClock.ElapsedMilliseconds + 2500;
        RequestRedraw();
    }

    /// <summary>Trims to fit rather than running off the edge of the viewport.</summary>
    internal static string Shorten(string text, int limit)
    {
        if (text.Length <= limit)
        {
            return text;
        }

        return text.Substring(0, Math.Max(1, limit - 1)) + "\u2026";
    }

    /// <summary>
    /// Left edge for a right-aligned badge of this width inside a viewport of this width.
    ///
    /// Clamped at zero so a badge wider than the viewport starts at the left edge and is
    /// merely cut off, rather than being drawn off-screen entirely where nobody can see
    /// that the mode is on.
    /// </summary>
    internal static double BadgeRight(double viewportWidth, double textWidth, double margin)
    {
        return Math.Max(0.0, viewportWidth - textWidth - margin);
    }

    /// <summary>Baseline for a badge at the top edge, whichever way the Y axis runs.</summary>
    internal static double BadgeTop(double topEdge, bool yGrowsUpward, double margin)
    {
        return yGrowsUpward ? topEdge - margin - OverlayFontSize : topEdge + margin;
    }

    /// <summary>Left edge that puts a monospace string of this length on the centre.</summary>
    internal static double CentredLeft(double centreX, int characters)
    {
        return centreX - (characters * MonospaceAdvance / 2.0);
    }

    public static string ActiveToast =>
        toastClock.ElapsedMilliseconds < toastExpiresMs ? toastText : string.Empty;

    /// <summary>True while a toast is still on screen, so the tick knows to keep redrawing.</summary>
    public static bool ToastPending => toastClock.ElapsedMilliseconds < toastExpiresMs + 200;

    internal static readonly string[] HelpLines =
    {
        "MOVEMENT                    SECTIONING",
        " W A S D    Walk/strafe       F   Horizontal cut at eye",
        " Mouse      Look around       G   Vertical cut on view",
        " Shift      Sprint            PgUp/PgDn  Move plane",
        " E / Space  Fly up            V   Flip side kept",
        " Q/Ctrl/C   Fly down          X   Clear all cuts",
        " Esc        Stop              Right click Deselect",
        "",
        "CROSSHAIR                   VISIBILITY",
        " LMB / R    Select            H   Hide",
        " Tab        Element behind    I   Isolate",
        " Shift+Tab  Step back out     U   Restore what you hid",
        " T          Copy element ID   Shift+U  Unhide everything",
        " B          Save viewpoint    H and I follow the selection",
        " P          Hide this help    when there is one.",
        "",
        "Esc gives the mouse and keyboard back. Or switch on",
        "\"free the mouse when standing still\" in Settings.",
        "",
        "RIBBON, any time:  Ctrl+Shift+P panel   I start   O stop",
        "                   Ctrl+Shift+K help    J settings",
        "",
        "Picking ignores section cuts.",
    };

    /// <summary>0 = invisible, 1 = solid. Navisworks treats this as alpha.</summary>
    public static double Opacity { get; set; } = 0.35;

    public static byte Red { get; private set; } = 0;
    public static byte Green { get; private set; } = 190;
    public static byte Blue { get; private set; } = 255;

    public static void SetColor(byte r, byte g, byte b)
    {
        Red = r;
        Green = g;
        Blue = b;
    }

    /// <summary>
    /// The last overlay draw failure, and how many there have been.
    ///
    /// An overlay that silently stops drawing is indistinguishable from one that was never
    /// written, and that is precisely how the vanishing crosshair stayed unexplained for so
    /// long: the render callback cannot rethrow - an exception per frame would take
    /// Navisworks down - so it swallowed everything, including the reason. Diagnostics
    /// reports this now.
    /// </summary>
    internal static string LastOverlayError { get; private set; } = string.Empty;

    internal static int OverlayErrorCount { get; private set; }

    internal static void RecordOverlayError(Exception ex)
    {
        LastOverlayError = ex.Message;
        OverlayErrorCount++;
    }

    /// <summary>Whole-array swap so the render thread never sees a half-built list.</summary>
    public static void SetQuads(OverlayQuad[] value) => quads = value;

    public static OverlayQuad[] Quads => quads;

    public static void Clear() => quads = Array.Empty<OverlayQuad>();

    public static void RequestRedraw()
    {
        try
        {
            Autodesk.Navisworks.Api.Application.ActiveDocument?.ActiveView?
                .RequestDelayedRedraw(ViewRedrawRequests.All);
        }
        catch
        {
            // Ignored - the next camera move repaints anyway.
        }
    }
}

/// <summary>
/// Draws the translucent slab that marks each active section plane.
///
/// Navisworks does not cap section cuts - BIM geometry is surfaces, not solids - so a cut
/// wall looks hollow. This does not fill the cut; it shows a coloured sheet at the cut
/// position so the plane is readable in the view.
///
/// Notes on the render contract:
///  - Render() is called on the UI thread for every frame that Navisworks decides to draw,
///    so it must stay cheap. All geometry is precomputed by SectionPlaneController.
///  - Never call RequestDelayedRedraw from inside here: it forces a continuous redraw loop
///    and pins the CPU. The controller requests redraws when something actually changes.
/// </summary>
[Plugin("SectionOverlay", "CODEX", DisplayName = "First Person section overlay")]
public sealed class SectionOverlayRenderPlugin : RenderPlugin
{
    public override void Render(View view, Autodesk.Navisworks.Api.Graphics graphics)
    {
        if (!SectionOverlay.Visible)
        {
            return;
        }

        var quads = SectionOverlay.Quads;
        if (quads.Length == 0)
        {
            return;
        }

        try
        {
            var colour = Autodesk.Navisworks.Api.Color.FromByteRGB(
                SectionOverlay.Red, SectionOverlay.Green, SectionOverlay.Blue);

            graphics.Color(colour, SectionOverlay.Opacity);

            foreach (var quad in quads)
            {
                graphics.Cuboid(quad.Origin, quad.XVector, quad.YVector, quad.ZVector, true);
            }
        }
        catch
        {
            // A throw here would fire once per frame. Fail silently rather than spam.
        }
    }

    // The eight endpoints of the four arms, rebuilt only when the centre moves.
    //
    // Point2D is a NativeHandle type: every "new Point2D" allocates a native object, and
    // nothing here disposed them. Three colour passes over four gapped arms is 48 of them
    // per frame, sixty times a second - a quarter of a million native handles a minute,
    // for a cross that does not move. That is what made the crosshair vanish: once the
    // allocations started failing, the exception was swallowed by the catch below and the
    // overlay simply stopped drawing, silently, with no way to tell from inside Navisworks.
    //
    // Cached instead. In the steady state this allocates nothing at all.
    private static Point2D[] crosshairPoints = Array.Empty<Point2D>();
    private static double crosshairCentreX = double.NaN;
    private static double crosshairCentreY = double.NaN;

    /// <summary>How many times the arm geometry has been rebuilt. Test seam.</summary>
    internal static int CrosshairRebuilds { get; private set; }

    internal static void ResetCrosshairCache()
    {
        crosshairPoints = Array.Empty<Point2D>();
        crosshairCentreX = double.NaN;
        crosshairCentreY = double.NaN;
        CrosshairRebuilds = 0;
    }

    // Fonts are native handles too, and the badge draws every single frame while capture is
    // running. Allocated once, reused for the life of the session.
    private static TextFontInfo? toastFont;
    private static TextFontInfo? helpFont;
    private static TextFontInfo? badgeFont;

    private static TextFontInfo Font(ref TextFontInfo? cache, int weight)
    {
        return cache ??= new TextFontInfo("Consolas", SectionOverlay.OverlayFontSize, weight, false, false);
    }

    /// <summary>Rebuilds the arm endpoints, but only when the centre has actually moved.</summary>
    private static void EnsureCrosshairPoints(double cx, double cy)
    {
        if (crosshairPoints.Length == 8
            && Math.Abs(cx - crosshairCentreX) < 0.5
            && Math.Abs(cy - crosshairCentreY) < 0.5)
        {
            return;
        }

        const double gap = 4.0;
        const double arm = 12.0;

        crosshairPoints = new[]
        {
            new Point2D(cx - arm, cy), new Point2D(cx - gap, cy),
            new Point2D(cx + gap, cy), new Point2D(cx + arm, cy),
            new Point2D(cx, cy - arm), new Point2D(cx, cy - gap),
            new Point2D(cx, cy + gap), new Point2D(cx, cy + arm),
        };

        crosshairCentreX = cx;
        crosshairCentreY = cy;
        CrosshairRebuilds++;
    }

    /// <summary>
    /// Draws the crosshair at the centre of the graphics window, from cached geometry.
    ///
    /// Two colour passes, not three: a dark outline first, then the white cross on top, so
    /// it reads against a white ceiling and a dark plant room alike. The earlier version
    /// drew white, then the outline, then white again - one pass more than the result
    /// needs, at a third more allocation per frame.
    /// </summary>
    private static void DrawCrosshair(Autodesk.Navisworks.Api.Graphics graphics, double cx, double cy)
    {
        if (!SectionOverlay.ShowCrosshair)
        {
            return;
        }

        EnsureCrosshairPoints(cx, cy);
        var points = crosshairPoints;
        if (points.Length < 8)
        {
            return;
        }

        // Outline underneath.
        graphics.Color(Autodesk.Navisworks.Api.Color.FromByteRGB(0, 0, 0), 0.6);
        graphics.LineWidth(4);
        for (var i = 0; i + 1 < points.Length; i += 2)
        {
            graphics.Line(points[i], points[i + 1]);
        }

        // White on top.
        graphics.Color(Autodesk.Navisworks.Api.Color.FromByteRGB(255, 255, 255), 1.0);
        graphics.LineWidth(2);
        for (var i = 0; i + 1 < points.Length; i += 2)
        {
            graphics.Line(points[i], points[i + 1]);
        }
    }

    /// <summary>
    /// Draws the toast, the help block and the mode badge. The crosshair is NOT here - it
    /// is world-space geometry in Render, because this 2D space has no documented origin.
    /// </summary>
    public override void OverlayRender(View view, Autodesk.Navisworks.Api.Graphics graphics)
    {
        if (!SectionOverlay.ShowCrosshair && !SectionOverlay.ShowHelpOverlay
            && !SectionOverlay.ShowModeBadge && SectionOverlay.ActiveToast.Length == 0)
        {
            return;
        }

        try
        {
            graphics.BeginWindowContext();

            // The centre of the graphics window, which is the space this context defines -
            // so this is the centre by definition rather than by measurement. View.Width and
            // View.Height are documented as a different rectangle ("renderable width of the
            // view" against "width of window"), which is why using them put the crosshair
            // off-centre with panes docked.
            var width = (double)graphics.WindowWidth;
            var height = (double)graphics.WindowHeight;

            // A zero-sized graphics window happens - during a resize, and on the first frame
            // after a docking change. Half of zero is the top-left corner, which reads as
            // the crosshair having disappeared. Fall back to the view rather than draw in
            // a corner.
            if (width < 2 || height < 2)
            {
                width = view.Width;
                height = view.Height;
            }

            if (width < 2 || height < 2)
            {
                return;
            }

            var cx = width / 2.0;
            var cy = height / 2.0;

            DrawCrosshair(graphics, cx, cy);
            DrawToast(graphics, cx, cy);
            DrawHelp(graphics, cx, cy);
            DrawModeBadge(graphics, width, height);

            graphics.EndWindowContext();
        }
        catch (Exception ex)
        {
            // Still never rethrown - an exception per frame would take Navisworks with it.
            // But it is no longer thrown away either: an overlay that silently stops
            // drawing is indistinguishable from a feature that was never written, and that
            // is exactly how the vanishing crosshair stayed unexplained. Diagnostics shows
            // this.
            SectionOverlay.RecordOverlayError(ex);

            try
            {
                graphics.EndWindowContext();
            }
            catch
            {
                // The context may never have opened.
            }
        }
    }

    private static void DrawToast(Autodesk.Navisworks.Api.Graphics graphics, double cx, double cy)
    {
        var text = SectionOverlay.ActiveToast;
        if (text.Length == 0)
        {
            return;
        }

        // Monospace, so the width is text.Length * a known advance and the string can be
        // centred without a text measuring call - Navisworks' own is unverified.
        var font = Font(ref toastFont, 600);
        graphics.Color(Autodesk.Navisworks.Api.Color.FromByteRGB(255, 255, 255), 1.0);

        graphics.Text2D(font, text, new Point2D(SectionOverlay.CentredLeft(cx, text.Length), cy - 46), 0, 0);
    }

    /// <summary>
    /// The mode badge, in the top-right corner.
    ///
    /// Both the corner and the direction of "up" come from ViewCentre's measurements rather
    /// than from View.Width/Height, which describe a different rectangle - the same reason
    /// the crosshair is measured instead of assumed. The right edge is twice the measured
    /// centre, and which Y is the top was determined by projecting a point above the camera
    /// axis and seeing where it landed.
    /// </summary>
    private static void DrawModeBadge(Autodesk.Navisworks.Api.Graphics graphics, double width, double height)
    {
        if (!SectionOverlay.ShowModeBadge)
        {
            return;
        }

        var text = SectionOverlay.BadgeText;
        var textWidth = text.Length * SectionOverlay.MonospaceAdvance;

        const double margin = 14.0;
        var right = SectionOverlay.BadgeRight(width, textWidth, margin);
        var top = SectionOverlay.BadgeTop(
            ViewCentre.YGrowsUpward ? height : 0.0, ViewCentre.YGrowsUpward, margin);

        var font = Font(ref badgeFont, 700);

        // Amber rather than white: it has to read as a mode indicator at the edge of
        // vision without competing with the crosshair for attention.
        graphics.Color(Autodesk.Navisworks.Api.Color.FromByteRGB(255, 196, 60), 1.0);
        graphics.Text2D(font, text, new Point2D(right, top), 0, 0);
    }

    private static void DrawHelp(Autodesk.Navisworks.Api.Graphics graphics, double cx, double cy)
    {
        if (!SectionOverlay.ShowHelpOverlay)
        {
            return;
        }

        var font = Font(ref helpFont, 400);
        graphics.Color(Autodesk.Navisworks.Api.Color.FromByteRGB(255, 255, 255), 1.0);

        // Centre the block on its widest line, so the columns stay aligned with each
        // other while the whole block sits in the middle of the view.
        var widest = 0;
        foreach (var line in SectionOverlay.HelpLines)
        {
            if (line.Length > widest)
            {
                widest = line.Length;
            }
        }

        var left = SectionOverlay.CentredLeft(cx, widest);
        var top = cy + (SectionOverlay.HelpLines.Length * 8.0);
        for (var i = 0; i < SectionOverlay.HelpLines.Length; i++)
        {
            graphics.Text2D(font, SectionOverlay.HelpLines[i], new Point2D(left, top - (i * 16.0)), 0, 0);
        }
    }
}
