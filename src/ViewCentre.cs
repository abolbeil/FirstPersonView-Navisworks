using System;
using System.Globalization;
using System.Reflection;
using Autodesk.Navisworks.Api;

namespace Codex.Navisworks.FirstPerson;

/// <summary>
/// Works out where the optical centre of the 3D view actually is, in the coordinate space
/// that overlay drawing and picking share.
///
/// Why this is not simply (Width/2, Height/2): with panes docked, that expression lands
/// off-centre - observed roughly half a docked pane's width out. The overlay coordinate
/// space and View.Width/Height evidently do not describe the same rectangle.
///
/// So instead of assuming, measure. Any point lying on the camera axis projects exactly to
/// the optical centre, whatever the space is. Projecting one and reading back its screen
/// position gives the true centre with no assumptions about docking, DPI or origin corner.
///
/// View.ProjectPoint is reached by reflection on purpose: its overload set is not
/// documented, and a wrong signature would be a compile error rather than a graceful
/// fallback. If it cannot be resolved, the old expression is used - and because the
/// crosshair and the pick both read from here, they agree either way.
/// </summary>
internal static class ViewCentre
{
    public static double X { get; private set; }

    public static double Y { get; private set; }

    /// <summary>True when the centre came from a real projection rather than the fallback.</summary>
    public static bool Calibrated { get; private set; }

    /// <summary>
    /// True when the overlay's Y axis grows upward, as OpenGL-style spaces do.
    ///
    /// This is MEASURED, not assumed, and the reason is that the alternative is a coin
    /// flip that puts a corner badge in the wrong corner. Nothing in the Navisworks
    /// documentation states which way the overlay space runs, and it demonstrably is not
    /// the same rectangle as View.Width/Height - that is the whole reason this class
    /// exists. So a second point is projected, offset along the camera's up vector, and
    /// the sign of the difference from the centre says which way is up.
    /// </summary>
    public static bool YGrowsUpward { get; private set; } = true;

    /// <summary>Width of the viewport in overlay coordinates.</summary>
    /// <remarks>
    /// Derived as twice the measured optical centre rather than read from View.Width. The
    /// centre is by definition the middle of the viewport, so if it sits at cx then the
    /// viewport spans 0..2cx in whatever space the overlay actually uses - which is the
    /// only self-consistent extent available, given View.Width describes a different
    /// rectangle.
    /// </remarks>
    public static double ViewportWidth => X * 2.0;

    /// <summary>Height of the viewport in overlay coordinates. See ViewportWidth.</summary>
    public static double ViewportHeight => Y * 2.0;

    /// <summary>The Y coordinate of the top edge, whichever way the axis runs.</summary>
    public static double TopEdge => YGrowsUpward ? ViewportHeight : 0.0;

    private static MethodInfo? projectMethod;
    private static int projectParameterCount;
    private static PropertyInfo? xProperty;
    private static PropertyInfo? yProperty;
    private static bool resolveAttempted;

    // The optical centre only moves when the viewport does, so it is measured on a size
    // change and otherwise only while the camera is still. Re-measuring mid-turn was what
    // made the crosshair drift: the projection lags the camera write by a frame, and the
    // error is precisely the current mouse delta.
    private static readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
    private static int lastWidth = -1;
    private static int lastHeight = -1;
    private static long lastMeasuredMs = long.MinValue;
    private static bool measuredOnce;

    private const long ReMeasureIntervalMs = 500;

