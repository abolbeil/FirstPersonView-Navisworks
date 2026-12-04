using System;
using System.Globalization;
using System.Reflection;
using System.Text;
using Autodesk.Navisworks.Api;
using ComApi = Autodesk.Navisworks.Api.Interop.ComApi;
using ComBridge = Autodesk.Navisworks.Api.ComApi.ComApiBridge;

namespace Codex.Navisworks.FirstPerson;

/// <summary>
/// Quick section planes driven from the first-person camera.
///
/// Plane convention used throughout: a plane is a unit normal n plus a scalar distance d,
/// where d = dot(n, anyPointOnPlane), and the half space that SURVIVES is dot(n, p) &gt;= d.
/// In other words the normal points into the part of the model you keep.
///
/// Two independent slots are used so a horizontal and a vertical cut can coexist:
///   slot 1 = horizontal cut (removes everything above the camera)
///   slot 2 = vertical cut   (removes everything behind the camera)
/// </summary>
internal sealed class SectionPlaneController
{
    private const int HorizontalSlot = 1;
    private const int VerticalSlot = 2;

    private sealed class PlaneSlot
    {
        public bool Active;
        public bool IsHorizontal;
        public Vector3D Normal = Vector3D.Zero;
        public double Distance;
    }

    private readonly PlaneSlot horizontal = new() { IsHorizontal = true };
    private readonly PlaneSlot vertical = new();
    private int activeSlot;

    // Model bounds are expensive to walk on a federated model and never change while a
    // plane is being dragged, so they are cached and only recomputed when the set of
    // loaded models changes.
    private bool boundsKnown;
    private int boundsModelCount = -1;
    private long boundsComputedAtMs;
    private const long BoundsCacheMs = 1000;
    private Point3D boundsMin;
    private Point3D boundsMax;

    // Sectioning on/off is a document-level toggle reached by reflection. Resolving the
    // member and re-invoking it on every frame was pure waste.
    private bool? appliedSectioningEnabled;
    private readonly System.Diagnostics.Stopwatch cacheClock = System.Diagnostics.Stopwatch.StartNew();

    // Reused instead of manufactured per frame. Sliding a plane called Apply 60 times a
    // second, and every call created two COM objects that nothing ever released.
    private ComApi.InwLUnitVec3f? scratchNormal;
    private ComApi.InwLPlane3f? scratchPlane;

    private static Type? reflectedSetType;
    private static MethodInfo? reflectedSetEnabled;
    private static PropertyInfo? reflectedEnabledProperty;

    public string LastError { get; private set; } = string.Empty;

    public bool HasActivePlane => horizontal.Active || vertical.Active;

    /// <summary>Cuts away everything above the camera, leaving a plan-style horizontal slice.</summary>
    public void ToggleHorizontal(Point3D eye)
    {
        LastError = string.Empty;
        appliedSectioningEnabled = null;
        if (horizontal.Active)
        {
            horizontal.Active = false;
            Apply(HorizontalSlot, horizontal);
            if (activeSlot == HorizontalSlot)
            {
                activeSlot = vertical.Active ? VerticalSlot : 0;
            }

            return;
        }

        horizontal.Normal = new Vector3D(0, 0, -1);
        horizontal.Distance = -eye.Z;
        horizontal.Active = true;
        activeSlot = HorizontalSlot;
        Apply(HorizontalSlot, horizontal);
    }

    /// <summary>
    /// Cuts away everything behind the camera using a vertical plane square to the view
    /// direction. Slide it forward with PageUp to eat into the wall you are facing.
    /// </summary>
    public void ToggleVertical(Point3D eye, Vector3D forward)
    {
        LastError = string.Empty;
        appliedSectioningEnabled = null;
        if (vertical.Active)
        {
            vertical.Active = false;
            Apply(VerticalSlot, vertical);
            if (activeSlot == VerticalSlot)
            {
                activeSlot = horizontal.Active ? HorizontalSlot : 0;
            }

            return;
        }

        // Flatten the view direction so the cut stays plumb regardless of pitch.
        var flat = new Vector3D(forward.X, forward.Y, 0);
        if (flat.IsZero)
        {
            LastError = "look somewhere other than straight up or down before cutting a vertical plane";
            return;
        }

        flat = flat.Normalize();
        vertical.Normal = flat;
        vertical.Distance = Dot(flat, eye);
        vertical.Active = true;
        activeSlot = VerticalSlot;
        Apply(VerticalSlot, vertical);
    }

