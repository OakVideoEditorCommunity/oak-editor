using Avalonia;

namespace OakEffects;

// Use the same screen-space click tolerance in the clip and composition graphs.
internal static class GraphMotion
{
    internal static bool Started(Point press, Point current) => ((Vector)(current-press)).Length >= 4;

    internal static Point Position(Point anchor, Point press, Point current, double zoom = 1) =>
        new(anchor.X+(current.X-press.X)/zoom,anchor.Y+(current.Y-press.Y)/zoom);
}
