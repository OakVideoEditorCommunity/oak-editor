# Effects node graph

Open **Effects → Window → Node graph** or toggle it from the timeline toolbar. Drag the divider to resize the viewer and graph. Closing the graph restores the full viewer width.
Drag its tab out to view the graph and timeline side by side.

1. Select a layer. Press Ctrl+Space to focus the effects library. With the
   graph visible, click a filter or drag it onto the graph to create a
   connected layer. The original layer stays editable upstream.
2. To fork, drag the small output on the right to an empty area. The new
   branch starts disconnected from the composition output. Add filters
   or connect its output to another node. Drag to the final Output card
   to composite it directly.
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
rejected. Dragging a project composition into the graph nests a copy.
