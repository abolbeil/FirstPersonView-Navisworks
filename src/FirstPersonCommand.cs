using System.Drawing;
using System.Windows.Forms;
using Autodesk.Navisworks.Api.ApplicationParts;
using Autodesk.Navisworks.Api.Plugins;

namespace Codex.Navisworks.FirstPerson;

/// <summary>
/// Ribbon icon paths and keyboard accelerators for the four commands.
///
/// ICONS. Navisworks resolves <c>Icon</c> and <c>LargeIcon</c> as loose files relative to
/// the folder holding the plugin DLL - not as embedded resources and not relative to the
/// bundle root. They are therefore deployed to <c>Contents\v21\Resources\</c>, next to
/// Codex.Navisworks.FirstPerson.dll, by both the csproj copy step and build.ps1. Missing
/// icons degrade to the default plugin glyph rather than failing the load, so a broken
/// path shows up as a plain button, not an error.
///
/// <c>Icon</c> must be 16x16 and <c>LargeIcon</c> 32x32 - those sizes are Autodesk's own
/// wording in the shipped XML docs. The two are drawn differently on purpose: the 32px view
/// icon is a full reticle, the 16px one only a ring and a dot, because six separate
/// features do not survive a downsample to sixteen pixels.
///
/// Verified against Autodesk.Navisworks.Api.dll (2024, v21): <c>Icon</c>, <c>LargeIcon</c>
/// and <c>Shortcut</c> are all settable strings, and <c>LoadForCanExecute</c> is a bool.
/// Note that the neighbouring <c>CallCanExecute</c> is an ENUM, not a bool, and
/// <c>ShortcutWindowTypes</c> is a STRING - a semicolon-separated list of window ids - not
/// a flags enum as its name suggests. Neither is set here, but both are easy to get wrong.
///
/// What is NOT verifiable from the assembly: whether a shortcut fires in the main window
/// with <c>ShortcutWindowTypes</c> left null. Autodesk document what happens when ids ARE
/// given and say nothing about the default, so if a shortcut turns out to be dead, that
/// property is the first thing to try.
///
/// SHORTCUTS. P for the panel, I to go *in*to first person, O to get *o*ut, K for the key
/// list, J for the settings. Ctrl+Shift+letter is used rather than Ctrl+letter or
/// Alt+letter: plain Ctrl+letter is where Navisworks keeps its own bindings, and
/// Alt+letter collides with ribbon key tips. None of these are bound by Navisworks
/// 2022-2026 as shipped.
///
/// P, I and U are ALSO in-view command keys, which would once have been a conflict: the
/// hook swallows every key the plugin consumes, so a shortcut built on one would have gone
/// dead exactly when it was needed - Stop being the case that matters. That is now handled
/// by <see cref="InputBlocker.PassesThroughAsAccelerator"/>: any command key held with Ctrl
/// or Alt is released to Navisworks, so the chord reaches the ribbon and the bare key still
/// belongs to the plugin. Movement keys are deliberately NOT released, because Ctrl means
/// "fly down" and Ctrl+W has to keep walking you forward.
///
/// The verify suite asserts the guarantee rather than the old avoid-these-letters rule:
/// every shortcut letter must be either unconsumed or an accelerator pass-through.
/// </summary>
internal static class Ribbon
{
    public const string ViewIcon = @"Resources\FirstPersonView_16.ico";
    public const string ViewLargeIcon = @"Resources\FirstPersonView_32.ico";
    public const string StartIcon = @"Resources\FirstPersonStart_16.ico";
    public const string StartLargeIcon = @"Resources\FirstPersonStart_32.ico";
    public const string StopIcon = @"Resources\FirstPersonStop_16.ico";
    public const string StopLargeIcon = @"Resources\FirstPersonStop_32.ico";
    public const string HelpIcon = @"Resources\FirstPersonHelp_16.ico";
    public const string HelpLargeIcon = @"Resources\FirstPersonHelp_32.ico";

