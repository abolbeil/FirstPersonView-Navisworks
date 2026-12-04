using System;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Plugins;

namespace Codex.Navisworks.FirstPerson;

/// <summary>
/// Starts first person automatically when Navisworks opens a model, if the user has asked
/// for that in the panel.
///
/// EventWatcherPlugin is the only base type Navisworks loads eagerly - its own
/// documentation is explicit that it "differs from other plugin types in that the plugin is
/// not delay loaded", while every other base says plugins load on demand and may do so long
/// after startup. So this is the only available entry point for anything that has to run
/// before the user clicks something. Both OnLoaded and OnUnloading are abstract and PUBLIC
/// on this base (they are protected virtual on Plugin), so both must be implemented and
/// both must be public.
///
/// WHAT IT WAITS FOR, and why it is not simply "on startup". The document lifecycle events
/// are about the Document OBJECT, not about files: Navisworks reuses one Document and calls
/// OpenFile on it, so DocumentAdded fires once at launch, with an empty scene, and
/// ActiveDocumentChanged may never fire at all. Capturing the mouse and keyboard at that
/// moment would leave the user unable to click File > Open - the plugin would have taken
/// the keyboard hostage over an empty grey viewport. So the trigger is
/// Models.CollectionChanged, which fires after an open or append, gated on the document
/// actually holding something.
/// </summary>
[Plugin("FirstPersonAutoStart", "CODEX",
    DisplayName = "First Person auto-start",
    ToolTip = "Starts first person navigation when a model is opened, if enabled in the panel.")]
public sealed class FirstPersonAutoStart : EventWatcherPlugin
{
    /// <summary>
    /// Undoes the current subscription. Held as a delegate rather than as a reference to
    /// the collection so this file never has to name a type from the DocumentParts
    /// namespace, and so unsubscribing cannot drift out of step with subscribing.
    /// </summary>
    private Action? unwatch;

    public override void OnLoaded()
    {
        try
        {
            Autodesk.Navisworks.Api.Application.DocumentAdded += OnDocumentAdded;

            // The document usually already exists by the time this runs, and it will never
            // raise DocumentAdded again, so subscribing only to future documents would mean
            // never firing at all in the normal case.
            Watch(Autodesk.Navisworks.Api.Application.ActiveDocument);
        }
        catch
        {
            // A plugin that throws out of OnLoaded takes the load with it. Auto-start is a
            // convenience; it is never worth failing to load over.
        }
    }

    public override void OnUnloading()
    {
        try
        {
            Autodesk.Navisworks.Api.Application.DocumentAdded -= OnDocumentAdded;
            Unwatch();
        }
        catch
        {
            // Shutting down anyway.
        }
    }

    private void OnDocumentAdded(object? sender, DocumentEventArgs e) => Watch(e?.Document);

    private void Watch(Document? document)
    {
        if (document is null)
        {
            return;
        }

        Unwatch();

        var models = document.Models;
        models.CollectionChanged += OnModelsChanged;
        unwatch = () => models.CollectionChanged -= OnModelsChanged;

        // A model may already be loaded - opening Navisworks by double-clicking an NWD gets
        // here after the load has finished.
        OnModelsChanged(this, EventArgs.Empty);
    }

    private void Unwatch()
    {
        unwatch?.Invoke();
        unwatch = null;
    }

    private void OnModelsChanged(object? sender, EventArgs e)
    {
        try
        {
            if (!PluginSettings.GetBool(PluginSettings.StartWithNavisworksKey))
            {
                return;
            }

            if (Autodesk.Navisworks.Api.Application.IsAutomated)
            {
                return;
            }

            var document = Autodesk.Navisworks.Api.Application.ActiveDocument;
            if (document is null || document.IsClear || document.Models.Count == 0)
            {
                return;
            }

            // Showing the pane is what creates the panel, so this has to come first; the
            // panel is also what owns every piece of capture state.
            FirstPersonPane.Show();

            if (FirstPersonPanel.Active is { IsDisposed: false } panel && !panel.IsCapturing)
            {
                panel.Start();
            }
        }
        catch
        {
            // This runs on the Navisworks UI thread from inside its own event dispatch.
            // An escaping exception here surfaces as a crash in Navisworks rather than as
            // anything the user could connect to this plugin.
        }
    }
}
