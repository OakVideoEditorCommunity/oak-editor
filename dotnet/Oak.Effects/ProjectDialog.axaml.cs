using Avalonia.Controls;
using Avalonia.Interactivity;
using System.Globalization;
namespace OakEffects;

public sealed partial class ProjectDialog : Window
{
    readonly string command = "Settings";
    readonly Action<string,int,int,double,double>? create;
    internal ProjectDialog(Quercus.Sequence format, Action<string,int,int,double,double> create) : this()
    {
        this.create = create;
        Title = L.T("New composition");
        LabelBox.Text = L.T("Untitled");
        W.Text = format.Width.ToString();
        H.Text = format.Height.ToString();
        Rate.Text = ((double)format.FrameRate.Numerator / format.FrameRate.Denominator).ToString(CultureInfo.InvariantCulture);
        LengthBox.Text = "10";
    }
    public ProjectDialog()
    {
        InitializeComponent();
        Opened += (_, _) => { LabelBox.Focus(); LabelBox.SelectAll(); };
    }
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
            var width = int.Parse(W.Text!);
            var height = int.Parse(H.Text!);
            var seconds = double.Parse(LengthBox.Text!, CultureInfo.InvariantCulture);
            var fps = double.Parse(Rate.Text!, CultureInfo.InvariantCulture);
            if (create != null) create(LabelBox.Text!.Trim(), width, height, seconds, fps);
            else ((Editor)DataContext!).SetComposition(LabelBox.Text!, width, height, seconds, fps, command);
            Close();
        }
        catch (Exception ex) { Problem.Text = ex.Message; }
    }
}
