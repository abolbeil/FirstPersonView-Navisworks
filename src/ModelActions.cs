using System;
using System.Globalization;
using System.Text;
using Autodesk.Navisworks.Api;

namespace Codex.Navisworks.FirstPerson;

/// <summary>
/// The Navisworks actions that are otherwise unreachable while the mouse is captured.
///
/// In first-person mode the cursor is hidden, clipped and re-centred every frame, so
/// nothing can be clicked. These replace clicking with "look at it and press a key",
/// picking at the centre of the viewport where the crosshair is drawn.
/// </summary>
internal static class ModelActions
{
    /// <summary>
    /// The item under the crosshair, or null. Picking is done at the exact centre of the
    /// view, which is where the crosshair is drawn, so the two always agree regardless of
    /// whether window coordinates run top-down or bottom-up.
    /// </summary>
    public static ModelItem? PickUnderCrosshair()
    {
        var view = Autodesk.Navisworks.Api.Application.ActiveDocument?.ActiveView;
        if (view is null)
        {
            return null;
        }

        // The same point the crosshair is drawn at, so what you aim at is what you get.
        // Both the result and its ModelItem can be null - null when nothing is under the
        // point at all, and community reports show ModelItem null independently.
        var hit = view.PickItemFromPoint((int)Math.Round(ViewCentre.X), (int)Math.Round(ViewCentre.Y));
        return hit?.ModelItem is null ? null : ResolveElement(hit.ModelItem);
    }

    /// <summary>
    /// Which node in the hierarchy a pick should resolve to.
    ///
    /// Kept as an enum over a pure decision so the rule can be tested. The Navisworks
    /// objects involved cannot be constructed outside Navisworks, so the alternative is a
    /// rule that is never exercised until it is in front of a user.
    /// </summary>
    internal enum PickResolution
    {
        /// <summary>Autodesk's own First Object answer. What Navisworks itself selects.</summary>
        FirstObject,

        /// <summary>The node that owns the picked geometry.</summary>
        Parent,

        /// <summary>The picked node, unchanged.</summary>
        Hit,
    }

    /// <summary>
    /// The rule behind <see cref="ResolveElement"/>, with the Navisworks types taken out.
    ///
    /// THE BUG THIS EXISTS FOR. This used to be "if it has geometry, take the parent", and
    /// on a Revit export that is one level too high: the pipe itself carries the geometry,
    /// so its parent is the *family* node - "Pipe Types:PVC-U_DWV_Standard" - and
    /// selecting that selects every pipe of that type in the model at once. Navisworks
    /// selects exactly one. Reported as "why we can select 1 element in navisworks, but our
    /// tool is selecting many elements", with a screenshot of half the level lit up blue.
    ///
    /// One level up happens to be right when the picked node is a geometry PART of a
    /// composite object, and wrong whenever the picked node is the object. A fixed number
    /// of levels cannot tell those apart, which is why this now asks Navisworks instead.
    /// </summary>
    internal static PickResolution ChooseResolution(
        bool hitHasGeometry,
        bool hasParent,
        bool parentIsComposite,
        bool firstObjectFound,
        bool firstObjectIsLayer)
    {
        if (hitHasGeometry)
        {
            // The picked node owns geometry directly, so it IS an object - a pipe, a duct,
            // a fitting. The only reason to climb is a composite, whose children are parts
            // of one object rather than objects in their own right.
            //
            // This is the whole fix. Climbing unconditionally is what selected the family.
            return hasParent && parentIsComposite ? PickResolution.Parent : PickResolution.Hit;
        }

        // No geometry on the picked node means the pick landed on a grouping node, and
        // Autodesk's own First Object resolver is the right authority on where that
        // resolves to. A layer is a container in the tree rather than a thing in the
        // model, so it is never the answer.
        if (firstObjectFound && !firstObjectIsLayer)
        {
            return PickResolution.FirstObject;
        }

        return PickResolution.Hit;
    }