    /// <summary>Slides the most recently placed plane along its own normal.</summary>
    public void Slide(double delta)
    {
        LastError = string.Empty;
        var slot = ResolveActiveSlot();
        if (slot is null)
        {
            return;
        }

        // Slide along the world up axis for the horizontal cut, so PageUp always raises it
        // no matter which way the normal currently points. The vertical cut slides along
        // its own normal, i.e. forward along the view.
        var factor = slot.IsHorizontal ? slot.Normal.Z : 1.0;
        slot.Distance += delta * factor;
        Apply(activeSlot, slot);
    }

    /// <summary>Swaps which side of the most recently placed plane is kept.</summary>
    public void FlipActive()
    {
        LastError = string.Empty;
        var slot = ResolveActiveSlot();
        if (slot is null)
        {
            return;
        }

        slot.Normal = new Vector3D(-slot.Normal.X, -slot.Normal.Y, -slot.Normal.Z);
        slot.Distance = -slot.Distance;
        Apply(activeSlot, slot);
    }

    /// <summary>
    /// Clears every clipping plane in the view, not only the two this controller owns.
    ///
    /// The plugin's slot state and Navisworks' actual planes can drift apart: closing and
    /// reopening the pane builds a fresh controller that believes nothing is active, while
    /// the planes it previously wrote are still enabled in the view. The model stays cut
    /// and X does nothing, because X was only clearing the slots. A user diagnostics dump
    /// showed exactly that - "horizontal active=False" beside an enabled plane at
    /// distance -293.
    ///
    /// X is the panic button for sectioning, so it clears what Navisworks actually has.
    /// </summary>
    public void ClearAll()
    {
        LastError = string.Empty;
        appliedSectioningEnabled = null;
        horizontal.Active = false;
        vertical.Active = false;
        activeSlot = 0;
        Apply(HorizontalSlot, horizontal);
        Apply(VerticalSlot, vertical);
        DisableEveryPlane();
    }

    /// <summary>Number of enabled planes the view has that this controller did not set.</summary>
    public int CountOrphanedPlanes()
    {
        try
        {
            var comState = ComBridge.State;
            if (comState?.CurrentView.ClippingPlanes() is not ComApi.InwClippingPlaneColl2 planes)
            {
                return 0;
            }

            var orphans = 0;
            for (var index = 1; index <= planes.Count; index++)
            {
                var owned = (index == HorizontalSlot && horizontal.Active)
                         || (index == VerticalSlot && vertical.Active);

                if (!owned && planes[index] is ComApi.InwOaClipPlane plane && plane.Enabled)
                {
                    orphans++;
                }
            }

            return orphans;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            return 0;
        }
    }

    private void DisableEveryPlane()
    {
        try
        {
            var comState = ComBridge.State;
            if (comState?.CurrentView.ClippingPlanes() is not ComApi.InwClippingPlaneColl2 planes)
            {
                return;
            }

            // The COM collection is 1-based, like the rest of this API.
            for (var index = 1; index <= planes.Count; index++)
            {
                if (planes[index] is ComApi.InwOaClipPlane plane && plane.Enabled)
                {
                    plane.Enabled = false;
                }
            }

            TrySetSectioningEnabled(false);
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
        }
        finally
        {
            RefreshOverlay();
        }
    }

    public string Describe()
    {
        if (!HasActivePlane)
        {
            return "No section planes. F horizontal, G vertical.";
        }

        var text = new StringBuilder("Section: ");
        if (horizontal.Active)
        {
            var elevation = Math.Abs(horizontal.Normal.Z) > 1e-9
                ? horizontal.Distance / horizontal.Normal.Z
                : 0.0;
            text.Append("horizontal @ ")
                .Append(elevation.ToString("0.##", CultureInfo.CurrentCulture));
        }

        if (horizontal.Active && vertical.Active)
        {
            text.Append(" | ");
        }

        if (vertical.Active)
        {
            text.Append("vertical @ ")
                .Append(vertical.Distance.ToString("0.##", CultureInfo.CurrentCulture));
        }

        text.Append(activeSlot == HorizontalSlot ? "  (PgUp/PgDn moves horizontal)" : "  (PgUp/PgDn moves vertical)");
        return text.ToString();
    }

