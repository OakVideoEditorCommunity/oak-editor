using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
namespace OakEffects;

public sealed partial class AssetsDialog : Window
{
    readonly Editor? editor;
    public AssetsDialog() => InitializeComponent();
    internal AssetsDialog(Editor vm) : this()
    {
        editor = vm;
        Offline.IsVisible = false;
        Reload();
    }
    internal AssetsDialog(ProjectFile project) : this()
    {
        LinkButton.IsVisible = UnlinkButton.IsVisible = false;
        Summary.Text = L.T("This project refers to local files. Only allow these paths if you trust the project. Offline projects can be relinked later.");
        List.ItemsSource = project.Media.Select(p => new MediaEntry(p.Key, p.Value, false)).ToList();
        Done.Content = L.T("Allow listed media");
    }
    void Reload()
    {
        int index = List.SelectedIndex;
        List.ItemsSource = editor!.Assets();
        List.SelectedIndex = Math.Max(0, index);
        if (List.ItemCount == 0)
            Summary.Text = L.T("No media in this project.");
    }
    void Finish(object? s, RoutedEventArgs e) => Close(true);
    void Skip(object? s, RoutedEventArgs e) => Close(false);
    void Unlink(object? s, RoutedEventArgs e)
    {
        if (List.SelectedItem is MediaEntry entry)
        {
            editor!.Unlink(entry.Key);
            Reload();
        }
    }
    async void Link(object? s, RoutedEventArgs e)
    {
        if (List.SelectedItem is not MediaEntry entry)
            return;
        try
        {
            var result = await StorageProvider.OpenFilePickerAsync(new()
            {
                Title = L.T("Relink ") + entry.Key
            });
            if (result.FirstOrDefault()?.TryGetLocalPath() is { } path)
            {
                editor!.Bind(entry.Key, path);
                Reload();
            }
        }
        catch (Exception ex) { Summary.Text = ex.Message; }
    }
}
