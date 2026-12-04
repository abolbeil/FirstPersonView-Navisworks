using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Forms;
using Keys = System.Windows.Forms.Keys;

namespace Codex.Navisworks.FirstPerson;

/// <summary>
/// Reports which of the plugin's keys collide with Navisworks' own shortcuts.
///
/// WHERE THE ANSWER LIVES. Navisworks keeps its shortcut table in a plain XML file,
/// <c>Layout\RoamerCommands.xml</c> under the install directory - not in the registry, not
/// in the options tree, and not behind any API. The whole Autodesk.Navisworks.Api assembly
/// was searched: <c>CommandRecord.Shortcut</c> is get-only and describes PLUGIN commands, and
/// there is no command registry to enumerate. Nor is there a keyboard-customisation dialog
/// the way AutoCAD has a CUI. So this parses the file.
///
/// It is read-only. Editing that file needs administrator rights and Autodesk's engineering
/// team have said plainly they do not support modifying it, so the report tells the user
/// what collides and leaves the decision to them.
///
/// TWO KEYS ARE NOT IN THE FILE AND MUST BE HARDCODED. The steering wheel answers to W (and
/// Shift+W), and its binding appears nowhere - not in RoamerCommands.xml, not in any option
/// path, not in any string in the install. It is a press-and-hold hotkey inside AutoCam.dll.
/// It cannot be discovered, remapped or disabled. A report that trusted the file alone would
/// confidently tell the user W is free, which is the one answer they already know is wrong.
///
/// Parsed with plain string scanning rather than an XML reader on purpose: System.Xml.Linq
/// needs an explicit reference in an SDK-style net48 project, and a missing assembly
/// reference would fail the build on a machine this code cannot be compiled on.
/// </summary>
internal static class KeyConflicts
{
    private static Dictionary<string, string>? cachedTable;

    /// <summary>
    /// Conflicts Navisworks does not declare anywhere machine-readable.
    /// </summary>
    private static readonly (string Key, string Owner)[] UndeclaredBindings =
    {
        ("W", "Steering Wheel (hardcoded in AutoCam, absent from RoamerCommands.xml, cannot be remapped)"),
        ("Shift+W", "Steering Wheel toggle, per Navisworks' own on-screen tip"),
    };

    /// <summary>Builds the report. Never throws: it is diagnostics.</summary>
    public static string Build()
    {
        var report = new StringBuilder();
        report.AppendLine("Codex First Person View - key conflict report");
        report.AppendLine(BuildInfo.Stamp);
        report.AppendLine();

        var path = FindCommandsFile();
        var navisworks = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (path is null)
        {
            report.AppendLine("Navisworks shortcut table: NOT FOUND.");
            report.AppendLine("  Looked for Layout\\RoamerCommands.xml under the Autodesk install folders.");
            report.AppendLine("  Only the hardcoded conflicts below can be reported.");
        }
        else
        {
            report.AppendLine("Navisworks shortcut table: " + path);
            try
            {
                navisworks = ParseShortcuts(File.ReadAllText(path));
                report.AppendLine("  " + navisworks.Count.ToString(CultureInfo.InvariantCulture)
                                  + " shortcuts declared.");
            }
            catch (Exception ex)
            {
                report.AppendLine("  Could not be read: " + ex.Message);
            }
        }

        cachedTable = navisworks;

        report.AppendLine();
        report.AppendLine("CONFLICTS");

        var conflicts = 0;
        foreach (var entry in KeyBindings.Catalogue)
        {
            var key = KeyBindings.Get(entry.Action);
            var owner = LookUp(Name(key), navisworks);
            if (owner is null)
            {
                continue;
            }

            conflicts++;
            report.AppendLine("  " + Pad(Name(key), 10)
                              + Pad(KeyBindings.DescriptionFor(entry.Action), 34)
                              + "Navisworks: " + owner);
        }

        if (conflicts == 0)
        {
            report.AppendLine("  None.");
        }

        foreach (var (a, b, key) in KeyBindings.InternalClashes())
        {
            report.AppendLine("  " + Pad(Name(key), 10) + "is bound to BOTH "
                              + KeyBindings.DescriptionFor(a) + " and " + KeyBindings.DescriptionFor(b));
        }

        report.AppendLine();
        report.AppendLine("WHAT A CONFLICT ACTUALLY COSTS");
        report.AppendLine("  While first person is running the plugin swallows these keys, so");
        report.AppendLine("  Navisworks never sees them and the conflict is invisible.");
        report.AppendLine();
        report.AppendLine("  The exception is the FIRST key press, the one that starts first");
        report.AppendLine("  person: the keyboard hook does not exist yet, so that press reaches");
        report.AppendLine("  Navisworks as well. That is the one case where a conflict shows.");
        report.AppendLine();
        report.AppendLine("REMAPPING");
        report.AppendLine("  Navisworks has no keyboard customisation dialog. The only route is to");
        report.AppendLine("  edit RoamerCommands.xml, which needs administrator rights and which");
        report.AppendLine("  Autodesk have said they do not support. Changing an existing shortcut");
        report.AppendLine("  works; adding one to a command that shipped without one does not.");
        report.AppendLine();
        report.AppendLine("  The steering wheel cannot be remapped at all - its binding is not in");
        report.AppendLine("  that file. If it interrupts you, turn the Navigation Bar's steering");
        report.AppendLine("  wheel off from the View ribbon instead.");

        return report.ToString();
    }

