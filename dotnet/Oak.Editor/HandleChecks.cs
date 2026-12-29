using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using Quercus;

internal sealed partial class Workspace
{
    /// <summary>Exercise viewer handles against a real sequence clip.</summary>
    private async Task VerifyHandles(ulong sequenceId)
    {
        var block = document.Tracks(sequenceId).First(t => t.Media == TrackMedia.Video && t.Index == 0)
            .Blocks.First(b => b.IsClip);
        // Exercise the actual folder row and tile templates without changing the project.
        var savedBrowser = (entries, rows, gridMedia);
        try
        {
            entries = [new EditorSession.BinEntry(1, null, "Bin")];
            foreach (bool grid in new[] { false, true })
            {
                gridMedia = grid;
                rows = new StackPanel();
                DrawFolders(null, "");
                var content = rows.Children.OfType<Button>().Single().Content;
                var line = (Grid)(grid ? ((StackPanel)content!).Children[0] : content!);
                if (line.Children[0] is not PathIcon { Data: not null } icon ||
                    icon.Width != (grid ? 34 : 15))
                    throw new Exception($"Folder icon missing in grid={grid}");
            }
        }
        finally { (entries, rows, gridMedia) = savedBrowser; }
        var generatorGroups = videoGroups.Where(g => g.Label == Labels.EffectGroup(EffectCategory.Generator)).ToArray();
        if (generatorGroups.Length != 1) throw new Exception($"Video generator groups: {generatorGroups.Length}");
        var expectedGenerators = Enum.GetValues<VideoGenerator>();
        var generatorPresets = generatorGroups[0].Items.OfType<Button>()
            .Where(b => b.Tag is VideoGenerator).Select(b => (VideoGenerator)b.Tag!).ToArray();
        if (generatorPresets.Length != expectedGenerators.Length ||
            generatorPresets.Distinct().Count() != expectedGenerators.Length ||
            expectedGenerators.Except(generatorPresets).Any())
            throw new Exception("VideoGenerator presets changed");
        sequenceViewer.Seek(0);
        Inspect(block.Id);
        UpdateLayout();
        // Activate a control through the editor event path.
        void Click(Button b) => b.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        // Locate the control for the active effect.
        T Find<T>(string tag) where T : Control =>
            effectStack.GetVisualDescendants().OfType<T>().Single(c => Equals(c.Tag, tag));
        // Attach the effect needed by this gesture.
        async Task Add(string kind)
        {
            var name = "org.olivevideoeditor.Olive." + kind;
            var button = effectLibrary.Children.OfType<Button>().Single(b => Equals(b.Tag, name));
            int count = graph?.Effects.Count ?? 0;
            ClickEffectItem(button);
            await sequenceViewer.Pending;
            UpdateLayout();
            CheckEffectSelected(button, true);
            if ((graph?.Effects.Count ?? 0) != count)
                throw new Exception($"Single click applied {kind}");
            DoubleClickEffectItem(button);
            await sequenceViewer.Pending;
            UpdateLayout();
            CheckEffectSelected(button, true);
            if ((graph?.Effects.Count ?? 0) != count + 1)
                throw new Exception($"Double click did not apply {kind}");
            sequenceViewer.IdleOverlay();
            if (!sequenceViewer.EditingOverlay) throw new Exception($"Missing {kind} controls {status.Text}");
        }
        foreach (var (kind, key) in new[]
        {
            ("ociogradingtransformlinear", "ocio_grading_primary_exposure"),
            ("OCIO_NAMESPACEgradingtransformlog", "OCIO_NAMESPACE_grading_primary_brightness")
        })
        {
            var preset = effectLibrary.Children.OfType<Button>().Single(b =>
                Equals(b.Tag, "org.olivevideoeditor.Olive." + kind));
            DoubleClickEffectItem(preset);
            await sequenceViewer.Pending;
            UpdateLayout();
            var effect = graph!.Effects.Single();
            var sliders = Enumerable.Range(0, 4).Select(i => Find<Slider>($"{key}:{i}")).ToArray();
            if (sliders.Any(s => s.Value != 0) || sliders.Select(s => Grid.GetRow(s)).Distinct().Count() != 4)
                throw new Exception($"Expected four neutral slider rows for {kind}");
            long position = EditHistory.Position;
            sliders[2].Value = .25;
            await sequenceViewer.Pending;
            var stored = document.Parameters(graph!, effect).Single(f => f.Id == key).Value;
            if (EditHistory.Position != position + 1 || stored.Split(' ') is not ["0", "0", "0.25", "0"])
                throw new Exception($"Green slider changed other channels: {stored}");
            Click(undo);
            Click(undo);
            Inspect(block.Id);
            UpdateLayout();
        }
        await Add("transform");
        Click(Find<Button>("pos_in:pick"));
        sequenceViewer.ClickPoint(this,.75,.25);
        await sequenceViewer.Pending;
        UpdateLayout();
        var picked = document.Parameters(graph!,selectedEffect!.Value).Single(p=>p.Id=="pos_in").Value.Split(' ');
        if (Math.Abs(double.Parse(picked[0],System.Globalization.CultureInfo.InvariantCulture)-selected!.Value.Width*.25)>.01 ||
            Math.Abs(double.Parse(picked[1],System.Globalization.CultureInfo.InvariantCulture)+selected.Value.Height*.25)>.01)
            throw new Exception("Edit coordinate pick "+string.Join(",",picked));
        Click(undo);
        await sequenceViewer.Pending;
        UpdateLayout();
        Console.WriteLine("EDIT_PICK_OK");
        var uniform = Find<CheckBox>("uniform_scale_in");
        Find<Slider>("scale_in:0");
        var ySlider = Find<Slider>("scale_in:1");
        var rotation = Find<Slider>("rot_in");
        if (Math.Abs(rotation.Minimum + 15) > 1e-9 || Math.Abs(rotation.Maximum - 15) > 1e-9 ||
            Math.Abs(rotation.SmallChange - .1) > 1e-9)
            throw new Exception("Rotation slider range");
        if (uniform.IsChecked != true || Find<TextBox>("scale_in:1").IsEnabled || ySlider.IsEnabled)
            throw new Exception("Linked scale defaults");
        if (!Equals(uniform.Content, Local("链接 X 和 Y", "Link X and Y")))
            throw new Exception("Link toggle title");
        if (uniform.Parent is not StackPanel docked || docked.Children.IndexOf(uniform) != 1 ||
            docked.Children[0] is not WrapPanel inputs ||
            !inputs.GetVisualDescendants().OfType<TextBox>().Any(b => Equals(b.Tag, "scale_in:0")) ||
            !inputs.GetVisualDescendants().OfType<TextBox>().Any(b => Equals(b.Tag, "scale_in:1")))
            throw new Exception("Link toggle must sit right under the scale inputs");
        uniform.IsChecked = false;
        await sequenceViewer.Pending;
        UpdateLayout();
        if (!Find<TextBox>("scale_in:1").IsEnabled || !Find<Slider>("scale_in:1").IsEnabled)
            throw new Exception("Independent scale disabled");
        if (document.Parameters(graph!, selectedEffect!.Value).Single(p => p.Id == "uniform_scale_in").Value != "0")
            throw new Exception("Unlink commit");
        uniform = Find<CheckBox>("uniform_scale_in");
        uniform.IsChecked = true;
        await sequenceViewer.Pending;
        UpdateLayout();
        if (Find<TextBox>("scale_in:1").IsEnabled || Find<Slider>("scale_in:1").IsEnabled)
            throw new Exception("Relink scale");
        if (document.Parameters(graph!, selectedEffect!.Value).Single(p => p.Id == "uniform_scale_in").Value != "1")
            throw new Exception("Relink commit");
        uniform = Find<CheckBox>("uniform_scale_in");
        uniform.IsChecked = false;
        await sequenceViewer.Pending;
        UpdateLayout();
        if (!Find<TextBox>("scale_in:1").IsEnabled || !Find<Slider>("scale_in:1").IsEnabled)
            throw new Exception("Unlink again");
        sequenceViewer.IdleOverlay();
        sequenceViewer.DragGuide(this, .5, .99, .5, .75);
        var scale = document.Parameters(graph!, selectedEffect!.Value).Single(p => p.Id == "scale_in");
        if (scale.Value.Split(' ') is not ["1", var y] || y == "1") throw new Exception($"Scale {scale.Value}");
        await sequenceViewer.Pending;
        sequenceViewer.IdleOverlay();
        sequenceViewer.DragGuide(this,.5,.5,1.15,.5);
        await sequenceViewer.Pending;
        UpdateLayout();
        sequenceViewer.IdleOverlay();
        sequenceViewer.RecoverGuide(this);
        await sequenceViewer.Pending;
        UpdateLayout();
        Console.WriteLine("EDIT_EDGE_OK");
        await Add("crop");
        if (Find<CheckBox>("fill_in").IsChecked != false) throw new Exception("Fill must be optional");
        long before = EditHistory.Position;
        sequenceViewer.DragGuide(this, .002, .002, .15, .20);
        var fields = document.Parameters(graph!, selectedEffect!.Value);
        if (EditHistory.Position != before + 1 || fields.Count(f => f.Id is "left_in" or "top_in" && f.Value != "0") != 2)
            throw new Exception($"Crop drag {status.Text}");
        Click(undo);
        if (EditHistory.Position != before || document.Parameters(graph!, selectedEffect!.Value)
            .Any(f => f.Id is "left_in" or "top_in" && f.Value != "0")) throw new Exception("Crop undo");
        UpdateLayout();
        Find<CheckBox>("fill_in").IsChecked = true;
        if (document.Parameters(graph!, selectedEffect!.Value).Single(f => f.Id == "fill_in").Value != "1")
            throw new Exception("Fill checkbox");
        await sequenceViewer.Pending;
        await Add("ramp");
        var endpoints = document.Parameters(graph!,selectedEffect!.Value);
        foreach (string key in new[] { "point0_in","point1_in" })
        {
            var coord = endpoints.Single(f=>f.Id==key).Value.Split(' ');
            if (double.Parse(coord[0],System.Globalization.CultureInfo.InvariantCulture) !=
                selected!.Value.Width*(key=="point0_in" ? -.5 : .5))
                throw new Exception("Initial ramp span "+string.Join(",",coord));
        }
        RampStops RampPanel() => effectStack.GetVisualDescendants().OfType<RampStops>().Single();
        RampPanel().Insert(.25);
        RampPanel().MoveStop(0,.375);
        if (document.Parameters(graph!,selectedEffect!.Value).Single(f=>f.Id=="stop0_pos_in").Value!="0.375")
            throw new Exception("Clip ramp stop "+status.Text);
        RampPanel().RemoveStop(0);
        Console.WriteLine("BUILTIN_HANDLES_OK");
    }
}

