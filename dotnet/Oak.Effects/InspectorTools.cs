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
            Notify(nameof(InspectorQuery),nameof(ShowMasks),nameof(ShowText),nameof(ShowVector),nameof(ShowSolid));
            Notify(nameof(VisibleTransforms),nameof(VisibleFilters),nameof(VisibleStack));
        }
    }
    bool MatchField(string text) => text.Contains(query.Trim(),StringComparison.OrdinalIgnoreCase);
    public bool ShowMasks => MatchField("Mask feather invert rectangle ellipse polygon pen 蒙版 羽化 反转 矩形 椭圆 多边形 钢笔");
    public bool ShowText => IsText && MatchField("Text font family size color alignment spacing line height stroke glow background animation 文字 文本 字体 字号 颜色 对齐 字距 行高 描边 发光 背景 动画 " + Caption);
    public bool ShowSolid => IsSolid && MatchField("Solid color RGBA 纯色 颜色 " + SolidHex);
    public bool ShowVector => IsVector && MatchField("Vector shape Bézier vertices path 矢量 形状 贝塞尔 顶点 路径");
    readonly HashSet<(string Scene,ulong Node,int Slot,string Type)> collapsed = [];
    bool MatchChannel(Channel c) => MatchField(c.Name) || MatchField(c.Spec.Id);
    public IEnumerable<Channel> VisibleTransforms => TransformRows.Where(MatchChannel);
    public IEnumerable<Channel> VisibleFilters => FilterRows.Where(MatchChannel);
    public IEnumerable<EffectRow> VisibleStack => Stack.Where(r => MatchField(r.Name) ||
        r.Inputs.Any(i => MatchField(i.Label) || MatchField(i.Key)) || r.Colors.Any(c => MatchField(c.Key) || MatchField(c.Value)) || (r.Colors.Count > 0 && MatchField("Color 颜色")));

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
