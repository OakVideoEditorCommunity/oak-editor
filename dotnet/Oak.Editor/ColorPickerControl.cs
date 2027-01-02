using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Oak.Application;

internal sealed class ParameterColorPicker : StackPanel
{
    private readonly Slider[] sliders = new Slider[4];
    private readonly TextBlock[] readouts = new TextBlock[4];
    private readonly TextBox hex = new() { Width = 150 };
    private readonly TextBlock hexError = new()
    {
        Text = Labels.Translate("parameter.color_hex_invalid",
            Labels.Chinese ? "请输入 #RRGGBB 或 #RRGGBBAA" : "Expected #RRGGBB or #RRGGBBAA"),
        Foreground = Brushes.IndianRed, IsVisible = false
    };
    private readonly CheckerSwatch swatch = new(), preview = new();
    private readonly Popup popup;
    private RgbaColor committed, draft;
    private bool syncing, hexDirty;

    /// <summary>Connect swatch, numeric and hexadecimal input to one color draft.</summary>
    internal ParameterColorPicker(RgbaColor color, string? caption = null)
    {
        committed = draft = color;
        swatch.Color = committed;
        preview.Color = draft;
        Orientation = Orientation.Horizontal;
        SwatchButton = new Button
        {
            Width = 44, Height = 30, Padding = new Thickness(2), Content = swatch
        };
        if (caption != null)
        {
            SwatchButton.Width = double.NaN;
            SwatchButton.Content = null;
            SwatchButton.Content = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 5,
                Children = { swatch, new TextBlock { Text = caption, VerticalAlignment = VerticalAlignment.Center } }
            };
        }
        string colorPickerName = caption ?? Labels.Translate("parameter.color_picker_swatch",
            Labels.Chinese ? "颜色选择器" : "Color picker");
        AutomationProperties.SetName(SwatchButton, colorPickerName);
        ToolTip.SetTip(SwatchButton, colorPickerName);