    /// <summary>
    /// Dumps what Navisworks currently thinks the clip plane set is. If sectioning ever
    /// misbehaves this is the fastest way to see the real schema on a given release.
    /// </summary>
    public string DumpDiagnostics()
    {
        var report = new StringBuilder();
        report.AppendLine("Codex First Person View - section diagnostics");
        report.AppendLine("Plugin state:");
        report.AppendLine("  horizontal active=" + horizontal.Active + " n=" + Format(horizontal.Normal) + " d=" + horizontal.Distance.ToString("R", CultureInfo.InvariantCulture));
        report.AppendLine("  vertical   active=" + vertical.Active + " n=" + Format(vertical.Normal) + " d=" + vertical.Distance.ToString("R", CultureInfo.InvariantCulture));
        report.AppendLine("  activeSlot=" + activeSlot);
        report.AppendLine("  lastError=" + (LastError.Length == 0 ? "(none)" : LastError));
        report.AppendLine();

        try
        {
            var document = Autodesk.Navisworks.Api.Application.ActiveDocument;
            report.AppendLine("  planes enabled in the view but NOT owned by the plugin = "
                              + CountOrphanedPlanes().ToString(System.Globalization.CultureInfo.InvariantCulture)
                              + "   (press X to clear every plane)");
            report.AppendLine();
            report.AppendLine();
            report.AppendLine("Overlay:");
            report.AppendLine("  crosshair shown = " + SectionOverlay.ShowCrosshair);
            report.AppendLine("  badge shown     = " + SectionOverlay.ShowModeBadge);
            report.AppendLine("  draw failures   = "
                              + SectionOverlay.OverlayErrorCount.ToString(System.Globalization.CultureInfo.InvariantCulture)
                              + (SectionOverlay.LastOverlayError.Length == 0
                                  ? string.Empty
                                  : "   last: " + SectionOverlay.LastOverlayError));
            report.AppendLine();
            report.AppendLine("View.GetClippingPlanes():");
            report.AppendLine(document?.ActiveView?.GetClippingPlanes() ?? "(no active view)");
        }
        catch (Exception ex)
        {
            report.AppendLine("View.GetClippingPlanes() threw: " + ex.Message);
        }

        return report.ToString();
    }

    private PlaneSlot? ResolveActiveSlot()
    {
        if (activeSlot == HorizontalSlot && horizontal.Active) return horizontal;
        if (activeSlot == VerticalSlot && vertical.Active) return vertical;
        if (horizontal.Active) { activeSlot = HorizontalSlot; return horizontal; }
        if (vertical.Active) { activeSlot = VerticalSlot; return vertical; }
        return null;
    }

    private void Apply(int slot, PlaneSlot state)
    {
        try
        {
            var comState = ComBridge.State;
            if (comState is null)
            {
                LastError = "COM API unavailable";
                return;
            }

            var planes = comState.CurrentView.ClippingPlanes();
            EnsureSlotExists(planes, slot);

            var clipPlane = (ComApi.InwOaClipPlane)planes[slot];

            if (state.Active)
            {
                scratchNormal ??= (ComApi.InwLUnitVec3f)comState.ObjectFactory(
                    ComApi.nwEObjectType.eObjectType_nwLUnitVec3f, null, null);
                scratchNormal.SetValue(state.Normal.X, state.Normal.Y, state.Normal.Z);

                scratchPlane ??= (ComApi.InwLPlane3f)comState.ObjectFactory(
                    ComApi.nwEObjectType.eObjectType_nwLPlane3f, null, null);
                scratchPlane.SetValue(scratchNormal, state.Distance);

                clipPlane.Plane = scratchPlane;
                clipPlane.Enabled = true;
            }
            else
            {
                clipPlane.Enabled = false;
            }

            TrySetSectioningEnabled(HasActivePlane);
            LastError = string.Empty;
        }
        catch (Exception ex)
        {
            // Drop the cached COM objects: if the document changed underneath us they are
            // stale, and the next call should manufacture fresh ones.
            scratchNormal = null;
            scratchPlane = null;
            LastError = ex.Message;
        }
        finally
        {
            // Rebuild the visual slab even if the COM write failed, so the overlay always
            // reflects what the plugin believes the plane state is.
            RefreshOverlay();
            RequestRedraw();
        }
    }

