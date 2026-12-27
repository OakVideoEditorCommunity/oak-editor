using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Oak.Application;
using Quercus;

internal sealed partial class Workspace
{
    private sealed class CaptionTiming : StackPanel
    {
        internal RadioButton Playhead { get; }
        internal RadioButton Custom { get; }
        internal CaptionField Start { get; }
        internal CaptionField Duration { get; }

        /// <summary>Bind timing controls to the playhead or an explicit elapsed time.</summary>
        internal CaptionTiming(Func<long> currentFrame, string prefix)
        {
            Spacing = 6;
            Playhead = new() { Content = Labels.UsePlayhead, GroupName = prefix, Tag = prefix + "-playhead" };
            Custom = new() { Content = Labels.Translate("ui.CaptionTiming.specify_time", "Specify time"), GroupName = prefix, Tag = prefix + "-custom" };
            Start = new(Labels.Translate("ui.CaptionTiming.start", "Start"), prefix + "-start");
            Duration = new(Labels.Translate("ui.CaptionTiming.duration", "Duration"), prefix + "-duration");
            Start.Live = () => Playhead.IsChecked == true ? currentFrame() : null;
            Start.UseCustom = () => Custom.IsChecked = true;
            Playhead.IsCheckedChanged += (_, _) =>
            {
                if (Playhead.IsChecked == true) Custom.IsChecked = false;
                Start.IsVisible = Playhead.IsChecked != true;
            };
            Custom.IsCheckedChanged += (_, _) =>
            {
                if (Custom.IsChecked == true)
                {
                    Playhead.IsChecked = false;
                    Start.IsVisible = true;
                    Start.Populate(currentFrame());
                }
            };
            Children.Add(new WrapPanel { Children = { Playhead, Custom } });
            Children.Add(Start);
            Children.Add(Duration);
        }

        /// <summary>Reset timing inputs for a fresh insertion.</summary>
        internal void Reset(Rational rate)
        {
            Start.Rate = Duration.Rate = rate;
            Playhead.IsChecked = true;
            Duration.Seconds.Text = "02";
            Duration.Minutes.Text = "0";
            Duration.Milliseconds.Text = "000";
        }
    }

    private sealed class CaptionField : Grid
    {
        internal Rational Rate { get; set; }
        internal Func<long?>? Live { get; set; }
        internal Action? UseCustom { get; set; }
        internal TextBox Minutes { get; }
        internal TextBox Seconds { get; }
        internal TextBox Milliseconds { get; }

        /// <summary>Create a minutes, seconds and milliseconds input group.</summary>
        internal CaptionField(string label, string prefix)
        {
            ColumnDefinitions = new("*,*,*");
            ColumnSpacing = 6;
            RowDefinitions = new("Auto,Auto,Auto");
            RowSpacing = 3;
            var title = new TextBlock { Text = label };
            SetColumnSpan(title, 3);
            Children.Add(title);
            // Create one elapsed-time component.
            TextBox Part(int column, string key, string unit)
            {
                var box = new TextBox { Tag = prefix + "-" + key, HorizontalAlignment = HorizontalAlignment.Stretch };
                AutomationProperties.SetName(box, $"{label} · {unit}");
                var name = new TextBlock { Text = unit, Foreground = Panels.Muted };
                SetColumn(name, column);
                SetRow(name, 1);
                SetColumn(box, column);
                SetRow(box, 2);
                Children.Add(name);
                Children.Add(box);
                return box;
            }
            Minutes = Part(0, "minutes", Labels.Translate("ui.CaptionTiming.min", "Min"));
            Seconds = Part(1, "seconds", Labels.Translate("ui.CaptionTiming.sec", "Sec"));
            Milliseconds = Part(2, "milliseconds", Labels.Translate("ui.CaptionTiming.ms", "Ms"));
        }

        // Read the live position at commit time. Never fall back to a previously
        // valid frame if the user clears a field or types an invalid value.
        internal string Text
        {
            get => Live?.Invoke()?.ToString() ??
                (CaptionClock.TryFrames(Minutes.Text, Seconds.Text, Milliseconds.Text, Rate, out int frames)
                    ? frames.ToString() : "");
            set
            {
                UseCustom?.Invoke();
                Populate(int.TryParse(value, out int frames) ? frames : -1);
            }
        }

        /// <summary>Populate elapsed fields from a sequence frame count.</summary>
        internal void Populate(long frames)
        {
            if (frames < 0 || frames > int.MaxValue)
            {
                Minutes.Text = Seconds.Text = Milliseconds.Text = "";
                return;
            }
            var parts = CaptionClock.Parts((int)frames, Rate);
            Minutes.Text = parts.Minutes.ToString(CultureInfo.InvariantCulture);
            Seconds.Text = parts.Seconds.ToString("D2", CultureInfo.InvariantCulture);
            Milliseconds.Text = parts.Milliseconds.ToString("D3", CultureInfo.InvariantCulture);
        }
    }
}