    public const string SettingsIcon = @"Resources\FirstPersonSettings_16.ico";
    public const string SettingsLargeIcon = @"Resources\FirstPersonSettings_32.ico";

    public const string ViewShortcut = "Ctrl+Shift+P";
    public const string StartShortcut = "Ctrl+Shift+I";
    public const string StopShortcut = "Ctrl+Shift+O";
    public const string HelpShortcut = "Ctrl+Shift+K";
    public const string SettingsShortcut = "Ctrl+Shift+J";
}

/// <summary>
/// Hosts the controls as a dockable Navisworks pane, so it sits alongside Selection Tree
/// and Saved Viewpoints instead of floating over the model.
/// </summary>
[Plugin("FirstPersonDockPane", "CODEX",
    DisplayName = "First Person View",
    ToolTip = "WASD first-person navigation and quick sectioning.")]
// AutoScroll MUST stay off, and this is the single line that decides whether the pane looks
// like a Navisworks pane or like a small grey box floating in one.
//
// With AutoScroll = true, Navisworks hosts the control inside its own scrolling viewport and
// leaves it AT ITS OWN SIZE - it never stretches it to the pane, and Dock = Fill has nothing
// to fill because the host is not a docking container. A UserControl's default size is
// 150x150, so that is exactly what the user got: a 150px-wide strip of controls, the rest of
// the settings below the fold behind a scrollbar, and the pane's grey background showing
// through everywhere else. Worse, the rows are laid out to a minimum content width, so at
// 150px the content is wider than the viewport and WinForms scrolls it sideways the moment a
// button takes focus - which is why Start read as "art" with its left edge cut off.
//
// With AutoScroll off, Navisworks sizes the hosted control to the pane, Dock = Fill means
// something, and the ONE scrollable region left is the panel's own - which is where it
// belongs, because that one knows how tall its content actually is.
[DockPanePlugin(320, 640, MinimumHeight = 300, MinimumWidth = 290)]
public sealed class FirstPersonDockPane : DockPanePlugin
{
    public override Control CreateControlPane()
    {
        var panel = new FirstPersonPanel
        {
            Dock = DockStyle.Fill,

            // An explicit size as well as Dock, so a host that declines to resize us shows a
            // usable pane rather than a UserControl's 150x150 default. Belt and braces for
            // the failure above: the panel also re-fits itself to its parent (see
            // FitToParent), so neither the attribute nor this line is load-bearing alone.
            Size = new Size(320, 640),
        };

        panel.CreateControl();
        return panel;
    }

    public override void DestroyControlPane(Control pane)
    {
        pane.Dispose();
    }
}

/// <summary>Shared helper for the ribbon commands.</summary>
internal static class FirstPersonPane
{
    private const string PluginId = "FirstPersonDockPane.CODEX";

    /// <summary>Loads the pane if needed and returns it, or null if it is unavailable.</summary>
    public static DockPanePlugin? Load()
    {
        if (Autodesk.Navisworks.Api.Application.IsAutomated)
        {
            return null;
        }

        var record = Autodesk.Navisworks.Api.Application.Plugins.FindPlugin(PluginId);
        if (record is not DockPanePluginRecord || !record.IsEnabled)
        {
            return null;
        }

        var loaded = record.LoadedPlugin ?? record.LoadPlugin();
        return loaded as DockPanePlugin;
    }

    public static void Show()
    {
        var pane = Load();
        if (pane is not null)
        {
            pane.Visible = true;
        }
    }
}

/// <summary>Shows or hides the panel.</summary>
[Plugin("FirstPersonCommand", "CODEX",
    DisplayName = "First Person View",
    ToolTip = "Show or hide the first-person navigation panel.  (Ctrl+Shift+P)")]
[AddInPlugin(AddInLocation.AddIn,
    LoadForCanExecute = true,
    Icon = Ribbon.ViewIcon,
    LargeIcon = Ribbon.ViewLargeIcon,
    Shortcut = Ribbon.ViewShortcut)]