    /// <summary>
    /// Recomputes the translucent slab drawn at each active plane. Done here, on change,
    /// rather than in the render callback, which runs on the UI thread every frame.
    /// </summary>
    private void RefreshOverlay()
    {
        try
        {
            if (!HasActivePlane || !TryGetModelBounds(out var min, out var max))
            {
                SectionOverlay.Clear();
                return;
            }

            var count = (horizontal.Active ? 1 : 0) + (vertical.Active ? 1 : 0);
            var built = new OverlayQuad[count];
            var index = 0;

            if (horizontal.Active)
            {
                built[index++] = BuildQuad(horizontal, min, max);
            }

            if (vertical.Active)
            {
                built[index] = BuildQuad(vertical, min, max);
            }

            SectionOverlay.SetQuads(built);
        }
        catch
        {
            SectionOverlay.Clear();
        }
    }

    /// <summary>
    /// Builds a thin slab lying on the plane and large enough to span the model.
    ///
    /// A slab rather than a zero-thickness quad for two reasons: Cuboid is the drawing
    /// primitive whose signature is confirmed, and a quad exactly coincident with the cut
    /// would z-fight with the sliced geometry. The slab sits just inside the half-space
    /// that survives the cut, so it is never clipped away.
    /// </summary>
    private static OverlayQuad BuildQuad(PlaneSlot slot, Point3D min, Point3D max)
    {
        var n = slot.Normal;

        var centre = new Point3D(
            (min.X + max.X) * 0.5,
            (min.Y + max.Y) * 0.5,
            (min.Z + max.Z) * 0.5);

        var span = new Vector3D(max.X - min.X, max.Y - min.Y, max.Z - min.Z);
        var diagonal = Math.Sqrt((span.X * span.X) + (span.Y * span.Y) + (span.Z * span.Z));
        if (diagonal <= 0)
        {
            diagonal = 1.0;
        }

        // Drop the model centre onto the plane so the slab is centred on the cross-section.
        var onPlane = centre + (n * (slot.Distance - Dot(n, centre)));

        // Any two in-plane axes will do; pick a helper that is not parallel to the normal.
        var helper = Math.Abs(n.Z) < 0.9 ? Vector3D.UnitZ : new Vector3D(1, 0, 0);
        var u = n.Cross(helper).Normalize();
        var v = n.Cross(u).Normalize();

        // Deliberately very thin. This slab exists only to show WHERE the cut is; any
        // visible depth to it reads as a wall the user has to look past, and at a shallow
        // viewing angle a thick slab hides the very geometry the cut was made to reveal.
        var thickness = diagonal * 6e-5;
        var lift = diagonal * 1e-4;

        // Cuboid takes a CORNER plus three edge vectors, so step back by half a span.
        var origin = onPlane
            + (u * (-diagonal * 0.5))
            + (v * (-diagonal * 0.5))
            + (n * lift);

        return new OverlayQuad(origin, u * diagonal, v * diagonal, n * thickness);
    }

    private bool TryGetModelBounds(out Point3D min, out Point3D max)
    {
        min = boundsMin;
        max = boundsMax;

        var document = Autodesk.Navisworks.Api.Application.ActiveDocument;
        if (document is null)
        {
            return false;
        }

        var modelCount = document.Models.Count;
        var nowMs = cacheClock.ElapsedMilliseconds;
        if (boundsKnown && modelCount == boundsModelCount && nowMs - boundsComputedAtMs < BoundsCacheMs)
        {
            return true;
        }

        double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;
        var found = false;

        for (var i = 0; i < document.Models.Count; i++)
        {
            var box = document.Models[i].RootItem.BoundingBox();
            minX = Math.Min(minX, box.Min.X);
            minY = Math.Min(minY, box.Min.Y);
            minZ = Math.Min(minZ, box.Min.Z);
            maxX = Math.Max(maxX, box.Max.X);
            maxY = Math.Max(maxY, box.Max.Y);
            maxZ = Math.Max(maxZ, box.Max.Z);
            found = true;
        }

        if (!found)
        {
            return false;
        }

        boundsMin = new Point3D(minX, minY, minZ);
        boundsMax = new Point3D(maxX, maxY, maxZ);
        boundsModelCount = modelCount;
        boundsComputedAtMs = nowMs;
        boundsKnown = true;

        min = boundsMin;
        max = boundsMax;
        return true;
    }