        var body = new StackPanel { Spacing = 8, MinWidth = 260 };
        string[] names = ["R", "G", "B", "A"];
        double[] values = [draft.R, draft.G, draft.B, draft.A];
        for (int i = 0; i < sliders.Length; i++)
        {
            int channel = i;
            var slider = new Slider
            {
                Minimum = 0, Maximum = 1, Value = values[i], Width = 170,
                SmallChange = .01, TickFrequency = .01
            };
            AutomationProperties.SetName(slider, names[i]);
            sliders[i] = slider;
            readouts[i] = new TextBlock { Width = 38, Text = ChannelText(values[i]) };
            slider.ValueChanged += (_, _) =>
            {
                if (syncing || !IsEffectivelyEnabled) return;
                draft = WithChannel(draft, channel, slider.Value);
                SyncDraft();
                if (popup?.IsOpen == true) ColorPreview?.Invoke(draft);
            };
            // One gesture is one undo step. Do not quantize the other
            // channels through the 8-bit hexadecimal display on release.
            slider.AddHandler(PointerReleasedEvent, (_, e) =>
            {
                if (e.InitialPressMouseButton == MouseButton.Left) Commit(false);
            }, Avalonia.Interactivity.RoutingStrategies.Bubble, true);
            slider.AddHandler(KeyUpEvent, (_, e) =>
            {
                if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown)
                    Commit(false);
            }, Avalonia.Interactivity.RoutingStrategies.Bubble, true);
            body.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 6,
                Children = { new TextBlock { Text = names[i], Width = 12 }, slider, readouts[i] }
            });
        }
        AutomationProperties.SetName(hex, Labels.Translate("parameter.color_hex",
            Labels.Chinese ? "十六进制 RGBA" : "Hex RGBA"));
        hex.TextChanging += (_, _) =>
        {
            if (syncing || !IsEffectivelyEnabled) return;
            hexDirty = true;
            if (InspectorColorMath.TryParseHex(hex.Text, out var color))
            {
                draft = color;
                hexError.IsVisible = false;
                syncing = true;
                try
                {
                    SyncChannels();
                    preview.Color = draft;
                }
                finally { syncing = false; }
            }
            else hexError.IsVisible = true;
        };
        body.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { preview, hex }
        });
        body.Children.Add(hexError);
        EyedropperButton = new Button
        {
            Content = Labels.Translate("parameter.eyedropper", Labels.Chinese ? "从查看器取色" : "Eyedropper"),
            HorizontalAlignment = HorizontalAlignment.Stretch, IsEnabled = false
        };
        AutomationProperties.SetName(EyedropperButton,
            Labels.Translate("parameter.eyedropper", Labels.Chinese ? "从查看器取色" : "Eyedropper"));
        ToolTip.SetTip(EyedropperButton, Labels.Translate("parameter.eyedropper_hint",
            Labels.Chinese ? "在素材或序列查看器中取色，按 Esc 取消" : "Pick from the source or sequence viewer · Esc cancels"));
        body.Children.Add(EyedropperButton);
        body.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                Commit();
                e.Handled = true;
                return;
            }
            if (e.Key != Key.Escape) return;
            popup!.IsOpen = false;
            e.Handled = true;
        };
        popup = new Popup
        {
            PlacementTarget = SwatchButton, Placement = PlacementMode.Bottom, IsLightDismissEnabled = true,
            Child = new Border
            {
                Background = Panels.Surface, BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1),
                Padding = new Thickness(10), Child = body
            }
        };
        Children.Add(SwatchButton);
        Children.Add(popup);
        EyedropperButton.Click += (_, _) =>
        {
            if (!IsEffectivelyEnabled || !EyedropperButton.IsEnabled) return;
            popup.IsOpen = false;
            EyedropperRequested?.Invoke();
        };
        SwatchButton.Click += (_, _) =>
        {
            if (!IsEffectivelyEnabled) return;
            if (popup.IsOpen)
            {
                popup.IsOpen = false;
                return;
            }
            draft = committed;
            hexError.IsVisible = false;
            SyncDraft();
            popup.IsOpen = true;
        };
        popup.Opened += (_, _) => hex.Focus();
        popup.Closed += (_, _) =>
        {
            ColorPreview?.Invoke(null);
            draft = committed;
            hexError.IsVisible = false;
            SyncDraft();
        };
        SyncDraft();
    }

    internal Button SwatchButton { get; }
    internal Button EyedropperButton { get; }
    internal event Action<RgbaColor?>? ColorPreview;
    internal event Action<RgbaColor>? ColorCommitted;
    internal event Action? EyedropperRequested;

    internal bool EyedropperEnabled
    {
        get => EyedropperButton.IsEnabled;
        set => EyedropperButton.IsEnabled = value;
    }

    internal RgbaColor Value
    {
        get => committed;
        set
        {
            committed = value;
            swatch.Color = committed;
            if (popup.IsOpen) return;
            draft = committed;
            SyncDraft();
        }
    }

    /// <summary>Publish the current color through the parameter callback.</summary>
    private void Commit(bool fromHex = true)
    {
        if (!IsEffectivelyEnabled) return;
        string text = hex.Text?.Trim() ?? "";
        if (fromHex && hexDirty)
        {
            if (!InspectorColorMath.TryParseHex(text, out var color))
            {
                hexError.IsVisible = true;
                return;
            }
            draft = color;
        }
        committed = draft;
        swatch.Color = committed;
        hexDirty = false;
        ColorCommitted?.Invoke(committed);
    }

    /// <summary>Refresh text and preview controls from the same draft.</summary>
    private void SyncDraft()
    {
        syncing = true;
        hexDirty = false;
        hexError.IsVisible = false;
        try
        {
            SyncChannels();
            preview.Color = draft;
            hex.Text = InspectorColorMath.FormatHex(draft);
        }
        finally { syncing = false; }
    }

    /// <summary>Update channel controls without feeding changes back recursively.</summary>
    private void SyncChannels()
    {
        double[] values = [draft.R, draft.G, draft.B, draft.A];
        for (int i = 0; i < sliders.Length; i++)
        {
            sliders[i].Value = values[i];
            readouts[i].Text = ChannelText(values[i]);
        }
    }

    /// <summary>Replace one component while preserving the remaining channels.</summary>
    private static RgbaColor WithChannel(RgbaColor color, int channel, double value) => channel switch
    {
        0 => color with { R = value },
        1 => color with { G = value },
        2 => color with { B = value },
        _ => color with { A = value }
    };

    /// <summary>Format one component for direct entry.</summary>
    private static string ChannelText(double value) => value.ToString("0.00", CultureInfo.InvariantCulture);

    private sealed class CheckerSwatch : Control
    {
        private static readonly IBrush Light = Brush.Parse("#E8E8E8"), Dark = Brush.Parse("#C0C0C0");
        private RgbaColor color;

        /// <summary>Bind a checkerboard swatch to the current alpha value.</summary>
        internal CheckerSwatch()
        {
            Width = 36;
            Height = 22;
        }

        internal RgbaColor Color
        {
            get => color;
            set
            {
                color = value;
                InvalidateVisual();
            }
        }

        /// <summary>Paint transparency behind the selected color.</summary>
        public override void Render(DrawingContext context)
        {
            const double cell = 6;
            for (int y = 0; y < Math.Ceiling(Bounds.Height / cell); y++)
            for (int x = 0; x < Math.Ceiling(Bounds.Width / cell); x++)
                context.FillRectangle((x + y) % 2 == 0 ? Light : Dark,
                    new Rect(x * cell, y * cell, cell, cell));
            context.FillRectangle(new SolidColorBrush(MediaColor(color)), new Rect(Bounds.Size));
        }

        /// <summary>Convert normalized picker values to the display brush format.</summary>
        private static Color MediaColor(RgbaColor value) => Avalonia.Media.Color.FromArgb(
            Channel(value.A), Channel(value.R), Channel(value.G), Channel(value.B));

        /// <summary>Quantize a display channel to a byte.</summary>
        private static byte Channel(double value) =>
            (byte)Math.Round(Math.Clamp(value, 0, 1) * 255, MidpointRounding.AwayFromZero);
    }
}
