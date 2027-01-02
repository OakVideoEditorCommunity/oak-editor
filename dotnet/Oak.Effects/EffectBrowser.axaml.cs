using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Quercus;
using Oak.Application;
using System.Text.Json.Nodes;

namespace OakEffects;

public sealed partial class DockContent : UserControl
{
    public DockContent() => InitializeComponent();
}

public sealed record LibraryEffect(string Id,string Label,string Group,bool OpenFx)
{
    public string Star => EffectBrowser.Favorites.Contains(Id) ? "★" : "☆";
}
public sealed record EffectGroup(string Label,LibraryEffect[] Entries,bool Expanded);

public sealed partial class EffectBrowser : UserControl
{
    static string History => Path.Combine(OakPaths.Current.Config,"effects-library.json");
    static internal readonly HashSet<string> Favorites = [];
    static readonly List<string> Recent = [];
    static EffectBrowser()
    {
        if (App.Smoke || !File.Exists(History)) return;
        try
        {
            var data = JsonNode.Parse(File.ReadAllText(History))!;
            foreach (var item in data["favorites"]!.AsArray()) Favorites.Add(item!.GetValue<string>());
            foreach (var item in data["recent"]!.AsArray()) Recent.Add(item!.GetValue<string>());
        }
        catch (Exception e) { Console.Error.WriteLine(e.Message); }
    }

    internal void Used(string id)
    {
        Recent.Remove(id);
        Recent.Insert(0,id);
        if (Recent.Count > 20) Recent.RemoveRange(20,Recent.Count-20);
        SaveLibrary();
    }

    void Favorite(object? sender,RoutedEventArgs e)
    {
        if (sender is not Button {Tag:string id}) return;
        if (!Favorites.Add(id)) Favorites.Remove(id);
        SaveLibrary();
    }

    void SaveLibrary()
    {
        RefreshResults();
        if (App.Smoke) return;
        try
        {
            Directory.CreateDirectory(OakPaths.Current.Config);
            var data = new JsonObject { ["favorites"]=new JsonArray(), ["recent"]=new JsonArray() };
            foreach (string id in Favorites) data["favorites"]!.AsArray().Add((JsonNode)id);
            foreach (string id in Recent) data["recent"]!.AsArray().Add((JsonNode)id);
            File.WriteAllText(History,data.ToJsonString());
        }
        catch (Exception e) { Hint.Text = e.Message; }
    }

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
        Filter.ItemsSource = new[] { L.T("All effects"),L.T("Built-in effects"),"OpenFX",L.T("Starred effects"),L.T("Recent effects") };
        Filter.SelectedIndex = 0;
        PanelSearch.Attach(this, Search, () => Groups.GetVisualDescendants().OfType<Button>()
            .FirstOrDefault(b => b.IsEffectivelyVisible && b.Classes.Contains("flat")));
        Search.TextChanged += (_,_) => { ResultsScroll.Offset = default; RefreshResults(); };
        Filter.SelectionChanged += (_,_) => { ResultsScroll.Offset = default; RefreshResults(); };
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
            1 => !e.OpenFx, 2 => e.OpenFx, 3 => Favorites.Contains(e.Id), 4 => Recent.Contains(e.Id), _ => true
        }) && (Matches(e.Label) || Matches(e.Group) || Matches(e.Id)))
            .GroupBy(e => Filter.SelectedIndex == 4 ? L.T("Recent effects") : e.Group)
            .Select(g => new EffectGroup(g.Key,g.OrderBy(e => Filter.SelectedIndex == 4 ? Recent.IndexOf(e.Id) : 0).ThenBy(e => e.Label).ToArray(),text.Length != 0 || Filter.SelectedIndex >= 3))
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
