using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using System.Globalization;

namespace OakEffects;

public sealed partial class EffectsView
{
    Slider? activeSlider, cancelledSlider;
    double cancelledValue;
    void SliderPressed(object? sender,PointerPressedEventArgs e)
    {
        if (sender is not Slider slider || !e.GetCurrentPoint(slider).Properties.IsLeftButtonPressed) return;
        activeSlider = slider;
        cancelledSlider = null;
        double initial = slider.Value;
        slider.Focus();
        slider.AddHandler(KeyDownEvent,Cancel,RoutingStrategies.Tunnel);
        slider.AddHandler(PointerCaptureLostEvent,Finish,RoutingStrategies.Bubble | RoutingStrategies.Direct,true);
        void Cancel(object? s,KeyEventArgs key)
        {
            if (key.Key != Key.Escape || activeSlider != slider) return;
            key.Handled = true;
            cancelledSlider = slider;
            activeSlider = null;
            // Let the Avalonia track receive its release to end its own drag.
            cancelledValue = initial;
            slider.Value = initial;
            EndDraft(slider);
            Cleanup();
        }
        void Finish(object? s,PointerCaptureLostEventArgs args) => Cleanup();
        void Cleanup()
        {
            slider.RemoveHandler(KeyDownEvent,Cancel);
            slider.RemoveHandler(PointerCaptureLostEvent,Finish);
        }
    }

    bool Current(object? field) => vm.HasLayer && field switch
    {
        Channel c => c.Editable && vm.Channels.Contains(c),
        EffectInput i => !i.Choice && vm.Stack.Any(row=>row.Inputs.Contains(i)),
        _ => false
    };

    void WriteNumber(object field,string text)
    {
        if (field is Channel c) { c.Value=text; vm.ChangeChannel(c,false); }
        if (field is EffectInput i) { i.Value=text; vm.SetInput(i); }
    }

    void ResetNumber(object? sender,TappedEventArgs e)
    {
        if (sender is not Control { Tag: {} field } || !Current(field)) return;
        e.Handled = true;
        Change(() =>
        {
            if (field is Channel c)
                WriteNumber(c,(c.Spec.Default*c.Spec.Factor).ToString(CultureInfo.InvariantCulture));
            if (field is not EffectInput i) return;
            var effect = vm.Selected!["effects"]![i.Effect]!;
            var type = effect["type_id"]!.ToString();
            const string prefix = "org.olivevideoeditor.Olive.";
            var defaults = NewEffect(type.StartsWith(prefix,StringComparison.Ordinal) ? type[prefix.Length..] : type,vm,0);
            var value = defaults["params"]?[i.Key]?.ToString() ??
                vm.Descriptor(effect).Parameters.Where(f=>f.Id==i.Key && f.Element<0)
                    .Select(f=>f.Value.Split(' ').ElementAtOrDefault(Math.Max(i.Component,0))).FirstOrDefault();
            if (value != null) WriteNumber(i,value);
        });
    }

    void NumberLoaded(object? sender,RoutedEventArgs args)
    {
        var box = (TextBox)sender!;
        box.Loaded -= NumberLoaded;
        object? field = null;
        string original = "";
        IPointer? pointer = null;
        double start = 0, initial = 0;
        bool dragging = false;
        void Begin()
        {
            field = box.Tag;
            original = box.Text ?? "";
        }
        void Finish(bool commit)
        {
            var owner = field;
            field = null;
            var held = pointer;
            pointer = null;
            if (held?.Captured == box) held.Capture(null);
            EndDraft(box);
            if (owner == null || owner != box.Tag || !Current(owner) || box.Text == original) return;
            var text = box.Text ?? "";
            if (!commit || !double.TryParse(text,NumberStyles.Float,CultureInfo.InvariantCulture,out double n) || !double.IsFinite(n))
            {
                box.Text = original;
                return;
            }
            Change(() =>
            {
                try { WriteNumber(owner,text); }
                catch
                {
                    if (box.Tag == owner) box.Text = original;
                    throw;
                }
            });
        }
        box.AddHandler(PointerWheelChangedEvent, (_, e) =>
        {
            if (!box.IsFocused || pointer != null || !Current(box.Tag) || e.Delta.Y == 0 ||
                !double.TryParse(box.Text, CultureInfo.InvariantCulture, out double value)) return;
            if (field != box.Tag) Begin();
            double step = field is EffectInput && Math.Abs(value) <= 1 ? .01 : 1;
            value += Math.Sign(e.Delta.Y) * step * (e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? .1 : 1);
            if (field is Channel { ShowSlider:true } bounded) value = Math.Clamp(value, bounded.Min, bounded.Max);
            box.Text = value.ToString("0.######", CultureInfo.InvariantCulture);
            e.Handled = true;
            Finish(true);
            Begin();
        }, RoutingStrategies.Tunnel);
        box.GotFocus += (_,_)=>Begin();
        box.LostFocus += (_,_)=>Finish(true);
        box.AddHandler(KeyDownEvent,(_,e)=>
        {
            if (field != box.Tag) Begin();
            if (e.Key is not (Key.Escape or Key.Enter)) return;
            e.Handled = true;
            Finish(e.Key == Key.Enter);
            Begin();
            box.SelectAll();
        },RoutingStrategies.Tunnel);
        box.AddHandler(PointerPressedEvent,(_,e)=>
        {
            if (!e.GetCurrentPoint(box).Properties.IsLeftButtonPressed || !Current(box.Tag)) return;
            if (box.IsFocused && box.SelectionStart != box.SelectionEnd && e.ClickCount > 1) return;
            box.Focus();
            if (field != box.Tag) Begin();
            if (!double.TryParse(box.Text,CultureInfo.InvariantCulture,out initial)) return;
            start = e.GetPosition(TopLevel.GetTopLevel(box)).X;
            dragging = false;
            pointer = e.Pointer;
            pointer.Capture(box);
            e.Handled = true;
        },RoutingStrategies.Tunnel);
        box.AddHandler(PointerMovedEvent,(_,e)=>
        {
            if (pointer != e.Pointer || field != box.Tag || !Current(field)) return;
            e.Handled = true;
            double delta = e.GetPosition(TopLevel.GetTopLevel(box)).X-start;
            if (!dragging && Math.Abs(delta)<3) return;
            dragging = true;
            double step = field is EffectInput && Math.Abs(initial)<=1 ? .01 : 1;
            double value = initial + delta*step*(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? .1 : 1);
            if (field is Channel { ShowSlider:true } bounded) value=Math.Clamp(value,bounded.Min,bounded.Max);
            box.Text = value.ToString("0.######",CultureInfo.InvariantCulture);
            if (field is Channel c) PreviewDraft(box,ls=>vm.WriteTransform(ls,new(){ [c.Spec.Id]=value/c.Spec.Factor }));
            if (field is EffectInput i) PreviewDraft(box,ls=>vm.WriteFx(ls[vm.Index]!["effects"]![i.Effect]!,i.Key,value,i.Component,i.Vector));
        },RoutingStrategies.Tunnel);
        box.AddHandler(PointerReleasedEvent,(_,e)=>
        {
            if (pointer != e.Pointer) return;
            e.Handled = true;
            pointer = null;
            e.Pointer.Capture(null);
            if (dragging) { Finish(true); Begin(); }
            box.SelectAll();
        },RoutingStrategies.Tunnel);
        box.PointerCaptureLost += (_,_)=> { if (pointer != null) { Finish(false); Begin(); } };
    }
}