internal sealed partial class Viewer
{
    internal void ClickPoint(Window window,double x,double y)
    {
        var p = plane.TranslatePoint(new Point(x*plane.Bounds.Width,y*plane.Bounds.Height),window)!.Value;
        using var pointer = new Pointer(734,PointerType.Mouse,true);
        surface.RaiseEvent(new PointerPressedEventArgs(surface,pointer,window,p,0,
            new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed),KeyModifiers.None,1));
    }

    internal void RecoverGuide(Window window)
    {
        if (handles == null || handles.Points[8].X <= sequence.Width || handleMarkers[8].X >= sequence.Width)
            throw new Exception("Transform edge handle missing");
        double x = handleMarkers[8].X/sequence.Width, y = handleMarkers[8].Y/sequence.Height;
        DragGuide(window,x,y,x-.65,y);
    }

    /// <summary>Simulate dragging a guide between viewer positions.</summary>
    internal void DragGuide(Window window, double x, double y, double toX, double toY)
    {
        // Translate the test coordinates into a pointer position.
        Point At(double u, double v) => plane.TranslatePoint(new Point(u * plane.Width, v * plane.Height), window)
            ?? throw new Exception("Detached video surface");
        using var pointer = new Pointer(7, PointerType.Mouse, true);
        surface.RaiseEvent(new PointerPressedEventArgs(surface, pointer, window, At(x,y), 0,
            new(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None, 1));
        if (pointer.Captured != surface) throw new Exception("Guide did not capture pointer");
        surface.RaiseEvent(new PointerEventArgs(PointerMovedEvent, surface, pointer, window, At(toX,toY), 1,
            new(RawInputModifiers.LeftMouseButton, PointerUpdateKind.Other), KeyModifiers.None));
        surface.RaiseEvent(new PointerReleasedEventArgs(surface, pointer, window, At(toX,toY), 2,
            new(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, MouseButton.Left));
        if (pointer.Captured != null) throw new Exception("Guide did not release pointer");
    }
}
