using Avalonia.Controls;
using Avalonia.Interactivity;
using Quercus;

namespace OakEffects;

public sealed partial class DockContent : UserControl
{
    public DockContent() => InitializeComponent();
}

public sealed record LibraryEffect(string Id,string Label,string Group,bool OpenFx);
public sealed record EffectGroup(string Label,LibraryEffect[] Entries,bool Expanded);

public sealed partial class EffectBrowser : UserControl
{
    LibraryEffect[] catalog = [];
    internal Action<Button>? DragSource;
    void PrepareDrag(object? sender, Avalonia.Interactivity.RoutedEventArgs args)
    {
        if (sender is not Button button || DragSource == null) return;
        button.Loaded -= PrepareDrag;
        DragSource(button);
    }
    internal Action<string>? Selected;
    public EffectBrowser()
    {
        InitializeComponent();
        Filter.ItemsSource = new[] { L.T("All effects"),L.T("Built-in effects"),"OpenFX" };
        Filter.SelectedIndex = 0;
        Search.TextChanged += (_,_) => RefreshResults();
        Filter.SelectionChanged += (_,_) => RefreshResults();
    }

    internal void SetCatalog(LibraryEffect[] entries)
    {
        catalog = entries;
        RefreshResults();
    }

    internal void RefreshResults()
    {
        string text = Search.Text?.Trim() ?? "";
        bool Matches(string value) => value.Contains(text,StringComparison.OrdinalIgnoreCase);
        var results = catalog.Where(e => (Filter.SelectedIndex switch
        {
            1 => !e.OpenFx, 2 => e.OpenFx, _ => true
        }) && (Matches(e.Label) || Matches(e.Group) || Matches(e.Id)))
            .GroupBy(e => e.Group)
            .Select(g => new EffectGroup(g.Key,g.OrderBy(e => e.Label).ToArray(),text.Length != 0))
            .ToArray();
        Hint.Text = results.Length > 0 ? L.Format("{0} effects · Select a layer and double-click an effect to apply",results.Sum(r => r.Entries.Length)) :
            Filter.SelectedIndex == 2 && !EditorSession.OpenFxEnabled ? L.T("OpenFX is disabled in this session") :
            Filter.SelectedIndex == 2 && !catalog.Any(e => e.OpenFx) ? L.T("No OpenFX filters registered") : L.T("No matching effects");
        Groups.ItemsSource = results;
    }

    void ApplyKey(object? sender,Avalonia.Input.KeyEventArgs e)
    {
        if (e.Key is not (Avalonia.Input.Key.Enter or Avalonia.Input.Key.Space)) return;
        e.Handled = true;
        Apply(sender,e);
    }

    void Apply(object? sender,RoutedEventArgs e)
    {
        if (sender is Button { Tag:string id }) Selected?.Invoke(id);
    }
}
