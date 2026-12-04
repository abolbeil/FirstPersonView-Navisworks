using System;
using System.Collections.Generic;

namespace Codex.Navisworks.FirstPerson;

/// <summary>
/// Which way the camera is currently pointing.
///
/// WHY THIS EXISTS. Starting first person has to pick up the view you are already looking
/// at. Get it wrong and the model swings the moment you press W - reported as "the plugin
/// starts an arbitrary view which is behind, as if rotated 180, or the view shifts left or
/// right". That is the worst kind of wrong: it destroys the thing the user had lined up,
/// silently, with no error to read.
///
/// It used to read Viewpoint.PivotPoint, which Navisworks 2026 removed outright and which
/// often did not exist even in 2024. Viewpoint.Rotation is in every release and always set.
///
/// THE HARD PART, AND WHY THE FIRST ATTEMPT FAILED. A rotation only means something against
/// the axis it rotates FROM, and Autodesk documents neither that axis nor the row/column
/// order of Matrix3. The first version probed with a known direction and looked for it in
/// the matrix - but it only considered rows and columns as written, not NEGATED ones. A
/// matrix holding the camera's backward vector matched nothing, calibration reported
/// failure, the caller kept whatever yaw and pitch it already had - zero on a fresh session
/// - and the camera snapped to face due east. Exactly the reported symptom, produced by the
/// code that was supposed to prevent it.
///
/// WHAT IT DOES NOW: it does not deduce the convention, it VERIFIES a guess against
/// Navisworks itself. For an orthonormal 3x3 the camera's forward vector is necessarily one
/// of the three rows or three columns, or one of their negations - twelve candidates, one
/// of which is right. For each, it asks Navisworks to aim a throwaway viewpoint along that
/// candidate and compares the matrix that comes back with the one it started from. The
/// candidate that reproduces the current view IS the current view. No convention is
/// assumed, and a wrong answer cannot survive the comparison.
///
/// If no candidate survives - which should not happen, since one of them must be the
/// forward vector - nothing is reported, and the caller refuses to start rather than
/// throwing the camera somewhere the user did not ask for.
/// </summary>
internal static class ViewDirection
{
    /// <summary>Where a direction sits in the matrix: along a row, or down a column.</summary>
    internal enum Layout
    {
        Unknown,
        Row,
        Column,
    }