    /// <summary>
    /// Resolves a raw pick to the item Navisworks would have selected for the same click.
    ///
    /// A pick that lands on a node with geometry has already found the object: on a Revit
    /// export the pipe carries its own geometry, and its parent is the family that every
    /// pipe of that type shares. Climbing to it selected the lot.
    ///
    /// For a pick that lands on a grouping node instead, FindFirstObjectAncestor is
    /// Autodesk's own implementation of the First Object selection resolution - the
    /// Navisworks default, the one the Options dialog offers under Interface > Selection >
    /// Resolution - and its documented purpose is literally "find ancestor that meets the
    /// requirements for First Object selection Behavior".
    ///
    /// Its answer is recorded in the diagnostics dump either way, so the two can be
    /// compared against a real model rather than against an assumption about one.
    /// </summary>
    internal static ModelItem ResolveElement(ModelItem hit)
    {
        ModelItem? firstObject = null;
        var firstObjectIsLayer = false;

        try
        {
            firstObject = hit.FindFirstObjectAncestor();
            firstObjectIsLayer = firstObject is not null && firstObject.IsLayer;
        }
        catch
        {
            // A disposed or unusual item must not cost the user a selection.
        }

        var parent = hit.Parent;
        var choice = ChooseResolution(
            hit.HasGeometry,
            parent is not null,
            parent is not null && parent.IsComposite,
            firstObject is not null,
            firstObjectIsLayer);

        return choice switch
        {
            PickResolution.FirstObject when firstObject is not null => firstObject,
            PickResolution.Parent when parent is not null => parent,
            _ => hit,
        };
    }

    /// <summary>
    /// The whole ancestor path of what the crosshair is on, with the flags that decide
    /// resolution and a mark against the node this plugin picks.
    ///
    /// Written because the tree shape differs per exporter and the only way to be sure
    /// which node is right is to look at the actual model, not at a description of it.
    /// </summary>
    public static string DescribePickPath()
    {
        try
        {
            var view = Autodesk.Navisworks.Api.Application.ActiveDocument?.ActiveView;
            if (view is null)
            {
                return "Pick path: no active view.";
            }

            var hit = view.PickItemFromPoint(
                (int)Math.Round(ViewCentre.X), (int)Math.Round(ViewCentre.Y));
            if (hit?.ModelItem is null)
            {
                return "Pick path: nothing under the crosshair.";
            }

            var raw = hit.ModelItem;
            var chosen = ResolveElement(raw);

            // Recorded rather than trusted. Whether Autodesk's resolver agrees with the
            // rule above is a question about the model in front of the user, and this is
            // the only way to answer it without guessing at the tree shape.
            ModelItem? autodeskAnswer = null;
            try { autodeskAnswer = raw.FindFirstObjectAncestor(); } catch { }

            var text = new StringBuilder();
            text.AppendLine("Pick path (root first):");

            // AncestorsAndSelf runs from the item upwards, so reverse it to read the way
            // the selection tree is drawn.
            var path = new System.Collections.Generic.List<ModelItem>();
            foreach (var node in raw.AncestorsAndSelf)
            {
                path.Add(node);
            }

            path.Reverse();

            var depth = 0;
            foreach (var node in path)
            {
                var flags = new StringBuilder();
                if (node.IsLayer) { flags.Append("layer "); }
                if (node.IsComposite) { flags.Append("composite "); }
                if (node.IsInsert) { flags.Append("insert "); }
                if (node.HasGeometry) { flags.Append("geometry "); }

                var marks = string.Empty;
                if (ReferenceEquals(node, raw) || node.Equals(raw)) { marks += "  <- raw pick"; }
                if (node.Equals(chosen)) { marks += "  <- SELECTED"; }
                if (autodeskAnswer is not null && node.Equals(autodeskAnswer))
                {
                    marks += "  <- Autodesk First Object";
                }

                text.AppendLine(
                    new string(' ', depth * 2) + "- "
                    + (string.IsNullOrEmpty(node.DisplayName) ? "(no name)" : node.DisplayName)
                    + "  [" + node.ClassDisplayName + "]  "
                    + (flags.Length == 0 ? "-" : flags.ToString().Trim())
                    + marks);

                depth++;
            }

            return text.ToString();
        }
        catch (Exception ex)
        {
            return "Pick path failed: " + ex.Message;
        }
    }