    private static void EnsureSlotExists(object planes, int slot)
    {
        // Navisworks creates clip plane objects lazily, so a slot may not exist yet on a
        // model that has never been sectioned.
        if (planes is not ComApi.InwClippingPlaneColl2 collection)
        {
            return;
        }

        // Bounded: if CreatePlane ever fails to grow the collection this must not spin
        // forever, because it runs on the Navisworks UI thread.
        for (var attempt = 0; attempt < 8 && collection.Count < slot; attempt++)
        {
            collection.CreatePlane(collection.Count + 1);
        }
    }

    /// <summary>
    /// Turns the clip plane SET on or off. The member that does this was renamed between
    /// releases (LcOaClipPlaneSet.SetEnabled in 2022-2025, ClipPlaneSet.Enabled in 2026+),
    /// and neither is in the public reference, so this is reflection and strictly best
    /// effort. Individual plane Enabled flags are set regardless of whether this succeeds.
    /// </summary>
    private void TrySetSectioningEnabled(bool enabled)
    {
        if (appliedSectioningEnabled == enabled)
        {
            return;
        }

        try
        {
            var document = Autodesk.Navisworks.Api.Application.ActiveDocument;
            var viewpoint = document?.CurrentViewpoint?.Value;
            if (viewpoint is null)
            {
                return;
            }

            const BindingFlags Lookup = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

            object? planeSet = null;
            foreach (var memberName in new[] { "InternalClipPlanes", "ClipPlanes" })
            {
                planeSet = viewpoint.GetType().GetProperty(memberName, Lookup)?.GetValue(viewpoint);
                if (planeSet is not null)
                {
                    break;
                }
            }

            if (planeSet is null)
            {
                return;
            }

            var setType = planeSet.GetType();

            // Resolve once per type. The member was renamed between releases
            // (LcOaClipPlaneSet.SetEnabled in 2022-2025, ClipPlaneSet.Enabled in 2026+).
            if (!ReferenceEquals(reflectedSetType, setType))
            {
                reflectedSetType = setType;
                reflectedSetEnabled = setType.GetMethod("SetEnabled", Lookup, null, new[] { typeof(bool) }, null);
                reflectedEnabledProperty = reflectedSetEnabled is null ? setType.GetProperty("Enabled", Lookup) : null;
            }

            if (reflectedSetEnabled is not null)
            {
                reflectedSetEnabled.Invoke(planeSet, new object[] { enabled });
                appliedSectioningEnabled = enabled;
                return;
            }

            if (reflectedEnabledProperty is not null && reflectedEnabledProperty.CanWrite)
            {
                reflectedEnabledProperty.SetValue(planeSet, enabled);
                appliedSectioningEnabled = enabled;
            }
        }
        catch
        {
            // Best effort only - never let this break navigation.
        }
    }

    private static void RequestRedraw()
    {
        try
        {
            Autodesk.Navisworks.Api.Application.ActiveDocument?.ActiveView?
                .RequestDelayedRedraw(ViewRedrawRequests.All);
        }
        catch
        {
            // Ignored - the next camera update repaints anyway.
        }
    }

    private static double Dot(Vector3D vector, Point3D point)
    {
        return (vector.X * point.X) + (vector.Y * point.Y) + (vector.Z * point.Z);
    }

    private static string Format(Vector3D vector)
    {
        return string.Format(
            CultureInfo.InvariantCulture,
            "({0:R}, {1:R}, {2:R})",
            vector.X,
            vector.Y,
            vector.Z);
    }
}
