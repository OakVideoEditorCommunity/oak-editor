using Avalonia.Controls;
using Avalonia.Interactivity;

namespace OakEffects;

public sealed partial class Editor
{
    string query = "";
    public string InspectorQuery
    {
        get => query;
        set
        {
            if (query == (value ?? "")) return;
            query = value ?? "";
            Notify(nameof(InspectorQuery));
            Notify(nameof(VisibleTransforms),nameof(VisibleFilters),nameof(VisibleStack));
        }
    }
    bool MatchField(string text) => text.Contains(query.Trim(),StringComparison.OrdinalIgnoreCase);
    bool MatchChannel(Channel c) => MatchField(c.Name) || MatchField(c.Spec.Id);
    public IEnumerable<Channel> VisibleTransforms => TransformRows.Where(MatchChannel);
    public IEnumerable<Channel> VisibleFilters => FilterRows.Where(MatchChannel);
    public IEnumerable<EffectRow> VisibleStack => Stack.Where(r => MatchField(r.Name) ||
        r.Inputs.Any(i => MatchField(i.Label) || MatchField(i.Key)) || r.Colors.Keys.Any(MatchField));

    internal void ResetVisible(bool transform)
    {
        var fields = (transform ? VisibleTransforms : VisibleFilters)
            .Where(c => c.Editable && c.Spec.Id != "source_time").Select(c => c.Spec).ToArray();
        if (fields.Length == 0) return;
        EditParameters(ls =>
        {
            foreach (var field in fields) WriteProperty(ls[Index]!,field.Id,field.Default);
        });
    }
}

public sealed partial class EffectsView
{
    void ResetGroup(object? sender,RoutedEventArgs e) =>
        Change(() => vm.ResetVisible(sender is Button { Tag:"transform" }));
}
