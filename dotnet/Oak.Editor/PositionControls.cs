using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;

internal sealed partial class Workspace
{
    // Only use built-ins with known pixel origins. Do not reset
    // arbitrary OpenFX pairs, whose origin can be a corner or user-defined.
    private static bool HasPositionAxes(string type, string input) =>
        type.StartsWith("org.olivevideoeditor.Olive.", StringComparison.Ordinal) &&
        (input is "pos_in" or "position_in" or "anchor_in" or "radial_center_in"
            or "point0_in" or "point1_in" or "top_left_in" or "top_right_in" or "bottom_left_in" or "bottom_right_in" ||
         type == "org.olivevideoeditor.Olive.position" && input == "offset_in");

    private static string CenterLabel(int axis) => axis == 0
        ? Labels.Translate("avalonia.CenterHorizontal", Local("水平居中", "Center horizontally"))
        : Labels.Translate("avalonia.CenterVertical", Local("垂直居中", "Center vertically"));

    private WrapPanel PositionControls(string id, string label, bool locked, Action<int> center)
    {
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
        return new WrapPanel { Children = { Center(0), Center(1) } };
    }
}
