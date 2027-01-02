using Avalonia;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Input;
using Oak.Application;

namespace OakEffects;

public sealed partial class EffectsView
{
    Action<RgbaColor?>? pickingTitle;
    sealed record Sample(Point Unit, long Version, int Frame, int Epoch);
    Sample? titleSample;

    internal static bool IsColorVector(string name, JsonArray values) =>
        values.Count is 3 or 4 && name.Contains("color",StringComparison.OrdinalIgnoreCase);

    void ColorInputsChanged(object? sender, EventArgs args)
    {
        if (sender is not StackPanel panel) return;
        panel.Children.Clear();
        if (panel.DataContext is not EffectRow row || vm.Selected?["effects"] is not JsonArray stack ||
            row.Index >= stack.Count) return;
        RampStops? stops=null;
        if (row.Stops is {} dataStops)
        {
            stops=new RampStops(dataStops,row.RampMode,
                (slot,at,color)=>Change(()=>vm.EditStop(row,slot,at,color)),
                (picker,apply)=>PickCompositionColor(sample=>{
                    if (sample is {} c) apply(picker.Value=EyedropperColorMath.SdrSrgbToAcesCg(c.R,c.G,c.B,c.A));
                }),(stop,color)=> {
                    string key=RampStops.ColorKey(stop.Slot);
                    string position=RampStops.Position(stop.Slot);
                    if (!color) return EffectKeyButton(row.Index,position,()=>vm.ToggleEffect(row.Index,position,stop.At));
                    return EffectKeyButton(row.Index,key,()=>{
                        var c=dataStops.Single(s=>s.Slot==stop.Slot).Color;
                        vm.ToggleColor(row.Index,key,new JsonArray(c.R,c.G,c.B,c.A));
                    },true);
                });
            panel.Children.Add(stops);
        }
        foreach (var (name,label) in row.Colors)
        {
            if (row.Vectors[name] is not JsonArray data) continue;
            double Read(int i) => double.Parse(data[i]!.ToString(),System.Globalization.CultureInfo.InvariantCulture);
            var picker = new ParameterColorPicker(new(Read(0),Read(1),Read(2),data.Count==4 ? Read(3) : 1))
                { EyedropperEnabled=true };
            void Apply(RgbaColor color)
            {
                var channels = new JsonArray(color.R,color.G,color.B);
                if (data.Count==4) channels.Add((JsonNode)color.A);
                Change(() => vm.EditColor(row,name,channels));
                stops?.Endpoint(name=="color0_in" ? -1 : -2,color);
            }
            picker.ColorPreview += color =>
            {
                if (color is not {} c) { EndDraft(picker); return; }
                if (row.Index >= vm.Stack.Count || vm.Stack[row.Index] != row) return;
                PreviewDraft(picker,ls =>
                {
                    var channels = new JsonArray(c.R,c.G,c.B);
                    if (data.Count==4) channels.Add((JsonNode)c.A);
                    vm.WriteFxVector(ls[vm.Index]!["effects"]![row.Index]!,name,channels);
                });
            };
            picker.ColorCommitted += color => { EndDraft(picker); Apply(color); };
            picker.EyedropperRequested += () => PickCompositionColor(sample =>
            {
                if (sample is {} c) Apply(picker.Value = EyedropperColorMath.SdrSrgbToAcesCg(c.R,c.G,c.B,c.A));
            });
            panel.Children.Add(new StackPanel
            {
                Orientation=Avalonia.Layout.Orientation.Horizontal, Spacing=8,
                Children={ new TextBlock { Text=label,
                    VerticalAlignment=Avalonia.Layout.VerticalAlignment.Center }, picker,
                    EffectKeyButton(row.Index,name,()=>vm.ToggleColor(row.Index,name,row.Vectors[name]!.AsArray()),true) }
            });
        }
    }

