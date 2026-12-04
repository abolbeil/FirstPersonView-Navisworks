using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace Codex.Navisworks.FirstPerson;

/// <summary>
/// A build stamp, shown in the panel and in the in-view help.
///
/// It exists because "is the new DLL actually loaded?" was otherwise unanswerable from
/// inside Navisworks, and a build that silently fails to install looks identical to a
/// feature that silently fails to work - several hours were spent on symptoms that were
/// really just a stale assembly. Bump it with every delivered change.
/// </summary>
internal static class BuildInfo
{
    public const string Version = "2.20.2";
    public const string Date = "2026-11-06";
    public const string Stamp = "build " + Version + "  " + Date;
}

/// <summary>
/// The handful of settings that have to outlive a Navisworks session.
///
/// Navisworks has no per-plugin settings store. The whole assembly was searched: there is
/// no Plugin.Settings, no isolated storage, nothing. The undocumented Interop option tree
/// (LcUOption.DefineBoolean and friends) would persist into the user's Navisworks profile,
/// but it carries no documentation at all and is version-fragile, which is a poor trade for
/// two checkboxes. So this writes its own file.
///
/// Deliberately a plain key=value text file rather than XML or JSON: it is inspectable and
/// hand-editable when something goes wrong, and it cannot throw a deserialiser exception
/// into the Navisworks message loop on startup. Every operation here is failure-tolerant -
/// a settings file that cannot be read or written must never stop the plugin loading.
/// </summary>
internal static class PluginSettings
{
    /// <summary>First person is the default navigation: Esc no longer leaves it.</summary>
    public const string DefaultNavigationKey = "defaultNavigation";

    /// <summary>Begin capture once Navisworks has a model open.</summary>
    public const string StartWithNavisworksKey = "startWithNavisworks";

    /// <summary>
    /// Hand the mouse back to Navisworks after a moment of standing still.
    ///
    /// Off by default. It is genuinely useful - it is what makes Ctrl+click multi-select
    /// reachable without leaving first person - but the cursor reappearing on its own reads
    /// as the plugin dropping out, and a mode that changes while you are not touching
    /// anything is hard to trust. Escape is instant and unambiguous, so the default is that
    /// first person stays first person until you say otherwise.
    /// </summary>
    public const string FreeMouseWhenIdleKey = "freeMouseWhenIdle";

    private static readonly Dictionary<string, string> values = new(StringComparer.OrdinalIgnoreCase);
    private static bool loaded;

    /// <summary>Overridable so tests do not write into a real user profile.</summary>
    internal static string? DirectoryOverride { get; set; }

    internal static string Directory =>
        DirectoryOverride ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Codex",
            "FirstPersonView");

    internal static string FilePath => Path.Combine(Directory, "settings.ini");

    public static bool GetBool(string key, bool fallback = false)
    {
        Load();
        if (!values.TryGetValue(key, out var text))
        {
            return fallback;
        }

        return text.Trim() switch
        {
            "1" or "true" or "True" or "yes" => true,
            "0" or "false" or "False" or "no" => false,
            _ => fallback,
        };
    }

    public static string GetString(string key, string fallback = "")
    {
        Load();
        return values.TryGetValue(key, out var text) && text.Length > 0 ? text : fallback;
    }

    public static void SetString(string key, string value)
    {
        Load();
        values[key] = value ?? string.Empty;
        Save();
    }

    /// <summary>Forgets one setting, so the default applies again.</summary>
    public static void Remove(string key)
    {
        Load();
        if (values.Remove(key))
        {
            Save();
        }
    }

    public static void SetBool(string key, bool value)
    {
        Load();
        values[key] = value ? "1" : "0";
        Save();
    }

    /// <summary>Forgets everything read so far. Tests only.</summary>
    internal static void Reset()
    {
        values.Clear();
        loaded = false;
    }

    private static void Load()
    {
        if (loaded)
        {
            return;
        }

        // Set BEFORE the read, not after. If the read throws we still count as loaded, so
        // a corrupt or locked file costs one failed attempt rather than one per lookup on
        // every frame.
        loaded = true;

        try
        {
            if (!File.Exists(FilePath))
            {
                return;
            }

            foreach (var line in File.ReadAllLines(FilePath))
            {
                var trimmed = line.Trim();
                if (trimmed.Length == 0 || trimmed[0] == '#' || trimmed[0] == ';')
                {
                    continue;
                }

                var split = trimmed.IndexOf('=');
                if (split <= 0)
                {
                    continue;
                }

                values[trimmed.Substring(0, split).Trim()] = trimmed.Substring(split + 1).Trim();
            }
        }
        catch
        {
            // Unreadable settings mean defaults, never a failed load.
        }
    }

    private static void Save()
    {
        try
        {
            System.IO.Directory.CreateDirectory(Directory);

            var lines = new List<string>
            {
                "# Codex First Person View settings.",
                "# Written by the plugin; safe to edit or delete.",
                "# Generated " + DateTime.Now.ToString("s", CultureInfo.InvariantCulture),
            };

            foreach (var pair in values)
            {
                lines.Add(pair.Key + "=" + pair.Value);
            }

            File.WriteAllLines(FilePath, lines);
        }
        catch
        {
            // A read-only or roaming-locked profile loses the setting for next session.
            // That is a far better outcome than an exception from a checkbox handler.
        }
    }
}
