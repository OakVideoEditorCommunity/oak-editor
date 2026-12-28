using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Oak.Application;
using System.Text.Json.Nodes;

namespace OakEffects;

public sealed partial class EffectsView
{
    Action<Point>? pickingPoint;

    void PickCoordinates(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { Tag: {} target } || !vm.HasLayer) return;
        StopTitleSample();
        RevealPreview?.Invoke();
        vm.Playing = false;
        var version = vm.Version;
        var frame = vm.Frame;
        var selection = vm.Selection;
        pickingPoint = point =>
        {
            if (vm.Version != version || vm.Selection != selection || vm.Frame != frame) return;
            var matrix = target is Channel { Spec.Id: "x" } ? vm.ParentMatrix() : vm.LayerMatrix(vm.Index);
            if (!matrix.HasInverse) throw new InvalidOperationException(L.T("Cannot invert the layer transform"));
            var local = matrix.Invert().Transform(point);
            if (target is Channel channel)
            {
                string x = channel.Spec.Id, y = x == "x" ? "y" : "anchor_y";
                if (vm.TransformRows.Any(c => (c.Spec.Id==x || c.Spec.Id==y) && !c.Editable))
                    throw new InvalidOperationException(L.T("Controlled by an expression"));
                vm.Edit(ls => vm.WriteTransform(ls,new() { [x]=local.X, [y]=local.Y }));
            }
            else if (target is EffectInput input)
            {
                var source = vm.Selected!["source"] as JsonObject;
                var size = (source?.FirstOrDefault().Value as JsonObject)?["size"];
                int w = size?[0]?.GetValue<int>() ?? vm.Width, h = size?[1]?.GetValue<int>() ?? vm.Height;
                var center = EffectHandles.CenterOffset(input.Key,w,h);
                double x = local.X-w/2d+center.X, y = local.Y-h/2d+center.Y;
                vm.Edit(ls =>
                {
                    var fx = ls[vm.Index]!["effects"]![input.Effect]!;
                    if (input.Vector != null)
                        (fx["vectors"] ??= new JsonObject())[input.Key] = new JsonArray(x,y);
                    else
                    {
                        var values = fx["params"] ??= new JsonObject();
                        values[input.Key] = x;
                        values[input.Key=="x" ? "y" : "anchor_y"] = y;
                    }
                });
            }
        };
        ColorSampleArea.IsVisible = true;
        ColorSampleArea.Focus();
    }
}