    void SetupTitleColors()
    {
        var solid = new ParameterColorPicker(default) { EyedropperEnabled = true };
        SolidPicker.Content = solid;
        void RefreshSolid()
        {
            if (vm.IsSolid && InspectorColorMath.TryParseHex(vm.SolidHex, out var color)) solid.Value = color;
        }
        void ApplySolid(RgbaColor color)
        {
            if (!vm.IsSolid) return;
            var hex = InspectorColorMath.FormatHex(color, true);
            if (hex == vm.SolidHex) return;
            var bytes = Convert.FromHexString(hex[1..]);
            Change(() => vm.Edit(layers => layers[vm.Index]!["source"]!["solid"]!["rgba"] =
                new JsonArray((int)bytes[0], (int)bytes[1], (int)bytes[2], (int)bytes[3])));
            RefreshSolid();
        }
        solid.ColorCommitted += ApplySolid;
        solid.EyedropperRequested += () => PickCompositionColor(c =>
        {
            if (c.HasValue) ApplySolid(c.Value);
        });
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Editor.SolidHex)) RefreshSolid();
        };
        RefreshSolid();
        Bind(FillPicker, () => vm.Hex, value => vm.Hex = value);
        Bind(BackgroundPicker, () => vm.Typography.Background, value => vm.Typography.Background = value);
        Bind(StrokePicker, () => vm.Typography.StrokeColor, value => vm.Typography.StrokeColor = value);
        Bind(GlowPicker, () => vm.Typography.GlowColor, value => vm.Typography.GlowColor = value);
        vm.PropertyChanged += (_,e) =>
        {
            if (e.PropertyName == nameof(Editor.Selection) || vm.Playing) StopTitleSample();
        };
        ColorSampleArea.DetachedFromVisualTree += (_,_) => StopTitleSample();
        ColorSampleArea.LostFocus += (_,_) => StopTitleSample();

        void Bind(ContentControl host, Func<string> read, Action<string> write)
        {
            var picker = new ParameterColorPicker(default) { EyedropperEnabled = true };
            host.Content = picker;
            ToolTip.SetTip(picker.EyedropperButton, Labels.Chinese ?
                "在合成预览中取色，按 Esc 取消" : "Pick from the composition preview · Esc cancels");
            void Refresh()
            {
                if (vm.IsText && InspectorColorMath.TryParseHex(read(),out var color)) picker.Value = color;
            }
            void Apply(RgbaColor color)
            {
                if (!vm.IsText) return;
                string hex = InspectorColorMath.FormatHex(color,true);
                string previous = read();
                write(hex);
                try { vm.ApplyText(); }
                catch (Exception ex)
                {
                    write(previous);
                    Refresh();
                    vm.Status = ex.Message;
                }
            }
            picker.ColorCommitted += Apply;
            picker.EyedropperRequested += () => PickCompositionColor(color =>
            {
                if (color.HasValue) Apply(color.Value);
            });
            vm.PropertyChanged += (_,e) =>
            {
                if (e.PropertyName == nameof(Editor.Typography)) Refresh();
            };
            Refresh();
        }
    }

    internal Action? RevealPreview;

    internal void PickCompositionColor(Action<RgbaColor?> complete)
    {
        StopTitleSample();
        RevealPreview?.Invoke();
        vm.Playing = false;
        pickingTitle = complete;
        ColorSampleArea.IsVisible = true;
        ColorSampleArea.Focus();
    }

    void StopTitleSample(RgbaColor? color = null)
    {
        var complete = pickingTitle;
        pickingTitle = null;
        pickingPoint = null;
        titleSample = null;
        ColorSampleArea.IsVisible = false;
        complete?.Invoke(color);
    }

    void CancelTitleSample(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        StopTitleSample();
        e.Handled = true;
    }

    void SampleTitleColor(object? sender, PointerPressedEventArgs e)
    {
        e.Handled = true;
        if (!e.GetCurrentPoint(ColorSampleArea).Properties.IsLeftButtonPressed)
        {
            StopTitleSample();
            return;
        }
        if ((pickingTitle == null && pickingPoint == null) || titleSample != null) return;
        var bounds = ColorSampleArea.Bounds;
        int div = (int)vm.Divider;
        int w = (vm.Width+div-1)/div, h = (vm.Height+div-1)/div;
        double scale = Math.Min(bounds.Width/w,bounds.Height/h);
        var point = e.GetPosition(ColorSampleArea);
        var unit = new Point((point.X-bounds.Width/2)/(w*scale)+.5,(point.Y-bounds.Height/2)/(h*scale)+.5);
        if (!EyedropperColorMath.TryPixel(unit.X,unit.Y,1,1,w,h,out _,out _)) return;
        if (pickingPoint is {} pick)
        {
            StopTitleSample();
            Change(() => pick(new Point(unit.X*vm.Width,unit.Y*vm.Height)));
            return;
        }
        titleSample = new(unit,vm.Version,vm.Frame,cacheEpoch);
        Request();
    }

    void FinishTitleSample(byte[] rgba,int div)
    {
        var sample = titleSample!;
        if (vm.Version != sample.Version || vm.Frame != sample.Frame || cacheEpoch != sample.Epoch)
        {
            StopTitleSample();
            return;
        }
        int w = (vm.Width+div-1)/div, h = (vm.Height+div-1)/div;
        if (!EyedropperColorMath.TryPixel(sample.Unit.X,sample.Unit.Y,1,1,w,h,out int x,out int y)) return;
        int i = rgba.Length == 4 ? 0 : (y*w+x)*4;
        StopTitleSample(new RgbaColor(rgba[i]/255d,rgba[i+1]/255d,rgba[i+2]/255d,rgba[i+3]/255d));
    }
}
