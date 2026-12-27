using Avalonia.Controls;
using Avalonia.Interactivity;

namespace OakEffects;

public sealed partial class DiscardDialog : Window
{
    public DiscardDialog() => InitializeComponent();
    void Discard(object? s, RoutedEventArgs e) => Close(true);
    void Keep(object? s, RoutedEventArgs e) => Close(false);
}
