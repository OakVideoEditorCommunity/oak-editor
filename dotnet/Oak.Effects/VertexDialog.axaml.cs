using Avalonia.Controls;
using Avalonia.Interactivity;
using System.Globalization;
using System.Text.Json.Nodes;

namespace OakEffects;

public sealed class Vertex(JsonNode data, int index)
{
    public int Number => index + 1;
    public string X { get; set; } = data[0]!.ToString();
    public string Y { get; set; } = data[1]!.ToString();
    public string InX { get; set; } = data[2]!.ToString();
    public string InY { get; set; } = data[3]!.ToString();
    public string OutX { get; set; } = data[4]!.ToString();
    public string OutY { get; set; } = data[5]!.ToString();

    internal void Apply()
    {
        var values = new[] { X, Y, InX, InY, OutX, OutY };
        for (int i = 0; i < values.Length; i++)
            data[i] = double.Parse(values[i], CultureInfo.InvariantCulture);
    }
}

public record PathKey(string Label, Vertex[] Vertices);

public sealed partial class VertexDialog : Window
{
    readonly Editor? editor;
    readonly JsonNode? layer;
    public List<PathKey> Paths { get; } = [];
    public VertexDialog() => InitializeComponent();
    internal VertexDialog(Editor vm) : this()
    {
        editor = vm;
        layer = vm.Selected!.DeepClone();
        var shapes = layer["source"]!["vector"]!["shapes"]!.AsArray();
        for (int i = 0; i < shapes.Count; i++)
        {
            var contours = shapes[i]!["contours"]!.AsArray();
            for (int j = 0; j < contours.Count; j++)
                foreach (var key in contours[j]!["keys"]!.AsArray())
                {
                    var time = Editor.Seconds(key!["time"]!);
                    var label = $"Shape {i + 1}   /   Contour {j + 1}   /   {time:0.###} s";
                    var points = key["vertices"]!.AsArray().Select((v, n) => new Vertex(v!, n)).ToArray();
                    Paths.Add(new(label, points));
                }
        }
        DataContext = this;
        Picker.SelectedIndex = 0;
    }
    void Cancel(object? s, RoutedEventArgs e) => Close();
    internal void Commit()
    {
        foreach (var path in Paths)
            foreach (var point in path.Vertices)
                point.Apply();
        editor!.Edit(layers => layers[editor.Index] = layer!.DeepClone());
    }
    void Apply(object? s, RoutedEventArgs e)
    {
        try
        {
            Commit();
            Close();
        }
        catch (Exception ex) { Problem.Text = ex.Message; }
    }
}