    /// <summary>
    /// Everything this session has hidden, newest last.
    ///
    /// Kept so U can put back exactly what the user hid from in here, rather than reaching
    /// for ResetAllHidden and also un-hiding whatever they had already hidden by hand
    /// before starting. Losing someone's carefully built visibility state as a side effect
    /// of undoing your own last action is not an acceptable trade.
    /// </summary>
    private static readonly System.Collections.Generic.List<ModelItem> hiddenHere = new();

    /// <summary>Number of items hidden from first person this session.</summary>
    internal static int HiddenHereCount => hiddenHere.Count;

    /// <summary>
    /// Forgets the hide list without changing any visibility.
    ///
    /// Called when capture stops. The handles are wrappers over native objects that a
    /// document close disposes underneath us, and a disposed ModelItem throws on every
    /// member - so holding them past the end of a session is how you get an exception on
    /// the next unrelated keystroke.
    /// </summary>
    internal static void ForgetHiddenHere() => hiddenHere.Clear();

    /// <summary>
    /// What a visibility command should act on: the current selection if there is one,
    /// otherwise whatever the crosshair is pointing at.
    ///
    /// Selection wins because it is the explicit statement of intent. Once the mouse is
    /// free the user can shift-click a whole run of pipe together, and having H then hide
    /// only the single item under a crosshair they were not even aiming would silently
    /// throw that work away.
    /// </summary>
    private static ModelItemCollection? ResolveTargets(Document document, out bool fromSelection)
    {
        var selected = document.CurrentSelection.SelectedItems;
        if (selected is not null && selected.Count > 0)
        {
            fromSelection = true;

            // Copied, not aliased. CurrentSelection.SelectedItems is a live view, and the
            // commands below clear or change the selection while iterating it.
            var copy = new ModelItemCollection();
            foreach (var item in selected)
            {
                copy.Add(item);
            }

            return copy;
        }

        fromSelection = false;

        var hit = PickUnderCrosshair();
        if (hit is null)
        {
            return null;
        }

        var single = new ModelItemCollection();
        single.Add(hit);
        return single;
    }

    /// <summary>Reads as "3 elements" or as the element's own name when there is just one.</summary>
    private static string DescribeTargets(ModelItemCollection targets)
    {
        return targets.Count == 1
            ? Describe(targets[0])
            : targets.Count.ToString(CultureInfo.CurrentCulture) + " elements";
    }

    /// <summary>Hides the selection, or the element under the crosshair if nothing is selected.</summary>
    public static string HideSelectionOrCrosshair()
    {
        try
        {
            var document = Autodesk.Navisworks.Api.Application.ActiveDocument;
            if (document is null)
            {
                return "No active document.";
            }

            var set = ResolveTargets(document, out var fromSelection);
            if (set is null)
            {
                return "Nothing selected and nothing under the crosshair.";
            }

            // Wrapped in a transaction purely so it lands as one step on the Navisworks
            // undo stack. SetHidden does not require one - Autodesk's own samples call it
            // bare - but an unnamed, un-undoable visibility change is hostile.
            using (var transaction = document.BeginTransaction("First person: hide element"))
            {
                document.Models.SetHidden(set, true);
                transaction.Commit();
            }

            var label = DescribeTargets(set);
            foreach (var item in set)
            {
                hiddenHere.Add(item);
            }

            // A selection of things that are now invisible is a trap: the next command
            // would act on items the user can no longer see.
            if (fromSelection)
            {
                document.CurrentSelection.Clear();
            }

            DepthPick.Invalidate();
            SectionOverlay.RequestRedraw();

            return "Hidden: " + label + "   (U restores)";
        }
        catch (Exception ex)
        {
            return "Hide failed: " + ex.Message;
        }
    }