    /// <summary>
    /// Measures where the view's optical centre is.
    ///
    /// Call this AFTER the camera has been written, never before: the projection reads the
    /// view's current camera, so projecting the new forward vector through the old camera
    /// puts the crosshair one frame behind and it visibly wobbles while turning.
    /// </summary>
    /// <param name="cameraStable">
    /// False while the user is turning. A measurement taken mid-turn is the one that
    /// wobbles, so it is skipped unless the viewport itself has changed size.
    /// </param>
    public static void Update(View view, Point3D eye, Vector3D forward, double focalDistance, bool cameraStable)
    {
        var sizeChanged = view.Width != lastWidth || view.Height != lastHeight;

        if (!measuredOnce || sizeChanged)
        {
            // Fall back until the first real measurement lands.
            X = view.Width / 2.0;
            Y = view.Height / 2.0;
            Calibrated = false;
            lastWidth = view.Width;
            lastHeight = view.Height;
        }
        else if (!cameraStable || clock.ElapsedMilliseconds - lastMeasuredMs < ReMeasureIntervalMs)
        {
            return;
        }

        try
        {
            Resolve(view);
            if (projectMethod is null || xProperty is null || yProperty is null)
            {
                return;
            }

            // Any positive distance along the axis projects to the same screen point.
            // Use the focal distance so the point is comfortably inside the frustum.
            var distance = focalDistance > 1e-6 ? focalDistance : 1000.0;
            var target = eye + (forward * distance);

            var result = projectParameterCount switch
            {
                1 => projectMethod.Invoke(view, new object[] { target }),
                3 => projectMethod.Invoke(view, new object[] { target, true, true }),
                _ => null,
            };

            if (result is null)
            {
                return;
            }

            var px = xProperty.GetValue(result);
            var py = yProperty.GetValue(result);
            if (px is null || py is null)
            {
                return;
            }

            var cx = Convert.ToDouble(px, CultureInfo.InvariantCulture);
            var cy = Convert.ToDouble(py, CultureInfo.InvariantCulture);

            // Reject nonsense rather than putting the crosshair somewhere absurd.
            if (double.IsNaN(cx) || double.IsNaN(cy) ||
                cx < 0 || cy < 0 || cx > view.Width * 4 || cy > view.Height * 4)
            {
                return;
            }

            // Whole pixels: sub-pixel churn reads as a shimmering crosshair, and picking
            // takes an integer anyway.
            X = Math.Round(cx);
            Y = Math.Round(cy);
            Calibrated = true;
            MeasureAxisDirection(view, target, distance);
            measuredOnce = true;
            lastMeasuredMs = clock.ElapsedMilliseconds;
        }
        catch
        {
            // Keep the fallback values already assigned above.
        }
    }

    /// <summary>
    /// Works out which way the overlay's Y axis runs, by projecting a point that is
    /// unambiguously above the camera axis and seeing which side of the centre it lands.
    ///
    /// Failure is silent and leaves the previous answer standing: a badge in the wrong
    /// corner is a cosmetic complaint, whereas a throw from inside the movement tick is
    /// not.
    /// </summary>
    private static void MeasureAxisDirection(View view, Point3D target, double distance)
    {
        try
        {
            if (projectMethod is null || yProperty is null)
            {
                return;
            }

            // A point a good fraction of the way up the frustum: far enough that the
            // projected difference dwarfs any rounding, close enough to stay in view.
            var above = new Point3D(
                target.X,
                target.Y,
                target.Z + (Math.Abs(distance) * 0.25));

            var result = projectParameterCount switch
            {
                1 => projectMethod.Invoke(view, new object[] { above }),
                3 => projectMethod.Invoke(view, new object[] { above, true, true }),
                _ => null,
            };

            if (result is null)
            {
                return;
            }

            var raw = yProperty.GetValue(result);
            if (raw is null)
            {
                return;
            }

            var y = Convert.ToDouble(raw, CultureInfo.InvariantCulture);
            if (double.IsNaN(y) || Math.Abs(y - Y) < 1.0)
            {
                // Too small a difference to trust - the camera may be looking straight up,
                // in which case "above" projects onto the centre and tells us nothing.
                return;
            }

            YGrowsUpward = y > Y;
        }
        catch
        {
            // Keep whatever was measured last.
        }
    }

    /// <summary>Forces a fresh measurement, e.g. when capture starts.</summary>
    public static void Invalidate()
    {
        measuredOnce = false;
        lastWidth = -1;
        lastHeight = -1;
    }

    private static void Resolve(View view)
    {
        if (resolveAttempted)
        {
            return;
        }

        resolveAttempted = true;

        foreach (var candidate in view.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!string.Equals(candidate.Name, "ProjectPoint", StringComparison.Ordinal))
            {
                continue;
            }

            var parameters = candidate.GetParameters();
            if (parameters.Length is not (1 or 3) || parameters[0].ParameterType != typeof(Point3D))
            {
                continue;
            }

            // Prefer the simplest overload available.
            if (projectMethod is null || parameters.Length < projectParameterCount)
            {
                projectMethod = candidate;
                projectParameterCount = parameters.Length;
            }
        }

        if (projectMethod is null)
        {
            return;
        }

        var resultType = projectMethod.ReturnType;
        xProperty = resultType.GetProperty("X", BindingFlags.Public | BindingFlags.Instance);
        yProperty = resultType.GetProperty("Y", BindingFlags.Public | BindingFlags.Instance);
    }
}
