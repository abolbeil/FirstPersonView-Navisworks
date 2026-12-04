using System;
using System.Collections.Generic;
using Autodesk.Navisworks.Api;

namespace Codex.Navisworks.FirstPerson;

/// <summary>
/// Depth cycling under the crosshair: press Tab to step to the element behind the one you
/// are looking at, the way Tab works in Revit. The case this exists for is pipe insulation
/// sitting over a pipe - the insulation is always the thing you hit, and the pipe is always
/// the thing you want.
///
/// WHY THIS IS BUILT THE HARD WAY. Navisworks has no multi-hit pick. Not in the .NET API,
/// not in the COM API - the whole Autodesk.Navisworks.Api assembly was enumerated to check.
/// View.PickItemFromPoint returns exactly one item, the frontmost, and there is no
/// "skip nearest" flag, no hit list, no ray-cast against geometry, and no vertex access to
/// write one with. Autodesk have acknowledged the gap as an open feature request.
///
/// So the list is assembled from two different sources, each covering the other's weakness:
///
///  1. View.PickItemFromPoint - exact, respects real geometry, but returns only the front
///     item. This is always entry zero, because it is the only entry that is certainly
///     right.
///  2. View.PickItemsFromRectangle over a few pixels at the crosshair, with
///     containedOnly:false and asRendered:false. This is documented as a rectangle
///     selection, but in practice it returns everything in the viewing column INCLUDING
///     items hidden behind other geometry - a long-standing complaint from people who
///     wanted a true visible-only marquee, and exactly what is needed here. Those are then
///     ordered by depth using bounding boxes, because the call itself returns no ordering.
///
/// The ordering is therefore approximate: it uses each candidate's bounding box, not its
/// real geometry, so an item whose box the sight line clips but whose geometry it misses
/// can appear in the cycle. That is the right trade - a spurious extra stop on the way to
/// the pipe costs one more Tab press, whereas walking the model tree to be exact costs
/// seconds on a federated model and Autodesk themselves say it does not scale.
/// </summary>
internal static class DepthPick
{
    /// <summary>Half-width, in pixels, of the column sampled at the crosshair.</summary>
    private const int PickRadius = 2;

    /// <summary>
    /// Upper bound on the cycle. A sight line down a long corridor can cross a great many
    /// bounding boxes, and a hundred-stop Tab cycle is not a feature.
    /// </summary>
    private const int MaxCandidates = 16;

    /// <summary>Guards against a pathological return from the rectangle pick.</summary>
    private const int MaxScanned = 400;

    private static readonly List<ModelItem> candidates = new();
    private static int index;
    private static bool valid;

    /// <summary>How many stops the current cycle has.</summary>
    public static int Count => candidates.Count;

    /// <summary>Zero-based position in the current cycle.</summary>
    public static int Index => index;

    /// <summary>
    /// The element the cycle is currently sitting on, or null when no cycle is live.
    ///
    /// This is what makes a left click AFTER a Tab keep the element the Tab found. Without
    /// it the click re-picked from scratch and got the frontmost item back - so the user
    /// would Tab past the insulation onto the pipe, click to confirm it, and watch the
    /// selection jump back to the insulation. Tabbing to something and then losing it to the
    /// very click meant to keep it makes the feature worse than not having it.
    ///
    /// A cycle is only live between a Tab and the next camera write, because Invalidate()
    /// runs whenever the camera moves. So the click keeps the Tab choice for exactly as long
    /// as the crosshair is still pointing where the Tab was made, and no longer.
    /// </summary>
    public static ModelItem? Current =>
        valid && candidates.Count > 0 && index < candidates.Count ? candidates[index] : null;

    /// <summary>
    /// Drops the cached cycle. Called whenever the camera is written, so the first Tab
    /// after any movement re-samples and subsequent Tabs step through that sample. This is
    /// what makes the cycle feel anchored: it belongs to a viewpoint, not to a session.
    /// </summary>
    public static void Invalidate()
    {
        valid = false;
        index = 0;
        candidates.Clear();
    }

    /// <summary>
    /// Steps the cycle and returns the item to select, or null if nothing is under the
    /// crosshair. <paramref name="direction"/> is +1 for Tab and -1 for Shift+Tab.
    /// </summary>
    public static ModelItem? Step(int direction)
    {
        var view = Autodesk.Navisworks.Api.Application.ActiveDocument?.ActiveView;
        if (view is null)
        {
            return null;
        }

        if (!valid)
        {
            Rebuild(view);
            valid = true;
            index = 0;

            // The first Tab after a camera move selects the front item rather than jumping
            // straight past it. Otherwise a single Tab would skip whatever you just aimed
            // at, which reads as the key being off by one.
            return candidates.Count > 0 ? candidates[0] : null;
        }

        if (candidates.Count == 0)
        {
            return null;
        }

        index = ((index + direction) % candidates.Count + candidates.Count) % candidates.Count;
        return candidates[index];
    }

