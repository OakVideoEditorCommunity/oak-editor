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
        Layers.SelectionChanged += (_,_) => Suggest();
        Channels.SelectionChanged += (_,_) => Suggest();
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

    internal (int Start, string? Word) ContextCompletion(string text, int caret)
    {
        var result = Completion(text, caret);
        if (result.Word != null || Layers.SelectedIndex < 0) return result;
        int start = caret;
        while (start > 0 && Identifier(text[start-1])) start--;
        if (start == caret || caret < text.Length && Identifier(text[caret])) return result;
        string prefix = text[start..caret];
        string source = vm.PropertySources[Layers.SelectedIndex].Split(' ')[0];
        if ("property".StartsWith(prefix, StringComparison.Ordinal) && Channels.SelectedIndex >= 0)
            return (start, $"property({source}, {channels[Channels.SelectedIndex].Id})");
        var channel = channels.FirstOrDefault(c => c.Id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
            L.T(c.Name).StartsWith(prefix, StringComparison.CurrentCultureIgnoreCase));
        if (channel == null) return result;
        var before = text[..start].TrimEnd();
        return (start, before.EndsWith(',') && before.LastIndexOf("property(", StringComparison.Ordinal) > before.LastIndexOf(')')
            ? channel.Id : $"property({source}, {channel.Id})");
    }

    void Suggest()
    {
        var text = Input.Text ?? "";
        var (_, word) = ContextCompletion(text,Math.Min(text.Length,Input.CaretIndex));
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
        var (start,word) = ContextCompletion(Input.Text ?? "",Input.CaretIndex);
        if (word != null) Insert(word,start,Input.CaretIndex);
    }

    int referenceStart, referenceEnd;
    readonly record struct ReferenceChoice(string Title, string Code)
    {
        public override string ToString() => Title;
    }

    void PickReference(object? sender, EventArgs args)
    {
        referenceStart = Math.Min(Input.SelectionStart, Input.SelectionEnd);
        referenceEnd = Math.Max(Input.SelectionStart, Input.SelectionEnd);
        ReferenceSearch.Text = "";
        RefreshReferences();
        ReferenceSearch.Focus();
    }

    void FilterReferences(object? sender, TextChangedEventArgs args)
    {
        if (vm != null) RefreshReferences();
    }

    void RefreshReferences()
    {
        string query = ReferenceSearch.Text?.Trim() ?? "";
        ReferenceMatches.ItemsSource = (from layer in vm.PropertySources
            from channel in channels
            let title = $"{layer}  /  {L.T(channel.Name)}"
            where title.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                channel.Id.Contains(query, StringComparison.OrdinalIgnoreCase)
            select new ReferenceChoice(title, $"property({layer.Split(' ')[0]}, {channel.Id})")).ToArray();
        ReferenceMatches.SelectedIndex = ReferenceMatches.ItemCount > 0 ? 0 : -1;
    }

    void ReferenceKey(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) ChooseReference(sender,e);
        else if (sender == ReferenceSearch && e.Key is Key.Down or Key.Up && ReferenceMatches.ItemCount > 0)
            ReferenceMatches.SelectedIndex = Math.Clamp(ReferenceMatches.SelectedIndex + (e.Key == Key.Down ? 1 : -1),
                0, ReferenceMatches.ItemCount - 1);
        else return;
        e.Handled = true;
    }

    void ChooseReference(object? sender, RoutedEventArgs args)
    {
        if (ReferenceMatches.SelectedItem is not ReferenceChoice choice) return;
        ReferenceButton.Flyout?.Hide();
        Insert(choice.Code, referenceStart, referenceEnd);
    }
}