    /// <summary>One way the forward vector might be stored.</summary>
    internal readonly struct Candidate
    {
        public Candidate(Layout layout, int index, double sign)
        {
            Layout = layout;
            Index = index;
            Sign = sign;
        }

        public Layout Layout { get; }

        public int Index { get; }

        /// <summary>+1 or -1. Its absence is what broke the first version.</summary>
        public double Sign { get; }

        public override string ToString() =>
            (Sign < 0 ? "-" : "+") + Layout.ToString().ToLowerInvariant() + " " +
            Index.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private static Candidate found;
    private static bool calibrated;

    /// <summary>All twelve ways an orthonormal 3x3 can hold a unit vector.</summary>
    internal static IEnumerable<Candidate> AllCandidates()
    {
        foreach (var layout in new[] { Layout.Row, Layout.Column })
        {
            for (var index = 0; index < 3; index++)
            {
                yield return new Candidate(layout, index, 1.0);
                yield return new Candidate(layout, index, -1.0);
            }
        }
    }

    /// <summary>Reads one row or column out of a row-major 3x3, with its sign applied.</summary>
    internal static double[] Extract(double[] matrix, Candidate candidate)
    {
        if (matrix is null || matrix.Length != 9 ||
            candidate.Index < 0 || candidate.Index > 2 || candidate.Layout == Layout.Unknown)
        {
            return null;
        }

        var at = candidate.Index;
        var line = candidate.Layout == Layout.Row
            ? new[] { matrix[at * 3], matrix[(at * 3) + 1], matrix[(at * 3) + 2] }
            : new[] { matrix[at], matrix[at + 3], matrix[at + 6] };

        for (var i = 0; i < 3; i++)
        {
            line[i] *= candidate.Sign;
        }

        return line;
    }

    internal static bool MatricesMatch(double[] a, double[] b, double tolerance)
    {
        if (a is null || b is null || a.Length != 9 || b.Length != 9)
        {
            return false;
        }

        for (var i = 0; i < 9; i++)
        {
            if (Math.Abs(a[i] - b[i]) > tolerance)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Finds the candidate that reproduces the current view, or Unknown.
    ///
    /// <paramref name="rotationFor"/> is "aim a viewpoint along this direction and tell me
    /// the matrix" - Navisworks in the real thing, a synthetic convention in the tests. That
    /// is what makes this verifiable rather than deduced: the answer is checked against the
    /// same machinery that will consume it.
    ///
    /// A candidate that does not reproduce the current matrix is not the forward vector, and
    /// more than one surviving candidate means the evidence cannot tell them apart - both are
    /// reported as failure. Guessing here moves somebody's camera.
    /// </summary>
    internal static Candidate FindForward(
        double[] current,
        Func<double[], double[]> rotationFor,
        out double[] forward,
        double tolerance = 1e-4)
    {
        forward = null;
        var matches = 0;
        var result = new Candidate(Layout.Unknown, -1, 1.0);

        if (current is null || current.Length != 9 || rotationFor is null)
        {
            return result;
        }

        foreach (var candidate in AllCandidates())
        {
            var direction = Extract(current, candidate);
            if (direction is null || Length(direction) < 0.5)
            {
                continue;
            }

            double[] produced;
            try
            {
                produced = rotationFor(direction);
            }
            catch
            {
                continue;
            }

            if (!MatricesMatch(produced, current, tolerance))
            {
                continue;
            }

            // Several candidates can extract the SAME vector - a symmetric matrix, or a
            // degenerate view - and those are not a disagreement, so count distinct answers
            // rather than distinct candidates.
            if (forward is not null && SameDirection(forward, direction, tolerance))
            {
                continue;
            }

            matches++;
            forward = direction;
            result = candidate;
        }

        if (matches != 1)
        {
            forward = null;
            return new Candidate(Layout.Unknown, -1, 1.0);
        }

        return result;
    }

    private static double Length(double[] v) =>
        Math.Sqrt((v[0] * v[0]) + (v[1] * v[1]) + (v[2] * v[2]));

    private static bool SameDirection(double[] a, double[] b, double tolerance)
    {
        for (var i = 0; i < 3; i++)
        {
            if (Math.Abs(a[i] - b[i]) > tolerance)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Yaw and pitch in degrees for a forward vector, in the plugin's own convention: yaw in
    /// the XY plane, pitch away from it. Navisworks models are Z-up.
    /// </summary>
    internal static bool TryAngles(double[] forward, out double yaw, out double pitch)
    {
        yaw = 0.0;
        pitch = 0.0;

        if (forward is null || forward.Length != 3)
        {
            return false;
        }

        var length = Length(forward);
        if (length < 1e-9)
        {
            return false;
        }

        var x = forward[0] / length;
        var y = forward[1] / length;
        var z = forward[2] / length;

        // Straight up or down leaves yaw undefined - X and Y are both zero, and Atan2(0, 0)
        // is 0, which would quietly spin the view to face east. That is the exact swing this
        // whole file exists to prevent, so it is reported as "cannot tell" instead.
        if (Math.Abs(x) < 1e-9 && Math.Abs(y) < 1e-9)
        {
            return false;
        }

        yaw = Math.Atan2(y, x) * 180.0 / Math.PI;
        pitch = Math.Asin(Math.Max(-1.0, Math.Min(1.0, z))) * 180.0 / Math.PI;
        return true;
    }

    /// <summary>Forgets the calibration. Tests, and a document close.</summary>
    internal static void Reset()
    {
        found = new Candidate(Layout.Unknown, -1, 1.0);
        calibrated = false;
    }

    /// <summary>What was settled on, for the diagnostics dump and the status line.</summary>
    internal static string Describe()
    {
        if (!calibrated)
        {
            return "view direction: not read yet";
        }

        return found.Layout == Layout.Unknown
            ? "view direction: COULD NOT BE READ - first person will not start"
            : "view direction: forward is " + found;
    }

    /// <summary>
    /// The camera's current forward vector, or null if it cannot be established.
    ///
    /// Null means the caller must NOT move the camera. Writing a direction that was not read
    /// from the camera is what threw the view 180 degrees.
    /// </summary>
    internal static double[] Current()
    {
        try
        {
            var document = Autodesk.Navisworks.Api.Application.ActiveDocument;
            if (document is null)
            {
                return null;
            }

            var current = LevelledMatrix(document, null);
            if (current is null)
            {
                return null;
            }

            if (calibrated && found.Layout != Layout.Unknown)
            {
                var known = Extract(current, found);

                // Trust but verify, every time and not only once. It costs one extra
                // viewpoint copy and it is the difference between a stale assumption and a
                // fact about the view in front of the user right now.
                if (known is not null &&
                    MatricesMatch(LevelledMatrix(document, known), current, 1e-4))
                {
                    return known;
                }

                calibrated = false;
            }

            found = FindForward(current, direction => LevelledMatrix(document, direction), out var forward);
            calibrated = true;
            return forward;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// The rotation matrix of the current viewpoint, levelled so its up vector is Z - and
    /// optionally aimed along <paramref name="direction"/> first.
    ///
    /// Levelling both sides is what makes the comparison meaningful: aiming a viewpoint says
    /// nothing about its roll, so two viewpoints looking the same way could hold different
    /// matrices. With up pinned to Z on both, matching matrices mean matching views.
    /// </summary>
    private static double[] LevelledMatrix(
        Autodesk.Navisworks.Api.Document document, double[] direction)
    {
        var viewpoint = document.CurrentViewpoint.CreateCopy();
        try
        {
            if (direction is not null)
            {
                viewpoint.AlignDirection(
                    new Autodesk.Navisworks.Api.Vector3D(direction[0], direction[1], direction[2]));
            }

            viewpoint.AlignUp(Autodesk.Navisworks.Api.Vector3D.UnitZ);

            var matrix = new Autodesk.Navisworks.Api.Matrix3(viewpoint.Rotation);
            var values = new double[9];
            for (var row = 0; row < 3; row++)
            {
                for (var column = 0; column < 3; column++)
                {
                    values[(row * 3) + column] = matrix.Get(row, column);
                }
            }

            return values;
        }
        catch
        {
            return null;
        }
        finally
        {
            (viewpoint as IDisposable)?.Dispose();
        }
    }
}
