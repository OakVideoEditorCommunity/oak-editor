using Avalonia.Controls;
using Avalonia.Interactivity;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OakEffects;

public sealed partial class LayerDialog : Window
{
    internal Editor? Editor
    {
        get; init;
    }
    public LayerDialog() => InitializeComponent();
    public LayerDialog(Editor editor) : this()
    {
        Editor = editor;
        Source.Text = editor.Selected!.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }
    void Cancel(object? sender, RoutedEventArgs e) => Close();
    void Apply(object? sender, RoutedEventArgs e)
    {
        try
        {
            Editor!.Edit(layers => layers[Editor.Index] = JsonNode.Parse(Source.Text ?? "")!.AsObject());
            Close();
        }
        catch (Exception ex) { Problem.Text = ex.Message; }
    }
}