    /// <summary>
    /// True when Navisworks already claims this key.
    ///
    /// Built from the shortcut file plus the hardcoded steering wheel, and cached, because
    /// auto-assign asks this once per candidate per action and re-reading a 76KB file each
    /// time would be absurd.
    /// </summary>
    public static bool IsTakenByNavisworks(Keys key)
    {
        if (cachedTable is null)
        {
            try
            {
                var path = FindCommandsFile();
                cachedTable = path is null
                    ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    : ParseShortcuts(File.ReadAllText(path));
            }
            catch
            {
                cachedTable = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            }
        }

        return LookUp(Name(key), cachedTable) is not null;
    }

    /// <summary>The name Navisworks' shortcut file would use for this key.</summary>
    internal static string Name(Keys key)
    {
        return key switch
        {
            Keys.PageUp => "PageUp",
            Keys.PageDown => "PageDown",
            Keys.Escape => "Esc",
            Keys.Space => "Space",
            Keys.Oemcomma => ",",
            Keys.OemPeriod => ".",
            Keys.OemMinus => "-",
            Keys.Oemplus => "+",
            Keys.OemOpenBrackets => "[",
            Keys.OemCloseBrackets => "]",
            >= Keys.D1 and <= Keys.D5 => ((int)key - (int)Keys.D0).ToString(CultureInfo.InvariantCulture),
            _ => key.ToString(),
        };
    }

    /// <summary>Copies the report to the clipboard. Returns a one-line status.</summary>
    public static string CopyToClipboard()
    {
        try
        {
            Clipboard.SetText(Build());
            return "Key conflict report copied to the clipboard.";
        }
        catch (Exception ex)
        {
            return "Could not copy the conflict report: " + ex.Message;
        }
    }

    /// <summary>Navisworks' owner for this key, or null when nothing claims it.</summary>
    private static string? LookUp(string key, Dictionary<string, string> declared)
    {
        foreach (var (undeclaredKey, owner) in UndeclaredBindings)
        {
            if (string.Equals(undeclaredKey, key, StringComparison.OrdinalIgnoreCase))
            {
                return owner;
            }
        }

        return declared.TryGetValue(key, out var command) ? Describe(command) : null;
    }

    /// <summary>Turns RoamerGUI_AutoCAM_Zoom_All into something a person can read.</summary>
    internal static string Describe(string commandId)
    {
        var name = commandId;
        foreach (var prefix in new[] { "RoamerGUI_", "AutoCAM_", "OM_" })
        {
            if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                name = name.Substring(prefix.Length);
            }
        }

        return name.Replace('_', ' ') + "  [" + commandId + "]";
    }

    /// <summary>
    /// Pulls every &lt;Shortcut&gt; out of the file, keyed by the key combination.
    ///
    /// Only Shortcut, never Accelerator. Accelerators are the Alt-menu mnemonics and fire
    /// only with Alt held or a menu open, so reporting them would produce a page of
    /// conflicts that do not exist.
    /// </summary>
    internal static Dictionary<string, string> ParseShortcuts(string xml)
    {
        var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var position = 0;

        while (true)
        {
            var commandAt = xml.IndexOf("<Command ", position, StringComparison.OrdinalIgnoreCase);
            if (commandAt < 0)
            {
                break;
            }

            var idAt = xml.IndexOf("ID=\"", commandAt, StringComparison.OrdinalIgnoreCase);
            var commandEnd = xml.IndexOf("</Command>", commandAt, StringComparison.OrdinalIgnoreCase);
            var nextCommand = xml.IndexOf("<Command ", commandAt + 1, StringComparison.OrdinalIgnoreCase);

            // A self-closing <Command ID="..."/> has no </Command>, so stop at whichever
            // boundary comes first or the shortcut of a LATER command gets attributed here.
            if (commandEnd < 0 || (nextCommand >= 0 && nextCommand < commandEnd))
            {
                commandEnd = nextCommand >= 0 ? nextCommand : xml.Length;
            }

            position = commandAt + 1;

            if (idAt < 0 || idAt > commandEnd)
            {
                continue;
            }

            idAt += 4;
            var idEnd = xml.IndexOf('"', idAt);
            if (idEnd < 0 || idEnd > commandEnd)
            {
                continue;
            }

            var id = xml.Substring(idAt, idEnd - idAt);
            var shortcut = ReadElement(xml, "Shortcut", idEnd, commandEnd);
            if (shortcut is not null && shortcut.Length > 0 && !found.ContainsKey(shortcut))
            {
                found[shortcut] = id;
            }
        }

        return found;
    }

    private static string Pad(string text, int width) =>
        text.Length >= width ? text + "  " : text.PadRight(width);

    private static string? ReadElement(string xml, string element, int from, int to)
    {
        var open = "<" + element + ">";
        var close = "</" + element + ">";

        var start = xml.IndexOf(open, from, StringComparison.OrdinalIgnoreCase);
        if (start < 0 || start > to)
        {
            return null;
        }

        start += open.Length;
        var end = xml.IndexOf(close, start, StringComparison.OrdinalIgnoreCase);
        return end < 0 || end > to ? null : xml.Substring(start, end - start).Trim();
    }

    /// <summary>
    /// Finds RoamerCommands.xml. Searched rather than derived, because the plugin runs from
    /// %APPDATA% and has no path back to the install folder, and because Manage, Simulate
    /// and Freedom all install under different names.
    /// </summary>
    internal static string? FindCommandsFile()
    {
        foreach (var root in new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        })
        {
            try
            {
                var autodesk = Path.Combine(root, "Autodesk");
                if (!System.IO.Directory.Exists(autodesk))
                {
                    continue;
                }

                foreach (var install in System.IO.Directory.GetDirectories(autodesk, "Navisworks*"))
                {
                    var candidate = Path.Combine(install, "Layout", "RoamerCommands.xml");
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
            }
            catch
            {
                // An unreadable Program Files is not worth failing a diagnostics report over.
            }
        }

        return null;
    }
}