    /// <summary>
    /// Isolates the selection, or the element under the crosshair if nothing is selected:
    /// hides everything else, leaving only those visible.
    ///
    /// The obvious implementation - invert the selection and hide the inverse - is wrong,
    /// and wrong in a way that looks like the feature is broken rather than like a bug. The
    /// inverse of one item contains that item's own ANCESTORS, and hiding an ancestor hides
    /// the item too, so isolating leaves you looking at nothing at all.
    ///
    /// This is Autodesk's own SDK pattern instead. Build the keep-set as the spine from the
    /// item up to the root plus everything below it, then consider only the SIBLINGS of
    /// everything on that spine as candidates to hide, and subtract the keep-set from them.
    /// Cost is depth times branching factor rather than the size of the model, which
    /// matters: Autodesk have said plainly that walking the tree does not scale on a
    /// federated model.
    /// </summary>
    public static string IsolateSelectionOrCrosshair()
    {
        try
        {
            var document = Autodesk.Navisworks.Api.Application.ActiveDocument;
            if (document is null)
            {
                return "No active document.";
            }

            var targets = ResolveTargets(document, out _);
            if (targets is null)
            {
                return "Nothing selected and nothing under the crosshair.";
            }

            // The spine of every target, not just one. Isolating a shift-clicked run of
            // pipe has to keep all of them, and any branch that leads to any of them.
            var keep = new ModelItemCollection();
            foreach (var item in targets)
            {
                keep.AddRange(item.AncestorsAndSelf);
                keep.AddRange(item.Descendants);
            }

            var candidates = new ModelItemCollection();
            foreach (var kept in keep)
            {
                if (kept.Parent is not null)
                {
                    candidates.AddRange(kept.Parent.Children);
                }
            }

            // Filtered by membership rather than by removing the keep-set afterwards. The
            // sibling sweep visits shared parents more than once, and Remove takes out a
            // single occurrence - so a subtract-afterwards version can leave a duplicate of
            // something in the keep-set behind and hide the very item being isolated.
            //
            // Contains is cheap here: it forwards to a native path-membership test rather
            // than a managed scan, and it compares the underlying node, so two different
            // wrappers for the same item still match.
            var hide = new ModelItemCollection();
            foreach (var candidate in candidates)
            {
                if (!keep.Contains(candidate) && !hide.Contains(candidate))
                {
                    hide.Add(candidate);
                }
            }

            if (hide.Count == 0)
            {
                return "Nothing to hide - that is already all there is here.";
            }

            using (var transaction = document.BeginTransaction("First person: isolate element"))
            {
                document.Models.SetHidden(hide, true);
                transaction.Commit();
            }

            // Recorded so U puts it all back. Isolate hides far more than Z does, which is
            // exactly why it needs to be undoable without resorting to Shift+U.
            foreach (var hidden in hide)
            {
                hiddenHere.Add(hidden);
            }

            // Leave everything that survived selected, so the next command can chain off
            // it - isolate a run of pipe, then copy its ids, without re-picking.
            document.CurrentSelection.CopyFrom(targets);

            DepthPick.Invalidate();
            SectionOverlay.RequestRedraw();

            return "Isolated: " + DescribeTargets(targets) + "   (U restores)";
        }
        catch (Exception ex)
        {
            return "Isolate failed: " + ex.Message;
        }
    }

    /// <summary>
    /// Restores what this session hid. With <paramref name="everything"/> set, restores
    /// every hidden item in the model instead.
    /// </summary>
    public static string Unhide(bool everything)
    {
        try
        {
            var document = Autodesk.Navisworks.Api.Application.ActiveDocument;
            if (document is null)
            {
                return "No active document.";
            }

            if (everything)
            {
                using (var transaction = document.BeginTransaction("First person: unhide all"))
                {
                    document.Models.ResetAllHidden();
                    transaction.Commit();
                }

                hiddenHere.Clear();
                DepthPick.Invalidate();
                SectionOverlay.RequestRedraw();
                return "Restored every hidden item in the model.";
            }

            if (hiddenHere.Count == 0)
            {
                return "Nothing hidden from here yet.  Shift+U restores the whole model.";
            }

            var count = hiddenHere.Count;
            var set = new ModelItemCollection();

            foreach (var item in hiddenHere)
            {
                // Ancestors too, and this is the part that is easy to get wrong: clearing
                // the flag on a leaf does nothing while a branch above it is still hidden,
                // so the item stays invisible and the command looks broken.
                try
                {
                    foreach (var ancestor in item.AncestorsAndSelf)
                    {
                        set.Add(ancestor);
                    }
                }
                catch
                {
                    // A stale handle from a closed document. Skip it; the rest still work.
                }
            }

            if (set.Count > 0)
            {
                using (var transaction = document.BeginTransaction("First person: unhide"))
                {
                    document.Models.SetHidden(set, false);
                    transaction.Commit();
                }
            }

            hiddenHere.Clear();
            DepthPick.Invalidate();
            SectionOverlay.RequestRedraw();

            return count == 1
                ? "Restored 1 hidden element."
                : "Restored " + count.ToString(CultureInfo.CurrentCulture) + " hidden elements.";
        }
        catch (Exception ex)
        {
            return "Unhide failed: " + ex.Message;
        }
    }

