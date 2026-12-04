using System;
using System.Collections.Generic;
using System.Windows.Forms;

namespace Codex.Navisworks.FirstPerson;

/// <summary>Everything the user can press, named by what it does rather than by its key.</summary>
internal enum BindableAction
{
    Forward,
    Back,
    Left,
    Right,
    FlyUp,
    FlyDown,
    SectionUp,
    SectionDown,
    CutHorizontal,
    CutVertical,
    FlipPlane,
    ClearCuts,
    Select,
    CopyId,
    SaveViewpoint,
    Hide,
    Isolate,
    Unhide,
    Help,
    DepthCycle,
}

/// <summary>
/// The plugin's keyboard map, as data rather than constants.
///
/// It became data so that a key colliding with Navisworks can be moved. Navisworks' own
/// bindings cannot be changed from here - they live in a file that needs administrator
/// rights and that Autodesk say they do not support editing - so when the two collide, the
/// one that can move is ours.
///
/// Bindings persist alongside the other settings. An unset action falls back to its default,
/// so a settings file written by an older build still works and a new action needs no
/// migration.
/// </summary>
internal static class KeyBindings
{
    private const string Prefix = "bind.";

    /// <summary>What each action does, for the remapping dialog and the conflict report.</summary>
    internal static readonly (BindableAction Action, Keys Default, string Description)[] Catalogue =
    {
        (BindableAction.Forward, Keys.W, "Walk forward"),
        (BindableAction.Back, Keys.S, "Walk back"),
        (BindableAction.Left, Keys.A, "Strafe left"),
        (BindableAction.Right, Keys.D, "Strafe right"),
        (BindableAction.FlyUp, Keys.E, "Fly up"),
        (BindableAction.FlyDown, Keys.Q, "Fly down"),
        (BindableAction.SectionUp, Keys.PageUp, "Move section plane up"),
        (BindableAction.SectionDown, Keys.PageDown, "Move section plane down"),
        (BindableAction.CutHorizontal, Keys.F, "Horizontal cut at eye level"),
        (BindableAction.CutVertical, Keys.G, "Vertical cut along the view"),
        (BindableAction.FlipPlane, Keys.V, "Flip which side is kept"),
        (BindableAction.ClearCuts, Keys.X, "Clear all cuts"),
        (BindableAction.Select, Keys.R, "Select under the crosshair"),
        (BindableAction.CopyId, Keys.T, "Copy the element id"),
        (BindableAction.SaveViewpoint, Keys.B, "Save a viewpoint"),
        (BindableAction.Hide, Keys.H, "Hide"),
        (BindableAction.Isolate, Keys.I, "Isolate"),
        (BindableAction.Unhide, Keys.U, "Restore hidden"),
        (BindableAction.Help, Keys.P, "Toggle the in-view help"),
        (BindableAction.DepthCycle, Keys.Tab, "Select the element behind"),
    };

    /// <summary>
    /// Keys auto-assign is allowed to move an action to.
    ///
    /// Deliberately letters Navisworks leaves alone, plus the bracket and punctuation keys.
    /// Ordered so the most natural replacements are tried first. Escape, Shift, Ctrl and Alt
    /// are absent on purpose: Escape is the way out and the modifiers are how the ribbon
    /// accelerators survive capture.
    /// </summary>
    private static readonly Keys[] AutoAssignCandidates =
    {
        Keys.J, Keys.K, Keys.L, Keys.M, Keys.N, Keys.O, Keys.Y, Keys.Z,
        Keys.OemOpenBrackets, Keys.OemCloseBrackets,
        Keys.Oemcomma, Keys.OemPeriod, Keys.OemMinus, Keys.Oemplus,
        Keys.D1, Keys.D2, Keys.D3, Keys.D4, Keys.D5,
    };

    /// <summary>Actions read as "is it held right now" every frame.</summary>
    internal static readonly BindableAction[] MovementActions =
    {
        BindableAction.Forward, BindableAction.Back, BindableAction.Left, BindableAction.Right,
        BindableAction.FlyUp, BindableAction.FlyDown,
        BindableAction.SectionUp, BindableAction.SectionDown,
    };

