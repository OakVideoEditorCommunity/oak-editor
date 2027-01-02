using Avalonia.Controls;

namespace OakEffects;

public sealed partial class FlowPanel : UserControl
{
    public FlowPanel() => InitializeComponent();

    internal FlowPanel(EffectsView view) : this()
    {
        Board.Attach(view);
        Fork.Click += (_,_) => Board.Add(null);
        Merge.Click += (_,_) => Board.Add("Merge");
        Mix.Click += (_,_) => Board.Add("KeyMix");
        Send.Click += (_,_) => Board.ToggleOutput();
        Solo.Click += (_,_) => Board.Preview(Solo.IsChecked == true);
        Compare.Click+=(_,_)=>Board.Compare(Compare.IsChecked==true);
        All.Click += (_,_) => Board.Preview(false);
        Board.PreviewChanged = on => { Solo.IsChecked = on; Compare.IsChecked=view.Comparing; };
        ArrangeButton.Click += (_,_) => Board.ArrangeNodes();
        Fit.Click += (_,_) => Board.Fit();
        Expressions.Click += view.OpenNodes;
        DetachedFromVisualTree += (_,_) => Board.Preview(false);
        PropertyChanged += (_,e) =>
        {
            if (e.Property == IsVisibleProperty && !IsVisible) Board.Preview(false);
        };
    }
}