    /// <summary>
    /// Steps to the element behind the current one and selects it. +1 for Tab, -1 for
    /// Shift+Tab.
    /// </summary>
    public static string CycleDepth(int direction)
    {
        try
        {
            var document = Autodesk.Navisworks.Api.Application.ActiveDocument;
            if (document is null)
            {
                return "No active document.";
            }

            var item = DepthPick.Step(direction);
            if (item is null)
            {
                document.CurrentSelection.Clear();
                return "Nothing under the crosshair.";
            }

            var selection = new ModelItemCollection();
            selection.Add(item);
            document.CurrentSelection.CopyFrom(selection);

            // The position is the whole point of the feature - without it there is no way
            // to tell "there is nothing deeper" from "Tab did not register".
            var position = (DepthPick.Index + 1).ToString(CultureInfo.CurrentCulture)
                         + "/" + DepthPick.Count.ToString(CultureInfo.CurrentCulture);

            return position + "  " + Describe(item);
        }
        catch (Exception ex)
        {
            return "Tab failed: " + ex.Message;
        }
    }

    /// <summary>
    /// Selects what the crosshair is pointing at. Returns a one-line status.
    ///
    /// Two things make this more than a pick.
    ///
    /// A LIVE TAB CYCLE WINS. If the user has tabbed past the insulation onto the pipe, the
    /// click that follows must keep the pipe. Re-picking would hand back the frontmost item
    /// and undo the Tab, which is the one thing a confirming click must never do. The cycle
    /// dies on the next camera write, so this only applies while the crosshair has not
    /// moved since the Tab.
    ///
    /// CTRL ADDS, exactly as it does in Navisworks itself: Ctrl+click a further element and
    /// both stay selected, Ctrl+click a selected one and it drops out. Hide, isolate and
    /// copy all act on the selection, so this is what makes them work on a set rather than
    /// on one element at a time.
    /// </summary>
    /// <param name="addToSelection">Ctrl is held: add or toggle rather than replace.</param>
    public static string SelectUnderCrosshair(bool addToSelection = false)
    {
        try
        {
            var document = Autodesk.Navisworks.Api.Application.ActiveDocument;
            if (document is null)
            {
                return "No active document.";
            }

            var fromCycle = DepthPick.Current;
            var item = fromCycle ?? PickUnderCrosshair();
            if (item is null)
            {
                // Ctrl means "add to what I have". Finding nothing under the crosshair is
                // not a reason to throw the set away - that would make one stray click on
                // empty space cost the user every element they had gathered.
                if (!addToSelection)
                {
                    document.CurrentSelection.Clear();
                }

                return "Nothing under the crosshair.";
            }

            var selection = new ModelItemCollection();
            var removed = false;

            if (addToSelection)
            {
                // Rebuilt rather than mutated: the clicked item is dropped by being skipped
                // on the way through, so this needs nothing from the collection API beyond
                // Add - and the live SelectedItems view is never modified while it is being
                // read.
                var existing = document.CurrentSelection.SelectedItems;
                if (existing is not null)
                {
                    foreach (var already in existing)
                    {
                        if (SameItem(already, item))
                        {
                            removed = true;
                            continue;
                        }

                        selection.Add(already);
                    }
                }
            }

            if (!removed)
            {
                selection.Add(item);
            }

            document.CurrentSelection.CopyFrom(selection);

            var count = selection.Count;
            var prefix = removed
                ? "Removed: "
                : fromCycle is not null
                    ? "Selected (Tab " + (DepthPick.Index + 1).ToString(CultureInfo.CurrentCulture)
                      + "/" + DepthPick.Count.ToString(CultureInfo.CurrentCulture) + "): "
                    : "Selected: ";

            var suffix = count > 1
                ? "   " + count.ToString(CultureInfo.CurrentCulture) + " selected"
                : string.Empty;

            if (removed || count > 1)
            {
                return prefix + Describe(item) + suffix;
            }

            var id = FindIdentifier(item);
            return id is null
                ? prefix + Describe(item)
                : prefix + Describe(item) + "   " + id.Value.Label + ": " + id.Value.Value;
        }
        catch (Exception ex)
        {
            return "Select failed: " + ex.Message;
        }
    }

