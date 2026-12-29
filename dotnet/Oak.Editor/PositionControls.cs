using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;

internal sealed partial class Workspace
{
    // Only use built-ins with known pixel origins. Do not reset
    // arbitrary OpenFX pairs, whose origin can be a corner or user-defined.
    /// <summary>Detect parameters with independent horizontal and vertical coordinates.</summary>
    internal static bool HasPositionAxes(string type, string input) =>
        type.StartsWith("org.olivevideoeditor.Olive.", StringComparison.Ordinal) &&
        (input is "pos_in" or "position_in" or "anchor_in" or "radial_center_in"
            or "point0_in" or "point1_in" or "top_left_in" or "top_right_in" or "bottom_left_in" or "bottom_right_in" ||
         type == "org.olivevideoeditor.Olive.position" && input == "offset_in");

    /// <summary>Choose the centering caption for one axis.</summary>
    private static string CenterLabel(int axis) => axis == 0
        ? Labels.Translate("avalonia.CenterHorizontal", Local("水平居中", "Center horizontally"))
        : Labels.Translate("avalonia.CenterVertical", Local("垂直居中", "Center vertically"));

    /// <summary>Attach alignment actions to a position field.</summary>
    private WrapPanel PositionControls(string id, string label, bool locked, Action<int> center, Action<Point>? pick = null)
    {
        // Change one coordinate while preserving the other.
        Button Center(int axis)
        {
            var caption = CenterLabel(axis);
            var button = ActionButton(caption, () => center(axis));
            button.Tag = $"{id}:center:{axis}";
            button.IsEnabled = !locked;
            button.Padding = new Thickness(6, 3);
            button.Margin = new Thickness(0, 0, 4, 2);
            AutomationProperties.SetName(button, $"{label} · {caption}");
            return button;
        }
        var buttons = new WrapPanel { Children = { Center(0), Center(1) } };
        if (pick != null)
        {
            var button = ActionButton(Local("预览点选", "Pick in viewer"), () => BeginPointPick(pick));
            ToolTip.SetTip(button, Local("点击此按钮，再在序列预览中单击以设置 X 和 Y 坐标。按 Esc 取消。",
                "Click here, then click the sequence viewer to set X and Y. Press Esc to cancel."));
            button.Tag = id+":pick";
            button.IsEnabled = !locked;
            button.Padding = new Thickness(6,3);
            buttons.Children.Add(button);
        }
        return buttons;
    }
}

internal sealed partial class Workspace
{
    Action<Point>? pointPick;
    Avalonia.Input.Cursor? pointCursor, previousCursor;

    void BeginPointPick(Action<Point> apply)
    {
        EndEyedropper(false);
        transport.Stop();
        pointPick = apply;
        previousCursor = sequenceViewer.Cursor;
        sequenceViewer.Cursor = pointCursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Cross);
        status.Text = Local("点击序列预览选择坐标，Esc 取消", "Click the sequence viewer to pick a point · Esc cancels");
    }

    void EndPointPick()
    {
        if (pointPick == null) return;
        pointPick = null;
        sequenceViewer.Cursor = previousCursor;
        pointCursor?.Dispose();
        pointCursor = previousCursor = null;
        status.Text = "";
    }
}

internal sealed partial class Viewer
{
    internal bool TryViewerPoint(Avalonia.Input.PointerEventArgs e, out Point unit)
    {
        unit = default;
        if (!plane.IsEffectivelyVisible || plane.Bounds.Width<=0 || plane.Bounds.Height<=0 ||
            e.Source is not Visual origin || !Avalonia.VisualTree.VisualExtensions.GetSelfAndVisualAncestors(origin).Contains(this))
            return false;
        var p = e.GetPosition(plane);
        unit = new Point(p.X/plane.Bounds.Width,p.Y/plane.Bounds.Height);
        return unit.X is >=0 and <1 && unit.Y is >=0 and <1;
    }
}
