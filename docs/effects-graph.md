# Effects node graph

Open **Effects → Window → Node graph** or toggle it from the timeline toolbar. Drag the divider to resize the viewer and graph. Closing the graph restores the full viewer width.
Drag its tab out to view the graph and timeline side by side.

1. Select a layer. Press Ctrl+Space to focus the library. Double-click a filter
   to apply it to the selected layer, or drag it onto a layer row or node.
   Drop on an image wire to insert a filter, or on empty space to create
   a disconnected node. Matte connections cannot be split.
2. Choose Fork to create a disconnected branch. Drag an output to another
   input or the final Output card to connect it. Release over empty space
   or press Escape to cancel.
3. Select a background, then Ctrl-click a foreground. Choose Merge or
   KeyMix. For KeyMix, connect a third image to the blue mask input.
   Green accepts the main image and amber accepts the foreground.
4. Right-click an input to disconnect it. Removing a foreground disables
   the merge until you reconnect it. The Toggle output command changes
   direct visibility without turning off other consumers.
5. Press 1 to view the selected node and 2 for the composition. This
   changes the viewer only. Double-click a nested composition to enter
   it, or another node to show the inspector.

Drag empty space to select a group, drag a card to move the selection,
use the middle button to pan, scroll to zoom and press F to fit.
The final output defaults to the right side of the panel. Click it to return to the composition viewer or drag it to save a custom position.
Auto layout saves a new arrangement. Delete removes selected layers.

## Timeline behavior

The graph shares layers, keyframes and undo history with the timeline.
Existing effect stacks appear inside their layer cards. The Expressions
button opens the original expression editor. The graph reads a layer
after transform and matte. Existing stack inputs using layer IDs retain
their pre-transform sampling. Timeline matte pairs remain adjacent and
are edited in the layer inspector. Connecting a later input can move
it below the consumer in the timeline. Cycles and invalid ordering are
rejected. Both the graph and the layer list use the same render plan. Moving a card
changes the saved layout without rebuilding the rendering session.

## Shared compositions

Dragging a project composition into the graph creates a reference. Precompose
also creates an editable project resource. Double-click to edit the resource.
Use Back to restore the parent, selected layer and playhead. Editing the
resource updates every linked instance. Duplicating a layer keeps its link.
To edit a separate version, duplicate the composition in the project bin
and insert the duplicate. Nested resources inside that duplicate remain shared.
Remove all references before deleting a composition.

The project stores the target ID on each linked layer and publishes an embedded
render snapshot for playback, mixing and export. Merge comparisons ignore
changes to those derived snapshots. Old inline compositions remain independent.
Use an editor and engine from the same revision when opening projects with
resource IDs.

## Effect inspection

The editor reads auxiliary port names from the composition engine and combines
them with parameter defaults. With node access, the assistant can inspect a
layer through `composition_effects` using the scene index and layer ID.
Inspection uses stored plugin parameters and does not instantiate OpenFX
plugins. Plugin inputs unsupported by the compositor are omitted.

The expression editor uses the Quercus expression service. Common AE syntax
uses the AEP parser. Layer lookups, selector variables and Oak-specific
operators also have a managed parser in Quercus.NET. This does not enable
arbitrary JavaScript execution.

## Editing multiple layers

Open each layer with its disclosure arrow. P, S, R, T and A isolate position,
scale, rotation, opacity and anchor tracks for the current layer. Shift toggles
a property group in the current view. U shows animated properties, and pressing
U twice includes edited values and expressions. E reveals effects. M reveals mask
paths, and pressing M twice includes feather and invert. Click an effect or mask
row to open the corresponding inspector controls.

Drag a box across expanded property rows to select keys. Drag a selected key
to move the set. The animation menu can align each track's first selected key
to the playhead while preserving the spacing on that track. Multi-layer paste
targets the original layers in the same composition and uses composition time.

The keyboard button on the timeline selects the shortcut preset. Oak uses
Ctrl+Y and Ctrl+Shift+Z for redo. The After Effects preset assigns Ctrl+Y to
a new solid. In Custom, choose a command, focus its shortcut button and press
a combination. These preferences stay on this machine.

Hover a property's key control for its edit behavior. A clock indicates a
static value, an empty diamond an animated property, and a filled diamond
a key on this frame. The scale lock preserves the existing X/Y ratio.

## Editing nodes

Right-click a card for grouping, alignment, distribution, bypass and node
properties. F2 opens the name, label color and comment dialog. Ctrl-click
selects individual cards in a group. Ctrl+D duplicates a selection. Ctrl+C
and Ctrl+V copy and paste within the current graph, reconnecting internal
ports to their copies. Shift-drag from an input to pick a different source,
or from the body of a source to connect an input.

Before / after shows the selected node at the same frame in both panes.
The left pane disables its effect stack and the right pane keeps it enabled
as authored. The comparison does not edit the project.

## Layers and animation

Use Ctrl (Command on macOS) to toggle individual layers, Shift for a range,
and Ctrl+A to select the filtered rows. F2 opens the layer's shared node
properties. Locking protects layer data during edits. Solo changes the preview.
The timeline context menu can copy the current basic property value to other
selected layers. Hold Alt while dragging to bypass snapping. Blue marks recent
preview requests. Green estimates retained frames from the byte budget and
recent frame sizes. The engine does not report actual per-frame residency.

Enable viewer overlays for transparency, safe areas, ruler ticks or a pair of
guides positioned as percentages. These marks are excluded from export. With
the pen mask tool, click to add points, Backspace to undo the last point,
click the first point to close, Enter for an open stroke or Escape to cancel.
Right-click a vertex to change its tangent type.

Choose overlay in the animation tools to compare animated properties on the
active layer. The active curve remains editable. Both value and speed graphs
use displayed units on a shared scale. Right-click keys for interpolation,
value and velocity controls.

## Library and inspector

Star effects in the library. The recent list keeps up to twenty entries.
Save a single effect or the stack as an .oakfx file and apply it to append
a copy including its keyframes. External graph connections must be resolved
separately. Presets are limited to 128 effects and imports to 4 MiB. The
inspector search matches basic channels, effect names and their inputs.
Resetting visible basic values respects animation at the current frame.
Resetting an entire effect removes its keys. Set OAK_DEVELOPER=1 before
starting the editor to expose the raw layer JSON editor.

In the expression editor, Tab accepts a suggested completion. Use the target
button to insert a property reference at the caret or replace selected text.
The syntax preview is a reading aid. Build validates the expression.

## Project browser

F2 renames a selected composition or sequence. Ctrl+Shift+R opens the file
locator for one selected media item. Delete uses the existing removal checks.
The composition context menu lists direct uses by parent composition and
timeline clip. Replacement updates all matching links in the chosen parent,
or one chosen clip. Duplicate with nested compositions creates one copy per
reachable composition, preserving shared children within the copy. Both
trees continue to use the same source footage.