public sealed class FirstPersonCommand : AddInPlugin
{
    public override int Execute(params string[] parameters)
    {
        var pane = FirstPersonPane.Load();
        if (pane is null)
        {
            return 0;
        }

        pane.Visible = !pane.Visible;
        return 0;
    }
}

/// <summary>Starts capture without needing the panel to have focus.</summary>
[Plugin("FirstPersonStart", "CODEX",
    DisplayName = "First Person Start",
    ToolTip = "Begin WASD navigation capture.  (Ctrl+Shift+I)")]
[AddInPlugin(AddInLocation.AddIn,
    LoadForCanExecute = true,
    Icon = Ribbon.StartIcon,
    LargeIcon = Ribbon.StartLargeIcon,
    Shortcut = Ribbon.StartShortcut)]
public sealed class FirstPersonStartCommand : AddInPlugin
{
    public override int Execute(params string[] parameters)
    {
        FirstPersonPane.Show();

        // The pane can be destroyed and rebuilt by Navisworks, so never poke a dead one.
        if (FirstPersonPanel.Active is { IsDisposed: false } panel)
        {
            panel.Start();
        }
        return 0;
    }
}

/// <summary>Stops capture and releases the mouse and keyboard.</summary>
[Plugin("FirstPersonStop", "CODEX",
    DisplayName = "First Person Stop",
    ToolTip = "Release the mouse and keyboard.  (Ctrl+Shift+O, or Esc in the view)")]
[AddInPlugin(AddInLocation.AddIn,
    LoadForCanExecute = true,
    Icon = Ribbon.StopIcon,
    LargeIcon = Ribbon.StopLargeIcon,
    Shortcut = Ribbon.StopShortcut)]
public sealed class FirstPersonStopCommand : AddInPlugin
{
    public override int Execute(params string[] parameters)
    {
        if (FirstPersonPanel.Active is { IsDisposed: false } panel)
        {
            panel.Stop();
        }
        return 0;
    }
}

/// <summary>
/// Opens the settings from the ribbon.
///
/// The same two options are checkboxes in the panel, but the panel is a dock pane the user
/// sizes freely and those checkboxes have failed to appear twice. The ribbon is a fixed
/// surface that cannot be resized out of existence, so this is the route that always works.
/// </summary>
[Plugin("FirstPersonSettings", "CODEX",
    DisplayName = "First Person Settings",
    ToolTip = "Default navigation and start-on-startup options.  (Ctrl+Shift+J)")]
[AddInPlugin(AddInLocation.AddIn,
    LoadForCanExecute = true,
    Icon = Ribbon.SettingsIcon,
    LargeIcon = Ribbon.SettingsLargeIcon,
    Shortcut = Ribbon.SettingsShortcut)]
public sealed class FirstPersonSettingsCommand : AddInPlugin
{
    public override int Execute(params string[] parameters)
    {
        FirstPersonPanel.ShowSettings(
            FirstPersonPanel.Active is { IsDisposed: false } panel ? panel : null);
        return 0;
    }
}

/// <summary>
/// Opens the command reference from the ribbon.
///
/// It lives here rather than in the panel because the panel is a dockable pane the user
/// sizes freely, and a monospace reference has a minimum width it cannot go below. The
/// ribbon is always visible at a fixed size, so the button can never be squeezed out.
/// </summary>
[Plugin("FirstPersonHelp", "CODEX",
    DisplayName = "First Person Help",
    ToolTip = "Show the movement, sectioning and crosshair commands.  (Ctrl+Shift+K)")]
[AddInPlugin(AddInLocation.AddIn,
    LoadForCanExecute = true,
    Icon = Ribbon.HelpIcon,
    LargeIcon = Ribbon.HelpLargeIcon,
    Shortcut = Ribbon.HelpShortcut)]
public sealed class FirstPersonHelpCommand : AddInPlugin
{
    public override int Execute(params string[] parameters)
    {
        FirstPersonPanel.ShowHelp(FirstPersonPanel.Active is { IsDisposed: false } panel ? panel : null);
        return 0;
    }
}