    private static void Rebuild(View view)
    {
        candidates.Clear();

        var x = (int)Math.Round(ViewCentre.X);
        var y = (int)Math.Round(ViewCentre.Y);

        Point3D? reference = null;

        // Entry zero: the exact pick. Real geometry, guaranteed correct, always first.
        try
        {
            var exact = view.PickItemFromPoint(x, y);
            if (exact?.ModelItem is not null)
            {
                reference = exact.Point;
                var resolved = ModelActions.ResolveElement(exact.ModelItem);
                if (!IsHiddenAnywhere(resolved))
                {
                    candidates.Add(resolved);
                }
            }
        }
        catch
        {
            // A failed exact pick just means the cycle starts from the approximate list.
        }

        // Everything else in the column, ordered by how far away it is.
        try
        {
            var column = view.PickItemsFromRectangle(
                x - PickRadius, y - PickRadius,
                (PickRadius * 2) + 1, (PickRadius * 2) + 1,
                false,   // containedOnly: a pipe is not contained by a 5px box
                false);  // asRendered: false is what lets occluded items through

            if (column is null)
            {
                return;
            }

            var document = Autodesk.Navisworks.Api.Application.ActiveDocument;
            if (document is null)
            {
                return;
            }

            var eye = document.CurrentViewpoint.Value.Position;
            var probeFrom = reference ?? eye;
            var scored = new List<KeyValuePair<double, ModelItem>>();
            var scanned = 0;

            foreach (var raw in column)
            {
                if (++scanned > MaxScanned)
                {
                    break;
                }

                var item = ModelActions.ResolveElement(raw);
                if (IsHiddenAnywhere(item) || Contains(candidates, item) || Contains(scored, item))
                {
                    continue;
                }

                scored.Add(new KeyValuePair<double, ModelItem>(DistanceFromEye(item, eye, probeFrom), item));
            }

            scored.Sort(static (a, b) => a.Key.CompareTo(b.Key));

            foreach (var entry in scored)
            {
                if (candidates.Count >= MaxCandidates)
                {
                    break;
                }

                candidates.Add(entry.Value);
            }
        }
        catch
        {
            // Keep whatever the exact pick produced. A broken column pick degrades the
            // feature to "Tab selects the front item", which is still coherent.
        }
    }

    /// <summary>
    /// Distance from the eye to the point on the item's bounding box nearest the place the
    /// sight line actually struck.
    ///
    /// The box CENTRE would be the obvious probe and is wrong: a pipe running away from the
    /// camera has its centre tens of metres downstream, so a near pipe would sort behind a
    /// far one. The closest point to the hit is stable for exactly the geometry this
    /// feature targets - concentric shells like insulation over pipe, where each box
    /// contains or nearly contains the hit and the ordering falls out by shell radius.
    /// </summary>
    private static double DistanceFromEye(ModelItem item, Point3D eye, Point3D probeFrom)
    {
        try
        {
            var box = item.BoundingBox();
            var probe = box.ClosestPoint(probeFrom);
            var dx = probe.X - eye.X;
            var dy = probe.Y - eye.Y;
            var dz = probe.Z - eye.Z;
            return Math.Sqrt((dx * dx) + (dy * dy) + (dz * dz));
        }
        catch
        {
            // Sorts last rather than crashing the cycle.
            return double.MaxValue;
        }
    }

    /// <summary>
    /// True if the item or any ancestor is hidden.
    ///
    /// The ancestor walk is not optional. Navisworks hides a subtree by marking the branch,
    /// so a leaf whose parent is hidden reports IsHidden false while being entirely
    /// invisible. Offering it as a Tab stop would let the user select something they cannot
    /// see - which is precisely the confusion this feature exists to remove.
    /// </summary>
    private static bool IsHiddenAnywhere(ModelItem item)
    {
        try
        {
            foreach (var ancestor in item.AncestorsAndSelf)
            {
                if (ancestor.IsHidden)
                {
                    return true;
                }
            }
        }
        catch
        {
            return false;
        }

        return false;
    }

    private static bool Contains(List<ModelItem> list, ModelItem item)
    {
        foreach (var existing in list)
        {
            if (SameItem(existing, item))
            {
                return true;
            }
        }

        return false;
    }

    private static bool Contains(List<KeyValuePair<double, ModelItem>> list, ModelItem item)
    {
        foreach (var existing in list)
        {
            if (SameItem(existing.Value, item))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Duplicate test for two ModelItem handles.
    ///
    /// Reference equality alone is not enough: these are wrappers over native handles, and
    /// two separate wrappers can describe the same node - which happens routinely here,
    /// because several picked geometry nodes resolve up to one owning element. Equals is
    /// tried first and reference identity is the fallback. A duplicate that slips through
    /// costs one redundant stop in the cycle, never a wrong selection.
    /// </summary>
    private static bool SameItem(ModelItem a, ModelItem b)
    {
        if (ReferenceEquals(a, b))
        {
            return true;
        }

        try
        {
            return a.Equals(b);
        }
        catch
        {
            return false;
        }
    }
}
