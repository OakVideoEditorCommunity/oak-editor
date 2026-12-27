using Avalonia.Controls;
using Avalonia.Interactivity;
using System.Globalization;
namespace OakEffects;

public sealed partial class ProjectDialog : Window
{
    readonly string command = "Settings";
    public ProjectDialog() => InitializeComponent();
    internal ProjectDialog(Editor vm, string operation) : this()
    {
        DataContext = vm;
        command = operation;
        Title = L.T(operation);
        LabelBox.Text = operation switch
        {
            "Settings" => vm.DocumentName,
            "Duplicate" => vm.DocumentName + " copy",
            _ => L.T("Untitled")
        };
        W.Text = vm.Width.ToString();
        H.Text = vm.Height.ToString();
        Rate.Text = vm.Fps.ToString(CultureInfo.InvariantCulture);
        LengthBox.Text = vm.Duration.ToString(CultureInfo.InvariantCulture);
    }
    void Cancel(object? s, RoutedEventArgs e) => Close();
    void Apply(object? s, RoutedEventArgs e)
    {
        try
        {
            ((Editor)DataContext!).SetComposition(LabelBox.Text!, int.Parse(W.Text!), int.Parse(H.Text!),
                double.Parse(LengthBox.Text!, CultureInfo.InvariantCulture), double.Parse(Rate.Text!, CultureInfo.InvariantCulture), command);
            Close();
        }
        catch (Exception ex) { Problem.Text = ex.Message; }
    }
}