    /// <summary>
    /// Duplicate test for two ModelItem handles.
    ///
    /// These are wrappers over native handles, so two different wrappers can describe the
    /// same node - which is routine here, because the item just picked and the item already
    /// in the selection came from different calls. Reference equality alone would let
    /// Ctrl+click add the same element to the set again instead of removing it.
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

    /// <summary>
    /// Copies the element id of the item under the crosshair to the clipboard - just the
    /// id, on its own, with no name, label or trailing newline.
    ///
    /// Falls back to a full property dump only when no recognisable id is present, so an
    /// unusual exporter's own scheme is still reachable.
    /// </summary>
    public static string CopyIdentityToClipboard()
    {
        try
        {
            var item = PickUnderCrosshair();
            if (item is null)
            {
                return "Nothing under the crosshair.";
            }

            var id = FindIdentifier(item);

            // The clipboard gets the BARE VALUE and nothing else - no name, no label, no
            // trailing newline. Whatever is copied here is about to be pasted into a
            // schedule cell, a search box or a script, and every one of those wants
            // "31085041", not "Compound Ceiling\r\nElement: 31085041".
            //
            // The name and the label still reach the user, but on screen where they can be
            // read and discarded, rather than in the payload where they have to be edited
            // out by hand.
            if (id is not null)
            {
                System.Windows.Forms.Clipboard.SetText(id.Value.Value);
                return "Copied  " + id.Value.Value + "   " + Describe(item);
            }

            // No recognisable id. Falling back to the whole property set is still better
            // than copying nothing, because it keeps an unusual exporter's own scheme
            // reachable - but say so, so nobody pastes a page of text by surprise.
            var text = new StringBuilder();
            text.AppendLine(Describe(item));
            text.AppendLine("(no element id found - full properties below)");
            text.AppendLine();
            text.Append(DumpProperties(item));

            System.Windows.Forms.Clipboard.SetText(text.ToString());
            return "No id found - copied all properties for " + Describe(item);
        }
        catch (Exception ex)
        {
            return "Copy failed: " + ex.Message;
        }
    }

    /// <summary>Saves the current camera as a named viewpoint.</summary>
    public static string SaveViewpoint()
    {
        try
        {
            var document = Autodesk.Navisworks.Api.Application.ActiveDocument;
            if (document is null)
            {
                return "No active document.";
            }

            var name = "FPV " + DateTime.Now.ToString("HH:mm:ss", CultureInfo.CurrentCulture);
            var saved = new SavedViewpoint(document.CurrentViewpoint.CreateCopy())
            {
                DisplayName = name,
            };

            document.SavedViewpoints.AddCopy(saved);
            return "Saved viewpoint \"" + name + "\".";
        }
        catch (Exception ex)
        {
            return "Save viewpoint failed: " + ex.Message;
        }
    }

    /// <summary>
    /// VariantData.ToString() prefixes the CLR type, so an element id arrives as
    /// "Int32:701234". Nobody wants to read that; strip it back to the value.
    /// </summary>
    internal static string? StripTypePrefix(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }

        var colon = text!.IndexOf(':');
        if (colon <= 0 || colon > 12 || colon == text.Length - 1)
        {
            return text;
        }

        for (var i = 0; i < colon; i++)
        {
            if (!char.IsLetterOrDigit(text[i]))
            {
                return text;
            }
        }

        return text.Substring(colon + 1);
    }

    private static string Describe(ModelItem item)
    {
        var name = string.IsNullOrWhiteSpace(item.DisplayName) ? "(unnamed)" : item.DisplayName;
        var type = item.ClassDisplayName;

        // The class display name can be very long on a federated model, and the whole
        // line has to fit across the viewport next to the crosshair.
        if (string.IsNullOrWhiteSpace(type) || name.Length + type.Length > 44)
        {
            return name;
        }

        return name + "  [" + type + "]";
    }

    /// <summary>
    /// Finds the exporter's identifier by scanning the categories rather than asking for
    /// one constant. Revit, AutoCAD and IFC all name this differently, and the scan also
    /// survives a localised Navisworks where the display names are translated.
    /// </summary>
    private static (string Label, string Value)? FindIdentifier(ModelItem item)
    {
        try
        {
            foreach (var category in item.PropertyCategories)
            {
                var categoryName = (category.Name ?? string.Empty) + "|" + (category.DisplayName ?? string.Empty);
                var isElementId = categoryName.IndexOf("ElementId", StringComparison.OrdinalIgnoreCase) >= 0
                               || categoryName.IndexOf("Element ID", StringComparison.OrdinalIgnoreCase) >= 0
                               || categoryName.IndexOf("EntityHandle", StringComparison.OrdinalIgnoreCase) >= 0
                               || categoryName.IndexOf("Entity Handle", StringComparison.OrdinalIgnoreCase) >= 0;

                foreach (var property in category.Properties)
                {
                    var propertyName = (property.Name ?? string.Empty) + "|" + (property.DisplayName ?? string.Empty);

                    var looksLikeId = isElementId
                        || propertyName.IndexOf("ElementId", StringComparison.OrdinalIgnoreCase) >= 0
                        || propertyName.IndexOf("GlobalId", StringComparison.OrdinalIgnoreCase) >= 0
                        || propertyName.Equals("GUID|GUID", StringComparison.OrdinalIgnoreCase);

                    if (!looksLikeId)
                    {
                        continue;
                    }

                    var value = SafeText(property);
                    if (!string.IsNullOrWhiteSpace(value))
                    {
                        var label = string.IsNullOrWhiteSpace(category.DisplayName)
                            ? "Id"
                            : category.DisplayName;

                        // Trimmed because the value goes to the clipboard verbatim, and
                        // some exporters pad theirs.
                        return (label, value!.Trim());
                    }
                }
            }
        }
        catch
        {
            // Fall through to "not found" - never let identity lookup break navigation.
        }

        return null;
    }

    private static string DumpProperties(ModelItem item)
    {
        var text = new StringBuilder();
        try
        {
            foreach (var category in item.PropertyCategories)
            {
                text.AppendLine("[" + category.DisplayName + "]  (" + category.Name + ")");
                foreach (var property in category.Properties)
                {
                    var value = SafeText(property);
                    if (value is not null)
                    {
                        text.AppendLine("    " + property.DisplayName + " = " + value);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            text.AppendLine("(property dump stopped: " + ex.Message + ")");
        }

        return text.ToString();
    }

    /// <summary>
    /// Reads a property as text. Some properties genuinely throw, and Autodesk support has
    /// advised checking the Is* flag before the matching To* conversion.
    /// </summary>
    private static string? SafeText(DataProperty property)
    {
        try
        {
            var value = property?.Value;
            if (value is null)
            {
                return null;
            }

            if (value.IsDisplayString)
            {
                return value.ToDisplayString();
            }

            if (value.IsIdentifierString)
            {
                return value.ToIdentifierString();
            }

            if (value.IsDateTime)
            {
                return value.ToDateTime().ToString("s", CultureInfo.InvariantCulture);
            }

            return StripTypePrefix(value.ToString());
        }
        catch
        {
            return null;
        }
    }
}
