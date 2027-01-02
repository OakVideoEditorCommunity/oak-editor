using Avalonia.Controls;
using Avalonia.Interactivity;
using System.Text.Json.Nodes;

namespace OakEffects;

public sealed partial class EffectsView
{
    internal static JsonArray PortableStack(JsonArray stack)
    {
        if (stack.Count is < 1 or > 128) throw new InvalidDataException(L.T("Select 1–128 effects"));
        foreach (var effect in stack)
        {
            if (effect is not JsonObject fx || fx["type_id"] is not JsonValue ||
                fx["sources"] is JsonObject { Count: > 0 })
                throw new InvalidDataException(L.T("Presets require standalone effects without graph connections"));
        }
        return stack.DeepClone().AsArray();
    }

    async void SavePreset(object? sender, RoutedEventArgs args)
    {
        try
        {
            var stack = vm.Selected?["effects"] as JsonArray ?? new JsonArray();
            if (sender is Button { Tag: EffectRow row }) stack = new JsonArray(stack[row.Index]!.DeepClone());
            var json = PortableStack(stack).ToJsonString();
            if (await Destination("oakfx") is {} file) await File.WriteAllTextAsync(file,json);
        }
        catch (Exception e) { vm.Status = e.Message; }
    }

    async void LoadPreset(object? sender, RoutedEventArgs args)
    {
        try
        {
            var layer = vm.Selected;
            if (layer == null || await Pick(L.T("Apply preset…"),"*.oakfx") is not {} file) return;
            if (new FileInfo(file).Length > 4*1024*1024) throw new InvalidDataException("Preset > 4 MiB");
            var stack = PortableStack(JsonNode.Parse(await File.ReadAllTextAsync(file))!.AsArray());
            if (layer != vm.Selected) return;
            vm.Edit(ls =>
            {
                var effects = (ls[vm.Index]!["effects"] ??= new JsonArray()).AsArray();
                foreach (var fx in stack)
                {
                    if (fx!["type_id"]!.ToString()=="org.olivevideoeditor.Olive.perspective" &&
                        effects.Any(e=>e!["type_id"]!.ToString()==fx["type_id"]!.ToString()))
                        throw new InvalidOperationException(L.T("This layer already has a perspective plane"));
                    effects.Add(fx.DeepClone());
                }
            });
        }
        catch (Exception e) { vm.Status = e.Message; }
    }

    void ClearEffectKeys(object? sender,RoutedEventArgs args) => Change(() =>
    {
        if (sender is not Button { Tag: EffectRow row } || row.Index >= vm.Stack.Count ||
            !ReferenceEquals(vm.Stack[row.Index],row)) return;
        vm.Edit(ls => ls[vm.Index]!["effects"]![row.Index]!.AsObject().Remove("curves"));
    });

    void ResetEffect(object? sender,RoutedEventArgs args) => Change(() =>
    {
        if (sender is not Button { Tag: EffectRow row }) return;
        vm.Edit(ls =>
        {
            var stack = ls[vm.Index]!["effects"]!.AsArray();
            var old = stack[row.Index]!;
            var type = old["type_id"]!.ToString();
            const string prefix = "org.olivevideoeditor.Olive.";
            var fresh = NewEffect(type.StartsWith(prefix,StringComparison.Ordinal) ? type[prefix.Length..] : type,vm,0);
            foreach (var key in new[]{"sources","enabled","id","curves"})
                if (old[key] is {} value) fresh[key] = value.DeepClone();
            stack[row.Index] = fresh;
        });
    });
}
