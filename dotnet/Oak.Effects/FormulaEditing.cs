using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Controls.Documents;

namespace OakEffects;

public sealed partial class NodeDialog
{
    static readonly string[] words = ["value", "valueAtTime(time)", "time", "wiggle(5, 10)",
        "loopOut()", "loop(2)", "random(0, 1)", "seedRandom(8, true)", "sin(time)",
        "cos(time)", "Math.PI", "Math.sin(time)", "Math.cos(time)"];

    static bool Identifier(char c) => char.IsLetterOrDigit(c) || c is '_' or '.';

    internal static (int Start,string? Word) Completion(string text,int caret)
    {
        int start = caret;
        while (start > 0 && Identifier(text[start-1])) start--;
        if (start == caret || caret < text.Length && Identifier(text[caret])) return (caret,null);
        var prefix = text[start..caret];
        return (start,words.FirstOrDefault(w => w.Length > prefix.Length && w.StartsWith(prefix,StringComparison.Ordinal)));
    }

    void EnableCompletion()
    {
        Input.TextChanged += (_,_) => Highlight();
        Input.PropertyChanged += (_,e) =>
        {
            if (e.Property == TextBox.CaretIndexProperty) Suggest();
        };
        Input.AddHandler(KeyDownEvent,(_,e) =>
        {
            if (e.Key != Key.Tab || e.KeyModifiers != KeyModifiers.None || !Suggestion.IsVisible) return;
            e.Handled = true;
            Complete(this,e);
        },Avalonia.Interactivity.RoutingStrategies.Tunnel);
        Highlight();
    }

    void Suggest()
    {
        var text = Input.Text ?? "";
        var (_, word) = Completion(text,Math.Min(text.Length,Input.CaretIndex));
        Suggestion.IsVisible = word != null;
        Suggestion.Content = word + "  ⇥";
    }

    void Highlight()
    {
        var text = Input.Text ?? "";
        Syntax.Inlines!.Clear();
        for (int i=0; i<text.Length;)
        {
            int start = i++;
            bool identifier = Identifier(text[start]);
            while (i<text.Length && Identifier(text[i]) == identifier) i++;
            Syntax.Inlines.Add(new Run(text[start..i]) { Foreground = !identifier ? Brushes.Silver :
                char.IsDigit(text[start]) ? Brushes.LightSalmon : i<text.Length && text[i]=='(' ?
                Brushes.LightSkyBlue : Brushes.Aquamarine });
        }
        Suggest();
    }

    void Insert(string value,int start,int end)
    {
        var text = Input.Text ?? "";
        if (text.Length + value.Length - (end-start) > Input.MaxLength) return;
        Input.Text = text[..start] + value + text[end..];
        Input.Focus();
        Input.SelectionStart = Input.SelectionEnd = Input.CaretIndex = start + value.Length;
    }

    void Complete(object? sender,RoutedEventArgs args)
    {
        var (start,word) = Completion(Input.Text ?? "",Input.CaretIndex);
        if (word != null) Insert(word,start,Input.CaretIndex);
    }

    void PickReference(object? sender,RoutedEventArgs args)
    {
        var menu = new ContextMenu();
        int start = Math.Min(Input.SelectionStart,Input.SelectionEnd);
        int end = Math.Max(Input.SelectionStart,Input.SelectionEnd);
        foreach (var layer in vm.PropertySources)
        {
            var group = new MenuItem { Header = layer };
            foreach (var channel in channels)
            {
                var field = new MenuItem { Header = L.T(channel.Name) };
                field.Click += (_,_) => Insert($"property({layer.Split(' ')[0]}, {channel.Id})",start,end);
                group.Items.Add(field);
            }
            menu.Items.Add(group);
        }
        menu.Open((Control)sender!);
    }
}