    /// <summary>Actions that fire once on the press.</summary>
    internal static readonly BindableAction[] CommandActions =
    {
        BindableAction.CutHorizontal, BindableAction.CutVertical, BindableAction.FlipPlane,
        BindableAction.ClearCuts, BindableAction.Select, BindableAction.CopyId,
        BindableAction.SaveViewpoint, BindableAction.Hide, BindableAction.Isolate,
        BindableAction.Unhide, BindableAction.Help, BindableAction.DepthCycle,
    };

    public static Keys[] BoundMovementKeys() => Map(MovementActions);

    public static Keys[] BoundCommandKeys() => Map(CommandActions);

    private static Keys[] Map(BindableAction[] actions)
    {
        var result = new Keys[actions.Length];
        for (var i = 0; i < actions.Length; i++)
        {
            result[i] = Get(actions[i]);
        }

        return result;
    }

    public static Keys Get(BindableAction action)
    {
        var stored = PluginSettings.GetString(Prefix + action);
        if (stored.Length > 0 && Enum.TryParse<Keys>(stored, ignoreCase: true, out var parsed) && parsed != Keys.None)
        {
            return parsed;
        }

        return DefaultFor(action);
    }

    public static void Set(BindableAction action, Keys key) =>
        PluginSettings.SetString(Prefix + action, key.ToString());

    public static void ResetDefaults()
    {
        foreach (var entry in Catalogue)
        {
            PluginSettings.Remove(Prefix + entry.Action);
        }
    }

    public static Keys DefaultFor(BindableAction action)
    {
        foreach (var entry in Catalogue)
        {
            if (entry.Action == action)
            {
                return entry.Default;
            }
        }

        return Keys.None;
    }

    public static string DescriptionFor(BindableAction action)
    {
        foreach (var entry in Catalogue)
        {
            if (entry.Action == action)
            {
                return entry.Description;
            }
        }

        return action.ToString();
    }

    /// <summary>The action a key currently performs, or null.</summary>
    public static BindableAction? ActionFor(Keys key)
    {
        foreach (var entry in Catalogue)
        {
            if (Get(entry.Action) == key)
            {
                return entry.Action;
            }
        }

        return null;
    }

    /// <summary>Every key currently bound, in catalogue order.</summary>
    public static Keys[] AllBound()
    {
        var result = new Keys[Catalogue.Length];
        for (var i = 0; i < Catalogue.Length; i++)
        {
            result[i] = Get(Catalogue[i].Action);
        }

        return result;
    }

    /// <summary>
    /// Moves every action whose key Navisworks already claims onto a free one.
    ///
    /// Returns what changed, so the user is told rather than having their keyboard silently
    /// rearranged. An action with no free candidate is left where it is: a binding the user
    /// knows about and can work around beats one that has vanished somewhere unpredictable.
    /// </summary>
    public static List<(BindableAction Action, Keys From, Keys To)> AutoAssign(
        Func<Keys, bool> isTakenByNavisworks)
    {
        var changes = new List<(BindableAction, Keys, Keys)>();
        var used = new HashSet<Keys>(AllBound());

        foreach (var entry in Catalogue)
        {
            var current = Get(entry.Action);
            if (!isTakenByNavisworks(current))
            {
                continue;
            }

            foreach (var candidate in AutoAssignCandidates)
            {
                if (used.Contains(candidate) || isTakenByNavisworks(candidate))
                {
                    continue;
                }

                used.Remove(current);
                used.Add(candidate);
                Set(entry.Action, candidate);
                changes.Add((entry.Action, current, candidate));
                break;
            }
        }

        return changes;
    }

    /// <summary>Actions sharing a key with another action - always a bug, never intended.</summary>
    public static List<(BindableAction A, BindableAction B, Keys Key)> InternalClashes()
    {
        var clashes = new List<(BindableAction, BindableAction, Keys)>();

        for (var i = 0; i < Catalogue.Length; i++)
        {
            for (var j = i + 1; j < Catalogue.Length; j++)
            {
                var first = Get(Catalogue[i].Action);
                if (first != Keys.None && first == Get(Catalogue[j].Action))
                {
                    clashes.Add((Catalogue[i].Action, Catalogue[j].Action, first));
                }
            }
        }

        return clashes;
    }
}
