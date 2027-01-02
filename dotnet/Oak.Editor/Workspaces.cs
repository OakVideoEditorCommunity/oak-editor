using Avalonia;
using Avalonia.Automation;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using OakEffects;
using Quercus;
using System.Xml.Linq;

internal sealed partial class Workspace
{
    private readonly ContentControl compositor;
    private readonly StackPanel pageStrip;
    private EffectsView? effectsView;

    private readonly PanelSlot sourceHome = new(), binHome = new(), effectsBin = new();

    private EffectsView? scenePreview;

    private void HideScenePreview()
    {
        scenePreview?.Deactivate();
        ScenePreviewSlot.IsVisible = false;
    }

    private void UpdateMediaPreview()
    {
        if (selectedScenes.Count == 1 && document.EffectsSnapshot.Length > 0)
        {
            var key = selectedScenes.Single();
            var scene = Oak.Application.ProjectDocument.ReadEffects(document.EffectsSnapshot)["Scenes"]!.AsArray()
                .FirstOrDefault(s => s!["Id"]?.ToString() == key);
            if (scene != null)
            {
                var root = scene["Document"]!["root"]!;
                SourceSlot.IsVisible = SourceHint.IsVisible = false;
                if (scenePreview == null)
                {
                    scenePreview = new EffectsView();
                    scenePreview.PrepareBinPreview(document, selected ?? DefaultFormat);
                    ScenePlayer.Content = scenePreview;
                    var preview = scenePreview.Model;
                    preview.PropertyChanged += (_, e) =>
                    {
                        if (e.PropertyName == nameof(Editor.Frame)) SceneSeek.Value = preview.Frame;
                    };
                    SceneSeek.ValueChanged += (_, e) =>
                    {
                        int frame = (int)Math.Round(e.NewValue);
                        if (preview.Frame == frame) return;
                        preview.Playing = false;
                        preview.Frame = frame;
                    };
                }
                scenePreview.Deactivate();
                ScenePreviewSlot.IsVisible = true;
                SceneSeek.Maximum = 0;
                scenePreview.PreviewScene(key);
                SceneSeek.Maximum = scenePreview.Model.Count - 1;
                SourceMetadata.IsVisible = SendToEffects.IsEnabled = true;
                SourceName.Text = scene["Name"]!.ToString();
                SourcePath.Text = L.T("Composition");
                ToolTip.SetTip(SourcePath, SourcePath.Text);
                SourceDetails.Text = $"{root["size"]![0]} × {root["size"]![1]}   ·   {scene["Fps"]} fps   ·   {Editor.Seconds(root["duration"]!):0.###} s";
                SendToEffects.Content = Local("在特效中打开", "Open in Effects");
                return;
            }
        }
        HideScenePreview();
        SendToEffects.Content = Local("添加到特效合成", "Add to Effects composition");
        var item = binSources.FirstOrDefault(f => f.Id == chosenMedia && mediaSelection.Contains(f.Id));
        bool valid = item.Id != 0 && mediaButtons.TryGetValue(item.Id, out var row) && row.IsEnabled;
        SourceHint.IsVisible = !valid;
        SourceSlot.IsVisible = SourceMetadata.IsVisible = valid;
        SendToEffects.IsEnabled = valid && (item.Width > 0 || item.HasAudio);
        SourceName.Text = valid ? Path.GetFileName(item.Path) : Labels.Select;
        SourcePath.Text = valid ? item.Path : "";
        ToolTip.SetTip(SourcePath, SourcePath.Text);
        SourceDetails.Text = "";
        if (!valid)
        {
            return;
        }
        var specs = new List<string>();
        if (item.Width > 0) specs.Add($"{item.Width} × {item.Height}");
        if (!item.IsStill && item.Rate.Denominator > 0 && item.Width > 0)
            specs.Add($"{(double)item.Rate.Numerator / item.Rate.Denominator:0.###} fps");
        if (item.Length.Denominator > 0)
            specs.Add($"{Labels.Duration}  {(double)item.Length.Numerator / item.Length.Denominator:0.###} s");
        if (item.HasAudio) specs.Add(Local("音频", "Audio"));
        SourceDetails.Text = string.Join("   ·   ", specs);
        if (sourceViewer.Id != item.Id) LoadFootage(item);
    }

    internal void AssistantWindowKey(KeyEventArgs e)
    {
        if (compositor.IsVisible) effectsView?.HandleEffectsKey(e);
        else if (shellBody.IsVisible) HandleShortcut(this,e);
    }

    private void SetMediaPage(bool visible, bool effects)
    {
        Panel bin = visible ? BinSlot : effects ? effectsBin : binHome;
        if (browserView.Parent != bin)
        {
            (browserView.Parent as Panel)?.Children.Remove(browserView);
            bin.Children.Add(browserView);
        }
        if (MediaWorkspace.IsVisible == visible) return;
        var source = visible ? SourceSlot : sourceHome;
        (visible ? sourceHome : SourceSlot).Children.Remove(sourceViewer);
        source.Children.Add(sourceViewer);
        if (!visible) HideScenePreview();
        MediaWorkspace.IsVisible = visible;
        if (visible)
        {
            UpdateMediaPreview();
            RefreshPosters();
        }
    }

    private void ConfigurePages()
    {
        L.Initialize(Application.Current!);
        BindSplitter(MediaDivider);
        BindSplitter(QueueDivider);
        MediaWorkspace.Background = Panels.Surface;
        SourceHeading.Text = Labels.Source;
        MediaHint.Text = Local("选择素材以预览，或导入视频、图片和音频。", "Select media to preview or import video, images and audio.");
        ImportSource.Content = Labels.Import;
        ImportSource.Click += (_, _) => Try(() => Pick(Operation.Import));
        SendToEffects.Content = Local("添加到特效合成", "Add to Effects composition");
        SendToEffects.Click += (_, _) => Try(() =>
        {
            if (selectedScenes.Count == 1) { OpenComposition(selectedScenes.Single()); return; }
            var source = document.Sources.Single(f => f.Id == chosenMedia);
            SelectPage("effects");
            if (compositor.IsVisible) effectsView!.AttachSources([source], false, false);
        });
        ConfigureQueue();
        foreach (var button in pageStrip.Children.OfType<ToggleButton>())
        {
            var id=(string)button.Tag!;
            using var stream=typeof(Workspace).Assembly.GetManifestResourceStream($"Workspace.{id}.svg")!;
            var path=XDocument.Load(stream).Root!.Elements().Single();
            button.Content=new Avalonia.Controls.Shapes.Path
            {
                Width=22,Height=22,StrokeThickness=1.65,Stretch=Stretch.Uniform,
                StrokeLineCap=PenLineCap.Round,StrokeJoin=PenLineJoin.Round,
                Stroke=Brush.Parse("#CDDBD6"), Data=Geometry.Parse((string)path.Attribute("d")!)
            };
            string label=L.T(char.ToUpperInvariant(id[0])+id[1..]);
            ToolTip.SetTip(button,label);
            AutomationProperties.SetName(button,label);
            button.IsChecked=id=="edit";
            button.Click+=(_,_)=>Try(()=>SelectPage(id));
        }
    }

    bool compositionChanged;

    private void LinkTimeline()
    {
        var view = effectsView!;
        view.PersistScene();
        var model = view.Model;
        if (selected == null)
        {
            var format = new Sequence(0, model.DocumentName, model.Width, model.Height, model.FrameRate);
            Change(() => selection = document.Create(format));
        }
        var seq = selected ?? throw new InvalidOperationException(Labels.Select);
        long start = sequenceViewer.Position;
        Change(() => document.PlaceComposition(seq, start, model.SceneKey));
        compositionChanged = false;
        SelectPage("edit");
        sequenceViewer.Seek(start);
    }

    private void SelectPage(string id)
    {
        if(picking || switching || document==null) return;
        EnsureApplied();
        if (id == "effects") transport.ResetDevices();
        else transport.Stop();
        sequenceViewer.EndOverlay();
        if (enlarged!=null) TogglePanel();
        bool fx=id == "effects";
        if (fx && effectsView==null)
        {
            var view=new EffectsView
            {
                ImportFolder=() => (bins.SelectedItem as Folder)?.Id,
                HostSave=copy=>Pick(Operation.Save,current:!copy),
                HostHistory=HistoryStep,
                HostChanged = () =>
                {
                    compositionChanged = true;
                    if (browserView.Parent == effectsBin && !windowClosed)
                        ReloadBrowser(document.Sequences, document.Sources);
                    undoItem.IsEnabled = undo.IsEnabled = CanUndo;
                    redoItem.IsEnabled = redo.IsEnabled = CanRedo;
                    UpdateHistory();
                },
                LinkTimeline=()=>Try(LinkTimeline),
                QueueWindow=()=>ShowExportQueue(),
                ImportFootage=(audio,relink)=>Pick(Operation.Import, audioOnly:audio, relink:relink),
                Submit=(path,job)=>Export(0,path,ExportPreset.H264,false,null,composition:job)
            };
            try {view.Connect(document,selected??DefaultFormat);}
            catch {view.Dispose();throw;}
            view.Model.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(Editor.HasLayer) && workspaceMenu != null)
                    workspaceMenu.EffectCommands.IsEnabled = view.Model.HasLayer;
                if (compositor.IsVisible && e.PropertyName == nameof(Editor.Status))
                    status.Text = view.Model.Status;
            };
            compositor.Content=effectsView=view;
            InstallEffectsDock(view);
            DockState(effectsPanels[0].LoadGroups, true, "effects");
            view.RevealInspector = () => effectsPanels[2].Select(0);
        }
        if(!fx) effectsView?.Deactivate();
        if (fx && compositionChanged) { Refresh(); compositionChanged = false; }
        if (!fx && compositionChanged)
        {
            Refresh();
            compositionChanged = false;
        }
        right.SwitchWorkspace(3, fx ? effectsPanels[2] : right);
        SetMediaPage(id == "media",fx);
        shellBody.IsVisible = id == "edit";
        captureDelivery?.Invoke();
        captureDelivery = null;
        editingJob = null;
        Delivery.IsVisible = id == "deliver";
        if (!Delivery.IsVisible) ExportSlot.Content = null;
        compositor.IsVisible=fx;
        foreach (var panel in effectsPanels) panel.ShowFloating(fx);
        SwitchMenus(id);
        if(fx)
        {
            effectsView!.ShowPage(false);
            status.Text = effectsView.Model.Status;
            effectsView.Focus();
        }
        else if(id=="media") mediaScroll.Focus();
        else if(id=="deliver")
        {
            BuildDelivery();
            refreshQueueWindow?.Invoke(null);
        }
        else {center.FocusPanel(0);timeline.Focus();}
        foreach (var button in pageStrip.Children.OfType<ToggleButton>())
        {
            button.IsChecked=Equals(button.Tag,id);
            ((Avalonia.Controls.Shapes.Path)button.Content!).Stroke=button.IsChecked==true ? Brush.Parse("#94DBBB") : Brush.Parse("#CDDBD6");
        }
    }
}

internal sealed partial class Workspace
{
    internal async Task VerifyEffectsHost()
    {
        Console.WriteLine($"UI_LANG={System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName}");
        var session=EditorSession.Create();
        session.CreateSequence("Effects",640,360,new Rational(30,1));
        Begin(session);
        var seq=document.Sequences.Single();
        var recoveryPrompt = new StartupRecoveryWindow(true, WorkspaceState, _ => { });
        if (recoveryPrompt.worker.IsEnabled || !recoveryPrompt.safeMode.IsDefault || recoveryPrompt.LogPath.Text != WorkspaceState)
            throw new Exception("Startup recovery controls");
        recoveryPrompt.Close();
        NewSequenceDialog();
        var creation = OwnedWindows.OfType<Oak.Views.NewSequenceView>().Single();
        if (creation.WidthInput.Text != "640" || creation.NameInput.Name != "sequence-name" || !creation.Confirm.IsDefault)
            throw new Exception("New sequence defaults");
        creation.Close();
        EditSequenceProperties(seq);
        var properties = OwnedWindows.OfType<Oak.Views.EditSequenceView>().Single();
        if (properties.NameInput.Text != seq.Name || properties.HeightInput.Text != "360" || !properties.Dismiss.IsCancel)
            throw new Exception("Sequence properties");
        properties.Close();
        for (int i=0; i<100 && (picking || switching); i++) await Task.Delay(20);
        SelectPage("media");
        if (!menu.Items.Contains(workspaceMenu!.MediaCommands)) throw new Exception("Media commands");
        using (var links = new Editor())
        {
            links.SetComposition("Parent",64,32,2,30,"New project");
            links.Add(System.Text.Json.Nodes.JsonNode.Parse("""{"id":1,"source":{"solid":{"size":[64,32],"rgba":[255,0,0,255]}}}""")!.AsObject());
            links.Precompose(1,"Child");
            links.Duplicate();
            links.Frame = 15;
            links.EnterComp();
            if (links.SceneIndex != 1 || links.DocumentName != "Child") throw new Exception("Open referenced composition");
            try { links.Nest(0); throw new Exception("Accepted recursive composition"); }
            catch (InvalidOperationException) { }
            links.Add(System.Text.Json.Nodes.JsonNode.Parse("""{"id":2,"source":{"solid":{"size":[64,32],"rgba":[0,255,0,255]}}}""")!.AsObject());
            links.ExitComp();
            if (links.SceneIndex != 0 || links.Frame != 15 || links.CanReturn) throw new Exception("Return to parent");
            if (links.Layers.Any(l=>l!["source"]!["comp"]!["layers"]!.AsArray().Count != 2))
                throw new Exception("Stale linked composition");
            using var reopenedLinks = new Editor();
            reopenedLinks.Restore(Editor.ReadProject(System.Text.Encoding.UTF8.GetBytes(links.SerializeProject())),null,false);
            reopenedLinks.EnterComp();
            if (reopenedLinks.SceneIndex != 1 || reopenedLinks.Layers.Count != 2) throw new Exception("Reopen composition");
            var priorLinks = document.EffectsSnapshot;
            var linkedSnapshot = document.EditEffects(priorLinks,links.SerializeProject());
            try { document.DeleteCompositions([reopenedLinks.SceneKey]); throw new Exception("Deleted referenced child"); }
            catch (InvalidOperationException ex) when (ex.Message == "Composition in use") { }
            document.Undo();
            if (document.EffectsSnapshot != priorLinks) throw new Exception("Undo linked composition");
            document.Redo();
            if (document.EffectsSnapshot != linkedSnapshot) throw new Exception("Redo linked composition");
            document.Undo();
            Refresh();
            Console.WriteLine("LINKED_PRECOMP_OK");
        }
        Change(() => document.CreateComposition("Only", 640, 360, 2, 30));
        var onlyKey = binScenes.Single().Key;
        Change(() => document.DeleteCompositions([onlyKey]));
        if (document.EffectsSnapshot.Length != 0 || binScenes.Length != 0) throw new Exception("Last composition");
        document.Undo();
        if (!document.EffectsSnapshot.Any()) throw new Exception("Undo composition deletion");
        document.Redo();
        Refresh();
        SelectPage("effects");
        if (!menu.Items.Contains(workspaceMenu.LayerCommands) || menu.Items.Contains(workspaceMenu.SequenceMenu))
            throw new Exception("Composition commands");
        var tools=new Oak.Application.AutonomousTools(document,seq,false,true);
        var denied=new Oak.Application.AutonomousTools(document,seq,false,false);
        if(denied.OpenAITools().ToJsonString().Contains("composition_list"))throw new Exception("Grant bypass");
        tools.Call("composition_create",new(){["name"]="FX",["seconds"]=3});
        tools.Call("composition_add_text",new(){["scene"]=0,["text"]="Oak"});
        var layers=tools.Call("composition_layers",new(){["scene"]=0});
        if(layers["layers"]!.AsArray().Count!=1)throw new Exception("Layer missing");
        Refresh();
        SelectPage("effects");
        string before=document.EffectsSnapshot;
        tools.Call("composition_set_text",new(){["scene"]=0,["layer"]="1",["text"]="中文"});
        if(document.EffectsSnapshot==before)throw new Exception("No change");
        tools.Call("undo",new());
        if(document.EffectsSnapshot!=before)throw new Exception("Undo failed");
        document.Redo();
        try {tools.CheckCurrent();throw new Exception("Stale tools");}catch(InvalidOperationException){}
        SelectPage("edit");
        SelectPage("effects");
        var model=effectsView!.Model;
        model.Add(LayerFactory.Title(model.NextId,model.Width,model.Height));
        UpdateLayout();
        var handles = effectsView.Handles;
        double Property(string id) => model.TransformRows.Single(c => c.Spec.Id == id).Initial;
        model.Caption = "大学生挑战使用openKylin的一周";
        model.ApplyText();
        var line = model.TextInk();
        model.Caption = "Oak";
        model.ApplyText();
        var shortLine = model.TextInk();
        model.Caption = "Oak\n字幕";
        model.ApplyText();
        var ink = model.TextInk();
        if (line.Width <= shortLine.Width || ink.Height <= shortLine.Height || ink.Height >= model.Height/2)
            throw new Exception($"Text ink extents: {line}, {shortLine}, {ink}");
        Console.WriteLine($"TEXT_BOUNDS_OK {line} {shortLine} {ink}");
        if (effectsView.TitleFont.ItemCount < 2) throw new Exception("No title fonts");
        model.Typography.Auto = false;
        model.Typography.Width = "530";
        model.Typography.Height = "280";
        model.Typography.Align = 2;
        model.Typography.VerticalAlign = 2;
        model.Typography.Outline = model.Typography.Glow = true;
        model.Typography.Weight = "700";
        model.ApplyText();
        var aligned = model.TextInk();
        if (aligned.Left < 320 || aligned.Top < 140) throw new Exception($"Text alignment: {aligned}");
        document.Undo();
        effectsView.Synchronize();
        Console.WriteLine("TITLE_STYLE_OK");
        var previous = document.EffectsSnapshot;
        handles.Begin(8,new(50,50));
        handles.MoveTo(new(95,85),false);
        if (handles.PreviewJson == null || previous != document.EffectsSnapshot) throw new Exception("Transform preview");
        handles.Finish(false);
        handles.Begin(8,new(50,50));
        handles.MoveTo(new(95,85),false);
        handles.Finish(true);
        if (Property("x") <= 64 || Property("y") <= 45) throw new Exception("Transform move");
        effectsView.CenterHorizontal.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        effectsView.CenterVertical.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        if (Math.Abs(Property("x")+ink.Center.X-320) > .001 || Math.Abs(Property("y")+ink.Center.Y-180) > .001) throw new Exception("Layer alignment");
        foreach (int index in new[] { 4,9,10 })
        {
            var original = document.EffectsSnapshot;
            handles.Begin(index,new(180,110));
            handles.MoveTo(new(210,150),true);
            handles.Finish(true);
            if (document.EffectsSnapshot == original) throw new Exception($"Handle {index}");
            document.Undo();
            effectsView.Synchronize();
            if (document.EffectsSnapshot != original) throw new Exception("Handle undo");
        }
        Console.WriteLine("TRANSFORM_HANDLES_OK");
        model.KeyAtCursor(false,0,1);
        double beforeKeyDelete = Property("x");
        var keyed = document.EffectsSnapshot;
        model.Marked.Clear();
        SendKey(effectsView.Tracks,Key.Delete,KeyModifiers.None);
        if (document.EffectsSnapshot != keyed) throw new Exception("Implicit key deletion");
        model.MarkLayerKey(0,false);
        effectsView.Tracks.Focus();
        SendKey(effectsView.Tracks,Avalonia.Input.Key.Delete,Avalonia.Input.KeyModifiers.None);
        if (Math.Abs(Property("x") - beforeKeyDelete) > .001) throw new Exception("Last key changed displayed value");
        if (model.KeysOf("x") != null || model.KeysOf("y") != null) throw new Exception("Delete layer keys: "+model.Status);
        document.Undo();
        effectsView.Synchronize();
        if (document.EffectsSnapshot != keyed) throw new Exception("Undo key deletion");
        model.ChannelIndex=0;
        effectsView.DeleteKeys.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        if (model.KeysOf("x") != null || model.KeysOf("y") == null) throw new Exception("Delete channel key");
        document.Undo();
        effectsView.Synchronize();
        Console.WriteLine("KEY_DELETE_OK");
        {
            var timelineControl=effectsView.Tracks;
            void Hotkey(Key k,KeyModifiers m=KeyModifiers.None)=>SendKey(timelineControl,k,m);
            Hotkey(Key.A);
            if (model.ActiveId!="anchor_x") throw new Exception("Anchor shortcut");
            Hotkey(Key.P);
            if (model.ActiveId!="x") throw new Exception("Position shortcut");
            if (timelineControl.LaneCount(model)!=model.Rows.Count+2) throw new Exception("Position isolation");
            Hotkey(Key.S,KeyModifiers.Shift);
            if (timelineControl.LaneCount(model)!=model.Rows.Count+4) throw new Exception("Add scale tracks");
            Hotkey(Key.S,KeyModifiers.Shift);
            if (timelineControl.LaneCount(model)!=model.Rows.Count+2) throw new Exception("Hide scale tracks");
            Hotkey(Key.P);
            Hotkey(Key.PageDown,KeyModifiers.Shift);
            if (model.Frame!=10) throw new Exception("Step ten frames "+model.Frame);
            timelineControl.SetExpanded(model,true);
            UpdateLayout();
            var countBefore=model.KeysOf("x")!.Count;
            void ClickHead()
            {
                using var pointer=new Pointer(951,PointerType.Mouse,true);
                var x=Timeline.Left+timelineControl.VisibleWidth*timelineControl.Viewport.At(model.Frame/model.Fps/model.Duration);
                var y=Timeline.Ruler+(model.Selection+1.5)*Timeline.Row;
                var pt=timelineControl.TranslatePoint(new Point(x,y),this)!.Value;
                timelineControl.RaiseEvent(new PointerPressedEventArgs(timelineControl,pointer,this,pt,0,
                    new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed),KeyModifiers.None,1));
                timelineControl.RaiseEvent(new PointerReleasedEventArgs(timelineControl,pointer,this,pt,2,
                    new(RawInputModifiers.None,PointerUpdateKind.LeftButtonReleased),KeyModifiers.None,MouseButton.Left));
            }
            ClickHead();
            ClickHead();
            if (model.KeysOf("x")!.Count!=countBefore+1 || !model.OnKey || model.Marked.Count!=1)
                throw new Exception("Click playhead to insert or select "+model.Status);
            Hotkey(Key.J);
            if (model.Frame!=0) throw new Exception("Previous key");
            Hotkey(Key.K);
            if (model.Frame!=10) throw new Exception("Next key");
            Hotkey(Key.P,KeyModifiers.Alt|KeyModifiers.Shift);
            if (!model.OnKey || model.KeysOf("y")!.Count!=2) throw new Exception("Complete position pair");
            Hotkey(Key.P,KeyModifiers.Alt|KeyModifiers.Shift);
            if (model.OnKey || model.KeysOf("x")!.Count!=countBefore) throw new Exception("Remove position pair");
            Hotkey(Key.Home);
            timelineControl.SetExpanded(model,false);
            Console.WriteLine("PLAYHEAD_KEY_OK");
            void AreaGesture(double from, double to, int clicks = 1)
            {
                using var pointer = new Pointer(952, PointerType.Mouse, true);
                Point Position(double fraction) => timelineControl.TranslatePoint(
                    new Point(Timeline.Left + timelineControl.VisibleWidth * timelineControl.Viewport.At(fraction), Timeline.Ruler-8), this)!.Value;
                timelineControl.RaiseEvent(new PointerPressedEventArgs(timelineControl, pointer, this, Position(from), 0,
                    new(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None, clicks));
                timelineControl.RaiseEvent(new PointerReleasedEventArgs(timelineControl, pointer, this, Position(to), 2,
                    new(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, MouseButton.Left));
            }
            AreaGesture(0, .2);
            AreaGesture(1, .8);
            if (model.LoopStart != (int)Math.Round(model.Count * .2) || model.LoopEnd != (int)Math.Round(model.Count * .8) || model.Frame != 0)
                throw new Exception($"Work area drag {model.LoopStart}..{model.LoopEnd} / {model.Count} at {model.Frame}");
            AreaGesture(.5, .5, 2);
            if (model.LoopStart != 0 || model.LoopEnd != model.Count) throw new Exception("Work area reset");
            Console.WriteLine("WORK_AREA_OK");
            var originalGraph=model.Graph;
            Hotkey(Key.F3,KeyModifiers.Shift);
            if (model.Graph==originalGraph) throw new Exception("Curve shortcut");
            Hotkey(Key.F3,KeyModifiers.Shift);
            Hotkey(Key.OemPlus);
            if (timelineControl.Viewport.Zoom<=1) throw new Exception("Timeline zoom");
            Hotkey(Key.OemMinus);
            var beforeLayers=model.Rows.Count;
            var cmd=OperatingSystem.IsMacOS()?KeyModifiers.Meta:KeyModifiers.Control;
            effectsView.ShortcutPreset=1;
            Hotkey(Key.Y,cmd);
            effectsView.ShortcutPreset=0;
            if (model.Rows.Count!=beforeLayers+1 || model.Selected!["source"]?["solid"]==null) throw new Exception("Solid shortcut");
            Hotkey(Key.PageDown,KeyModifiers.Shift);
            Hotkey(Key.OemCloseBrackets,KeyModifiers.Alt);
            if (Math.Abs(model.Rows[model.Selection].End*model.Fps-11)>0.01) throw new Exception("Trim out shortcut");
            Hotkey(Key.Home);
            document.Undo(); document.Undo(); effectsView.Synchronize();
            if (model.Rows.Count!=beforeLayers) throw new Exception("Restore layer shortcuts");
            Console.WriteLine("WORKSPACE_KEYS_OK");
        }
        var baseline = document.EffectsSnapshot;
        UpdateLayout();
        double fullWidth = effectsPanels[1].Bounds.Width;
        effectsView.ToggleGraph!.Invoke();
        UpdateLayout();
        if (!effectsView.FlowDivider.IsVisible || !effectsView.Tracks.IsEffectivelyVisible ||
            Math.Abs(effectsPanels[1].Bounds.Width-effectsPanels[4].Bounds.Width)>2 ||
            effectsPanels[1].Bounds.Width >= fullWidth) throw new Exception("Graph split");
        effectsView.ToggleGraph();
        UpdateLayout();
        if (effectsView.FlowDivider.IsVisible || Math.Abs(effectsPanels[1].Bounds.Width-fullWidth)>1)
            throw new Exception("Viewer width restoration");
        Console.WriteLine("GRAPH_SPLIT_OK");
        effectsView.ShowGraph!.Invoke();
        foreach (var panel in effectsPanels)
        {
            var window = panel.FloatPanel(0);
            window.UpdateLayout();
            if ((panel == effectsPanels[1] && panel.HasTabs) || !window.IsVisible) throw new Exception("Float effects panel");
            if (panel == effectsPanels[3])
            {
                model.MarkLayerKey(0,false);
                SendKey(effectsView.Tracks,Avalonia.Input.Key.Delete,Avalonia.Input.KeyModifiers.None);
                if (model.KeysOf("x") != null) throw new Exception("Floating key deletion");
                document.Undo();
                effectsView.Synchronize();
            }
            window.Close();
            UpdateLayout();
            if (!panel.HasTabs) throw new Exception("Redock effects panel");
        }
        effectsPanels[0].MovePanel(0,effectsPanels[2],0);
        effectsPanels[0].ResetGroups();
        if (effectsPanels.Any(panel => !panel.HasTabs)) throw new Exception("Reset effects dock");
        effectsPanels[0].Select(1);
        UpdateLayout();
        if (browserView.Parent != effectsBin || !browserView.IsEffectivelyVisible) throw new Exception("Effects project panel");
        effectsPanels[0].Select(0);
        Console.WriteLine("EFFECTS_DOCK_OK");
        foreach (var target in new Control[] { effectsView.LayerList, effectsView.Tracks })
        {
            var remove = target.ContextMenu!.Items.OfType<MenuItem>().Single(m => Equals(m.Tag,"Delete"));
            remove.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            if (model.Layers.Count != 1) throw new Exception("Layer context deletion");
            document.Undo();
            effectsView.Synchronize();
        }
        SendKey(effectsView.LayerList,Avalonia.Input.Key.Delete,Avalonia.Input.KeyModifiers.None);
        if (model.Layers.Count != 1) throw new Exception("Layer keyboard deletion");
        document.Undo();
        effectsView.Synchronize();
        if (document.EffectsSnapshot != baseline) throw new Exception("Undo layer deletion");
        effectsView.RunCommand("Delete");
        effectsView.RunCommand("Delete");
        if (!model.Empty) throw new Exception("Cannot delete final layer: "+model.Status);
        document.Undo();
        document.Undo();
        effectsView.Synchronize();
        if (document.EffectsSnapshot != baseline) throw new Exception("Undo final layer");
        Console.WriteLine("LAYER_DELETE_OK");
        foreach (var effects in new[] { workspaceMenu.EffectCommands,
            effectsView.LayerList.ContextMenu!.Items.OfType<MenuItem>().Single(m => Equals(m.Tag,"Effects")),
            effectsView.Tracks.ContextMenu!.Items.OfType<MenuItem>().Single(m => Equals(m.Tag,"Effects")) })
        {
            var choices=effects.Items.OfType<MenuItem>().SelectMany(group => group.Items.OfType<MenuItem>()).ToArray();
            if (choices.Length < Editor.Builtins.Length) throw new Exception("Missing effect choices");
            choices.Single(item => Equals(item.Tag,"Blur")).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            if (model.Stack.Count != 1) throw new Exception("Menu effect: "+model.Status);
            document.Undo();
            effectsView.Synchronize();
        }
        Console.WriteLine("EFFECT_MENU_OK");
        var scrollTracks = effectsView.Tracks;
        scrollTracks.SetExpanded(model,true);
        UpdateLayout();
        using (var mouse = new Pointer(449,PointerType.Mouse,true))
        {
            var point = scrollTracks.TranslatePoint(new Point(Timeline.Left + scrollTracks.VisibleWidth/2,10),this)!.Value;
            void Wheel(int steps, KeyModifiers keys) => scrollTracks.RaiseEvent(new PointerWheelEventArgs(
                scrollTracks,mouse,this,point,0,new(),keys,new Vector(0,steps)));
            var view = scrollTracks.Viewport;
            Wheel(2,KeyModifiers.Alt);
            if (view.Zoom <= 1 || Math.Abs(view.Time(.5)-.5) > .001) throw new Exception("Effects zoom anchor");
            double start = view.Start;
            Wheel(-1,KeyModifiers.None);
            if (view.Start <= start) throw new Exception("Effects horizontal scroll");
            double x = view.Start;
            effectsView.TrackScroll.Offset = default;
            Wheel(-1,KeyModifiers.Control);
            if (Math.Abs(x-view.Start) > .001 || effectsView.TrackScroll.Offset.Y <= 0)
                throw new Exception("Effects vertical scroll");
            Wheel(-4,KeyModifiers.Alt);
            if (view.Zoom != 1 || view.Start != 0) throw new Exception("Effects zoom reset");
        }
        scrollTracks.SetExpanded(model,false);
        Console.WriteLine("EFFECTS_WHEEL_OK");
        model.Add(LayerFactory.Shape(model.NextId,model.Width,model.Height));
        if(Editor.ReadProject(Convert.FromBase64String(document.EffectsSnapshot)).Scenes[0].Document["root"]!["layers"]!.AsArray().Count!=3)
            throw new Exception("Effects UI edits not committed");
        var frozen=effectsView.FreezeExport();
        model.Add(System.Text.Json.Nodes.JsonNode.Parse("""{"id":44,"source":{"solid":{"size":[640,360],"rgba":[255,0,0,255]}}}""")!.AsObject());
        model.Add(System.Text.Json.Nodes.JsonNode.Parse("""{"id":45,"start":[1,1],"source":{"solid":{"size":[640,360],"rgba":[0,255,0,255]}}}""")!.AsObject());
        effectsView.LinkClip.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        if (!shellBody.IsVisible) throw new Exception("Composition insertion: " + status.Text);
        string sceneKey = model.SceneKey;
        if (!sceneButtons.ContainsKey(sceneKey)) throw new Exception("Missing composition entry");
        SelectPage("media");
        Change(() => document.RenameComposition(sceneKey, "Oak preview"));
        selectedScenes.Add(sceneKey);
        RefreshSelection();
        UpdateLayout();
        for (int i = 0; i < 400 && scenePreview?.PreviewPending == true; i++) await Task.Delay(25);
        if (scenePreview == null || scenePreview.Model.HasError || scenePreview.PreviewPending ||
            !ScenePreviewSlot.IsEffectivelyVisible || SourceName.Text != "Oak preview" || scenePreview.Model.SceneKey != sceneKey)
            throw new Exception("Composition preview: " + scenePreview?.Model.Error);
        SceneSeek.Value = 30;
        if (scenePreview.Model.Frame != 30) throw new Exception("Composition seek");
        try { document.DeleteCompositions([sceneKey]); throw new Exception("Removed linked composition"); }
        catch (InvalidOperationException ex) when (ex.Message == "Composition in use") { }
        Change(() => document.CreateComposition("Delete me", 640, 360, 3, 30));
        var temporary = binScenes.Single(s => s.Name == "Delete me").Key;
        Change(() => document.DeleteCompositions([temporary]));
        if (sceneButtons.ContainsKey(temporary)) throw new Exception("Deleted composition still in bin");
        SelectPage("edit");
        Console.WriteLine("BIN_PREVIEW_RENAME_DELETE_OK");
        Change(() => document.NewFolder("Comps"));
        ulong destinationFolder = document.BinEntries.Single(e => e.Folder == "Comps").Id;
        Change(() => document.MoveCompositions([sceneKey],destinationFolder));
        if (sceneButtons.ContainsKey(sceneKey)) throw new Exception("Composition still in root");
        bins.SelectedItem = bins.Items.OfType<Folder>().Single(f => f.Id == destinationFolder);
        if (!sceneButtons.ContainsKey(sceneKey)) throw new Exception("Missing composition in folder");
        OpenComposition(sceneKey);
        model.Add(LayerFactory.Title(model.NextId,model.Width,model.Height));
        document.Undo();
        effectsView.Synchronize();
        SelectPage("edit");
        using (var reopened = EditorSession.RestoreOve(session.CaptureOve()))
        {
            var data = Oak.Application.ProjectDocument.ReadEffects(reopened.EffectsSnapshot());
            if (data["SceneFolders"]![sceneKey]!.GetValue<ulong>() != reopened.BinEntries().Single(e => e.Folder=="Comps").Id)
                throw new Exception("Folder reference remap");
        }
        Change(() => document.MoveCompositions([sceneKey],null));
        bins.SelectedIndex=0;
        Console.WriteLine("COMPOSITION_BIN_OK");
        var linked = document.Tracks(seq.Id).SelectMany(t => t.Blocks).Single(b => b.IsClip);
        async Task CheckColor(EditorSession editor, ulong sequence, int channel, int seconds = 0)
        {
            var frame = await editor.RenderAsync(sequence, new(seconds,1), 640,360);
            var rgb = frame.Pixels.Slice((180*640+320)*4,3).ToArray();
            if (!(rgb[channel] > .4 && rgb[channel] > rgb[1-channel] + .2 && rgb[2] < .4))
                throw new Exception("Linked composition mismatch " + string.Join(",",rgb));
        }
        await CheckColor(session,seq.Id,0);
        await CheckColor(session,seq.Id,1,1);
        if (!document.UsesScene(model.SceneKey) || linked.Name != "FX")
            throw new Exception("Missing composition reference or label");
        if (Environment.GetEnvironmentVariable("OAK_CODEC_CHECK") is { } codecOutput)
        {
            int failures=0;
            foreach (var format in ExportFormat.All)
            foreach (var option in format.VideoOptions)
            foreach (var encoding in format.AudioOptions)
            {
                var path = Path.Combine(codecOutput,$"{option.Preset}-{encoding}{format.Extension}");
                try
                {
                    await session.ExportAsync(seq.Id,path,option.Preset,false,settings:new ExportSettings(Range:(new(0,1),new(1,5))) { AudioCodec=encoding });
                    Console.WriteLine("ENCODED " + path);
                }
                catch (Exception ex) { failures++; Console.WriteLine("ENCODE_FAILED " + path + " " + ex.Message); }
            }
            if (failures != 0) throw new Exception($"{failures} codec combinations failed");
        }
        var targetTrack = document.Tracks(seq.Id).Single(t => t.Blocks.Any(b => b.Id == linked.Id));
        Change(() => document.PlaceComposition(seq,90,sceneKey,targetTrack.Id));
        if (document.Tracks(seq.Id).Single(t => t.Id == targetTrack.Id).Blocks.Count(b => b.IsClip) != 2)
            throw new Exception("Composition did not land on the requested track");
        Change(() => document.Undo());
        document.CopyCompositionTree(sceneKey);
        var copyId = Oak.Application.ProjectDocument.ReadEffects(document.EffectsSnapshot)["Scenes"]!.AsArray().Last()!["Id"]!.ToString();
        document.CompositionUses(sceneKey).First(u => u.Name.StartsWith("▤")).Replace(copyId);
        if (!document.UsesScene(copyId)) throw new Exception("Scene replacement failed");
        document.Undo();
        document.Undo();
        if (!document.UsesScene(sceneKey)) throw new Exception("Scene undo failed");
        Console.WriteLine("SCENE_USES_OK");
        var beforeMixed = document.EffectsSnapshot;
        var folderCount = document.BinEntries.Count;
        document.TransferMixedBin([destinationFolder], document.CopyBin([destinationFolder]), [sceneKey], null);
        var mixed = Oak.Application.ProjectDocument.ReadEffects(document.EffectsSnapshot);
        var clonedScene = mixed["Scenes"]!.AsArray().Last()!["Id"]!.ToString();
        var clonedFolder = document.BinEntries.Single(f => f.Folder == "Comps" && f.Id != destinationFolder).Id;
        document.RemoveFromBin([clonedFolder], document.BinRemoval([clonedFolder]), [clonedScene]);
        if (document.BinEntries.Count != folderCount) throw new Exception("Mixed removal");
        document.Undo();
        if (document.BinEntries.Count != folderCount+1 ||
            !Oak.Application.ProjectDocument.ReadEffects(document.EffectsSnapshot)["Scenes"]!.AsArray().Any(s => s!["Id"]!.ToString()==clonedScene))
            throw new Exception("Mixed undo");
        document.Undo();
        if (document.BinEntries.Count != folderCount || document.EffectsSnapshot != beforeMixed)
            throw new Exception("Mixed paste undo");
        Console.WriteLine("MIXED_BIN_UNDO_OK");
        var linkTools = new Oak.Application.AutonomousTools(document,seq,false,true);
        linkTools.Call("composition_link_clip",new(){["scene"]=0,["start"]=90});
        await CheckColor(session,seq.Id,0,3);
        linkTools.Call("undo",new());
        if (document.Tracks(seq.Id).SelectMany(t => t.Blocks).Count(b => b.IsClip) != 1)
            throw new Exception("Linked placement was not one undo step");
        sequenceViewer.Seek(15);
        if (!OpenClip(linked.Id) || !compositor.IsVisible) throw new Exception("Open linked composition: "+status.Text);
        if (model.Frame != 15) throw new Exception("Wrong composition playhead: " + model.Frame);
        model.Edit(ls => ls[^2]!["source"]!["solid"]!["rgba"] = new System.Text.Json.Nodes.JsonArray(0,255,0,255));
        SelectPage("edit");
        await CheckColor(session,seq.Id,1);
        document.Undo();
        await CheckColor(session,seq.Id,0);
        document.Redo();
        using (var reopened=EditorSession.RestoreOve(session.CaptureOve()))
            await CheckColor(reopened,reopened.VideoSequences().Single().Id,1);
        var linkedFile = Path.Combine(Path.GetTempPath(), $"oak-linked-{Guid.NewGuid():N}.mp4");
        try
        {
            await session.ExportAsync(seq.Id, linkedFile, ExportPreset.H264, false);
            using var decoder = new VideoDecoder(linkedFile);
            using var decoded = decoder.DecodeRgbaFloat(new(0,1));
            decoded.ReadPixels((pixels, stride) =>
            {
                var center = pixels.Slice(stride * (decoded.Height/2) + decoded.Width/2 * 4, 3);
                if (!(center[1] > .4 && center[0] < .4 && center[2] < .4))
                    throw new Exception("Linked composition missing in sequence export");
            });
        }
        finally { File.Delete(linkedFile); }
        Console.WriteLine("LIVE_COMPOSITION_OK");
        SelectPage("effects");
        if(Environment.GetEnvironmentVariable("OAK_LINKED_MEDIA") is { } file)
        {
            var picker = chooseFile;
            try
            {
                int layersBefore = model.Layers.Count;
                chooseFile = _ => Task.FromResult<string?>(null);
                effectsView.ImportMediaButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                if (model.Layers.Count != layersBefore || document.Sources.Count != 0)
                    throw new Exception("Cancelled import changed the composition");
                chooseFile = _ => Task.FromResult<string?>(file);
                effectsView.ImportMediaButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                if (!compositor.IsVisible || model.Selected?["source"]?["media"] == null ||
                    model.Layers.Count != layersBefore + 1 || document.Sources.Single().Path != file)
                    throw new Exception("Direct composition import: " + status.Text);
                var once = document.EffectsSnapshot;
                for (int repeat = 0; repeat < 2; repeat++)
                    effectsView.ImportMediaButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                if (model.Layers.Count != layersBefore + 1 || document.EffectsSnapshot != once)
                    throw new Exception("Repeated import created duplicate layers");
                var tracks = effectsView.Tracks;
                tracks.SetExpanded(model,true);
                if (tracks.LaneCount(model) <= model.Layers.Count) throw new Exception("Missing property rows");
                int expandedHeight=tracks.LaneCount(model);
                for (int i = model.Layers.Count - 1; i >= 0; --i)
                {
                    model.Selection = i;
                    if (tracks.LaneCount(model) != expandedHeight)
                        throw new Exception("Selection collapsed a property track");
                    tracks.SetExpanded(model,true);
                    expandedHeight=tracks.LaneCount(model);
                }
                effectsView.ImportAudioButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                if (model.Selected?["source"]?["audio"] == null || document.Sources.Count != 1)
                    throw new Exception("Audio import did not reuse footage: " + status.Text);
                document.Undo();
                document.Undo();
                Refresh();
                if (model.Layers.Count != layersBefore || document.Sources.Count != 1)
                    throw new Exception("Undo composition import changed shared footage");
                Console.WriteLine("DIRECT_MEDIA_IMPORT_OK");
            }
            finally { chooseFile = picker; }
            SelectPage("media");
            var asset = document.Sources.Single();
            ChooseMedia(asset);
            UpdateLayout();
            if (!browserView.IsEffectivelyVisible || !sourceViewer.IsEffectivelyVisible ||
                !SendToEffects.IsEnabled || sourceViewer.Id != asset.Id || SourcePath.Text != asset.Path)
                throw new Exception("Media workspace did not show the selected source");
            SendToEffects.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            if (!compositor.IsVisible) throw new Exception("Media to Effects navigation failed");
            if(!document.EffectsSnapshot.StartsWith("slots:") || Oak.Application.ProjectDocument.ReadEffects(document.EffectsSnapshot).ToJsonString().Contains(file))
                throw new Exception("Expected path-free media references: "+model.Status);
        }
        // Loading compacts the node arena. Compare footage identities by resolved
        // path, including the non-contiguous handles left by undo above.
        static string ResolvedSnapshot(EditorSession editor)
        {
            var data = Oak.Application.ProjectDocument.ReadEffects(editor.EffectsSnapshot());
            var media = data["Media"]!.AsObject();
            var files = editor.MediaItems();
            foreach (var key in media.Select(pair => pair.Key).ToArray())
                media[key] = files.Single(f => "oak:" + f.Id == media[key]!.GetValue<string>()).Path;
            return data.ToJsonString();
        }
        var folder=Directory.CreateTempSubdirectory("oak-fx-smoke-");
        try
        {
            string mp4=Path.Combine(folder.FullName,"composition.mp4");
            await effectsView.Submit(mp4,frozen);
            if(exportHistory.Last().State!=ExportState.Completed || !File.Exists(mp4))throw new Exception("Composition export: "+status.Text);
            string db=Path.Combine(folder.FullName,"project.db");
            EditorSession.CreateEmptyLibrary(db);
            string uuid=EditorSession.CopyToLibrary(db,session.CaptureOve(),"Oak",()=>{});
            using var copy=await Oak.Application.LibrarySnapshot.CreateAsync(db);
            using var loaded=EditorSession.RestoreOve(copy.ReadProject(0));
            if (ResolvedSnapshot(loaded) != ResolvedSnapshot(session)) throw new Exception("Library effects mismatch");
            var reloadedFrame = await loaded.RenderAsync(loaded.VideoSequences().Single().Id, new(0,1),640,360);
            var liveFrame = await session.RenderAsync(seq.Id,new(0,1),640,360);
            if (!reloadedFrame.Pixels.Span.SequenceEqual(liveFrame.Pixels.Span))
                throw new Exception("Reopened linked footage differs from the live timeline");
            var stale=copy.Revision(0);
            loaded.SetEffectsSnapshot(before);
            loaded.CommitLibrary(db,stale,()=>{});
            try {session.CommitLibrary(db,stale,()=>{}); throw new Exception("Overwrote newer changes");}
            catch(LibraryOperationException){}
            ShowExportQueue(exportHistory.Last());
            UpdateLayout();
            if (!JobQueue.ImportResult.IsEffectivelyVisible) throw new Exception("Missing render import action");
            JobQueue.ImportResult.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            if (!MediaWorkspace.IsVisible || !document.Sources.Any(f => f.Id == chosenMedia && f.Path == mp4))
                throw new Exception("Rendered composition not selected in the bin: " + status.Text);
            foreach (string surface in new[] { "media","edit" })
            {
                SelectPage(surface);
                if (surface=="edit") left.Select(1);
                UpdateLayout();
                SelectAllMedia(true);
                int expected = document.ProxyTargets(SelectedEntries()).Count(id =>
                    document.Proxy(id) is { CanGenerate:true, State:not ProxyState.Ready } && !pendingProxies.Contains(id));
                if (expected == 0 || selectedScenes.Count == 0 || selectedSequences.Count == 0)
                    throw new Exception("Mixed proxy fixture");
                foreach (var button in sceneButtons.Values.Concat(sequenceButtons.Values).Concat(mediaButtons.Values))
                {
                    var menu = button.ContextMenu!.Items.OfType<MenuItem>()
                        .Single(m => Equals(m.Header,Labels.Translate("avalonia.ProxyMedia","Proxy media")));
                    menu.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.SubmenuOpenedEvent));
                    if (menu.Items[0] is not MenuItem { IsEnabled:true } generate ||
                        !Equals(generate.Header,expected>1 ? $"{Labels.GenerateProxy} ({expected})" : Labels.GenerateProxy))
                        throw new Exception("Mixed proxy selection");
                }
                SelectAllMedia(false);
            }
            Console.WriteLine("MIXED_PROXY_OK");
            SelectPage("edit");
            if (browserView.Parent != binHome || sourceViewer.Parent != sourceHome)
                throw new Exception("Edit docks not restored");
        }
        finally {folder.Delete(true);}
        using var restored=EditorSession.RestoreOve(session.CaptureOve());
        if(ResolvedSnapshot(restored)!=ResolvedSnapshot(session))throw new Exception("Snapshot mismatch");
        if (Environment.GetEnvironmentVariable("OAK_LINKED_MEDIA") is { } tone)
        {
            var original = document.Sources.Single(f => f.Path == tone);
            Change(() => document.Append(seq.Id, original, 90, 105, 4));
            var source = document.Tracks(seq.Id).Where(t => t.Media == TrackMedia.Video)
                .SelectMany(t => t.Blocks).Single(b => b.FootageId == original.Id);
            var menu = timeline.ClipMenu!(source.Id);
            var command = menu.Items.OfType<MenuItem>().Single(m => Equals(m.Header, OakEffects.L.T("Create composition from clip")));
            command.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            var nameDialog = OwnedWindows.OfType<Oak.Views.RenameItemView>().Single();
            nameDialog.Fields.Children.OfType<TextBox>().Single().Text = "Trimmed composition";
            ((Panel)nameDialog.Fields.Children.Last()).Children.OfType<Button>().Single(b => b.IsDefault)
                .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            if (model.DocumentName != "Trimmed composition" || !compositor.IsVisible || model.Count != 15 || model.Assets().All(a => a.Path != tone))
                throw new Exception($"Composition from trimmed clip: {status.Text}, scene {model.SceneIndex}, frames {model.Count}");
            var key = model.SceneKey;
            Change(() => document.PlaceComposition(seq, 120, key));
            SelectPage("edit");
            var comp = document.Tracks(seq.Id).Where(t => t.Media == TrackMedia.Video)
                .SelectMany(t => t.Blocks).Single(b => b.IsClip && b.Start.Numerator == 4 * b.Start.Denominator);
            static void AssertSound(float[] actual, float[] reference, int step)
            {
                if (actual.Max(Math.Abs) < 0.01) throw new Exception("Silent composition audio");
                for (int i = 0; i < actual.Length; i++)
                    if (Math.Abs(actual[i] - reference[i/2*2*step + i%2]) > 0.0001)
                        throw new Exception($"Composition audio drift at {i}: {actual[i]} vs {reference[i/2*2*step + i%2]}");
            }
            var expected = await session.MixAsync(original.Id, 6400, 8192);
            AssertSound(await session.MixAsync(seq.Id,192000,4096),expected,1);
            Change(() => document.ClipCommand(seq.Id, [comp.Id], EditOperation.SetClipsSpeed, speed:2));
            AssertSound(await session.MixAsync(seq.Id,192000,4096),expected,2);
            using var reopenedAudio = EditorSession.RestoreOve(session.CaptureOve());
            AssertSound(await reopenedAudio.MixAsync(reopenedAudio.VideoSequences().Single().Id,192000,4096),expected,2);
            var trim = document.PlanTrim(seq.Id, comp.Id, true);
            Change(() => document.Trim(trim,121));
            var local = document.KeyframeTime(seq.Id,comp.Id,new(121,30),true);
            var first = (long)Math.Round(local.Numerator * 48000.0 / local.Denominator);
            if (first != 3200) throw new Exception("Video source clock did not advance with speed: " + first);
            AssertSound(await session.MixAsync(seq.Id,193600,2048),await session.MixAsync(original.Id,6400+first,4096),2);
            var exported = Path.Combine(Path.GetTempPath(), $"oak-mix-{Guid.NewGuid():N}.mp4");
            try
            {
                await session.ExportAsync(seq.Id,exported,ExportPreset.H264,false);
                using var check = EditorSession.Create();
                var output = check.Import(exported);
                if ((await check.MixAsync(output,195200,4096)).Max(Math.Abs) < .01)
                    throw new Exception("Missing composition audio in exported AAC");
            }
            finally { File.Delete(exported); }
            var track = document.Tracks(seq.Id).First(t => t.Media == TrackMedia.Audio);
            Change(() => document.SetTrack(track.Id, TrackSwitch.Solo, true));
            if ((await session.MixAsync(seq.Id,195200,1024)).Any(sample => sample != 0))
                throw new Exception("Composition audible despite another track being soloed");
            Change(() => document.SetTrack(track.Id, TrackSwitch.Solo, false));
            Change(() => document.ClipCommand(seq.Id, [source.Id], EditOperation.SetClipsSpeed, speed:2));
            Change(() => document.CreateClipComposition(seq, source.Id));
            SelectPage("effects");
            using var player = Editor.Player(model.Json,model.Bindings,0);
            var doubled = new float[8192];
            player.Audio(0,doubled);
            AssertSound(doubled,expected,2);
            Console.WriteLine("COMPOSITION_AUDIO_OK");
        }
        foreach (var page in new[] { "media", "edit" })
        {
            SelectPage(page);
            var create = mediaScroll.ContextMenu!.Items.OfType<MenuItem>().Single(m => Equals(m.Header,OakEffects.L.T("New composition…")));
            create.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            var form = OwnedWindows.OfType<ProjectDialog>().Single();
            form.LabelBox.Text = page;
            form.ApplyComposition.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            if (!compositor.IsVisible || model.DocumentName != page || model.HasLayer)
                throw new Exception("New empty composition from " + page + ": " + form.Problem.Text);
        }
        if (Environment.GetEnvironmentVariable("OAK_AEP_FIXTURE") is { } projectPath)
        {
            SelectPage("effects");
            effectsView.ImportAepProject(projectPath, File.ReadAllBytes(projectPath));
            model.Frame = Math.Min(60,model.Count-1);
            for (int i = 0; i < 800 && effectsView.PreviewPending; i++) await Task.Delay(25);
            Console.WriteLine($"AEP {model.DocumentName} {model.Width}x{model.Height} {model.Status}");
            if (effectsView.PreviewPending || model.HasError || model.Assets().Any(a => !a.Linked))
                throw new Exception("AEP preview: " + model.Error + " " + model.ImportReport[..Math.Min(250,model.ImportReport.Length)]);
            if (model.Width != 1920 || !model.Json.Contains("asset-")) throw new Exception("Expected AEP output scene");
            var folderId = document.BinEntries.Last(e => e.Folder == Path.GetFileNameWithoutExtension(projectPath)).Id;
            var bundle = Oak.Application.ProjectDocument.ReadEffects(document.EffectsSnapshot);
            int items = document.Sources.Count(f => document.BinEntries.Any(e => e.Id == f.Id && e.Parent == folderId));
            int comps = bundle["SceneFolders"]!.AsObject().Count(p => p.Value!.GetValue<ulong>() == folderId);
            if (items != 5 || comps != 10) throw new Exception($"AEP bin {items} {comps}");
            Console.WriteLine($"AEP_BIN_OK {comps} {items}");
            effectsPanels[0].Select(1);
            SelectBinFolder(folderId);
            foreach (bool mode in new[] { true, false })
            {
                SetBrowser(mode);
                var buttons = sceneButtons.Values.ToArray();
                SelectBinEntry(buttons[0],KeyModifiers.None);
                SelectBinEntry(buttons[3],KeyModifiers.Shift);
                SelectBinEntry(buttons[1],KeyModifiers.Control);
                SelectBinEntry(mediaButtons.Values.First(),KeyModifiers.Control);
                if (selectedScenes.Count != 3 || mediaSelection.Count != 1 || preferences.Grid != mode)
                    throw new Exception("Project panel selection");
                SelectAllMedia(false);
            }
            Console.WriteLine("AEP_SELECTION_OK");
            {
                using var player = Editor.Player(model.Json,model.Bindings,0);
                byte[] pixels = new byte[player.FrameBytes];
                player.Render(2,1,pixels);
                Console.WriteLine("AEP_FRAME_OK " + pixels.Distinct().Count());
                if (pixels.Distinct().Count() < 8) throw new Exception("Blank AEP frame");
            }
        }
        model.SetComposition("Flow",64,32,2,30,"New composition");
        if (model.DocumentName != "Flow" || model.Width != 64 || model.HasLayer) throw new Exception("New composition selection");
        effectsView.ShowGraph!.Invoke();
        model.Add(System.Text.Json.Nodes.JsonNode.Parse("""{"id":1,"source":{"solid":{"size":[64,32],"rgba":[255,0,0,255]}}}""")!.AsObject());
        model.Add(System.Text.Json.Nodes.JsonNode.Parse("""{"id":2,"source":{"solid":{"size":[64,32],"rgba":[0,255,0,255]}}}""")!.AsObject());
        model.SendToOutput(2,false);
        byte[] FrameAtZero(string json)
        {
            using var render = Editor.Player(json,model.Bindings,0);
            var bytes = new byte[render.FrameBytes];
            render.Render(0,1,bytes);
            return bytes;
        }
        var redFrame = FrameAtZero(model.Json);
        var pass = model.Branch(1);
        model.SendToOutput(1,false);
        model.SendToOutput(pass,true);
        if (!redFrame.SequenceEqual(FrameAtZero(model.Json))) throw new Exception("Graph pass changed image");
        model.Route(2,pass,-1,"");
        var greenFrame = FrameAtZero(model.Json);
        if (redFrame.SequenceEqual(greenFrame) || !FrameAtZero(model.PreviewNode(1)).SequenceEqual(redFrame))
            throw new Exception("Graph rewire / viewer failed");
        model.Route(0,pass,-1,"");
        if (FrameAtZero(model.Json).Any(b=>b!=0)) throw new Exception("Unplugged branch rendered");
        model.Route(1,pass,-1,"");
        var mix = model.Branch(pass,"KeyMix",2);
        model.Route(1,mix,0,"mask_in");
        var fxInfo = new Oak.Application.AutonomousTools(document,document.Sequences.Single(s=>s.Id==seq.Id),false,true).Call("composition_effects",new(){["scene"]=model.SceneIndex,["layer"]=mix.ToString()});
        if (fxInfo["effects"]![0]!["inputs"]!.AsArray().Count != 2) throw new Exception("Missing effect ports");
        try { model.Route(mix,pass,-1,""); throw new Exception("Cyclic graph accepted"); }
        catch (InvalidOperationException) { }
        var graphVersion = model.Version;
        model.GraphLayout(new Dictionary<ulong,Avalonia.Point>{{mix,new(510,110)}});
        if (model.Version != graphVersion) throw new Exception("Graph layout invalidated playback");
        if (!FrameAtZero(model.Json).Any(b=>b!=0)) throw new Exception("KeyMix output empty");
        model.RemoveNodes([mix]);
        if (Editor.Routed(Editor.Node(model.Layers,pass))) throw new Exception("Graph delete lost source");
        model.Add(System.Text.Json.Nodes.JsonNode.Parse("""{"id":9,"curves":{"x":[{"time":[0,1],"value":12}],"opacity":[{"time":[0,1],"value":0.5}]},"source":{"solid":{"size":[16,16],"rgba":[255,0,0,255]}}}""")!.AsObject());
        var shifted = FrameAtZero(model.PreviewNode(9));
        model.Route(9,pass,-1,"");
        if (!shifted.SequenceEqual(FrameAtZero(model.PreviewNode(pass)))) throw new Exception("Post-transform port");
        var beforeCycle = model.Json;
        try { model.Route(pass,pass,-1,""); }
        catch (InvalidOperationException) { }
        if (model.Json != beforeCycle) throw new Exception("Cycle committed");
        model.Selection = model.Layers.Count-1-model.Layers.IndexOf(Editor.Node(model.Layers,pass));
        UpdateLayout();
        var board = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(effectsPanels[4]).OfType<FlowCanvas>().Single();
        if (board.OutputScreen.X < board.Bounds.Width-205) throw new Exception("Output too far left");
        void OutputGesture(Point delta,bool cancel=false)
        {
            using var pointer = new Pointer(712,PointerType.Mouse,true);
            var origin = board.TranslatePoint(board.OutputScreen+new Point(40,14),this)!.Value;
            board.RaiseEvent(new PointerPressedEventArgs(board,pointer,this,origin,0,
                new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed),KeyModifiers.None,1));
            board.RaiseEvent(new PointerEventArgs(PointerMovedEvent,board,pointer,this,origin+delta,1,
                new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.Other),KeyModifiers.None));
            if (cancel) SendKey(board, Key.Escape, KeyModifiers.None);
            board.RaiseEvent(new PointerReleasedEventArgs(board,pointer,this,origin+delta,2,
                new(RawInputModifiers.None,PointerUpdateKind.LeftButtonReleased),KeyModifiers.None,MouseButton.Left));
        }
        board.Preview(true);
        var initialOutput = board.OutputScreen;
        var dragDelta = new Point(-84,18);
        OutputGesture(dragDelta,true);
        if (model.OutputPosition != null || board.OutputScreen != initialOutput) throw new Exception("Output drag cancellation");
        OutputGesture(dragDelta);
        if (effectsView.Solo == 0 || model.OutputPosition == null ||
            ((Vector)(board.OutputScreen-initialOutput-dragDelta)).Length > .01) throw new Exception("Output drag");
        OutputGesture(new Point(1,1));
        if (effectsView.Solo != 0) throw new Exception("Output click");
        var manual = model.OutputPosition;
        var upstream = Editor.NodeId(model.Selected!);
        model.InsertFilter("Invert",new Point(300,60),upstream);
        if (model.OutputPosition != manual) throw new Exception("Output position lost");
        if (!Editor.IsBranch(model.Selected!) || model.Selected!["effects"] == null) throw new Exception("Graph filter drop");
        board.ArrangeNodes();
        if (model.OutputPosition != null) throw new Exception("Output auto layout");
        Console.WriteLine("OUTPUT_DRAG_OK");
        board.Compare(true);
        UpdateLayout();
        for (int i=0; i<400 && effectsView.PreviewPending; i++) await Task.Delay(25);
        if (!effectsView.Comparing || model.HasError || effectsView.BeforeHost.Bounds.Width<1 ||
            effectsView.PreviewPending) throw new Exception("Graph comparison "+model.Error);
        board.Compare(false);
        Console.WriteLine("COMPARE_OK");
        board.Preview(true);
        if (effectsView.Solo == 0) throw new Exception("Solo not active");
        effectsView.ToggleGraph!();
        if (effectsView.Solo != 0) throw new Exception("Stale solo");
        var beforeBlank = model.Json;
        model.ClearLayerSelection();
        SendKey(board,Key.Delete,KeyModifiers.None);
        if (model.HasLayer || model.SelectedNodes.Count != 0 || model.Json != beforeBlank)
            throw new Exception("Empty graph selection");
        model.InsertFilter("Invert",new Point(0,0));
        if (!Editor.Routed(model.Selected!) || Editor.MainInput(model.Selected!) != 0)
            throw new Exception("Unconnected filter");
        var filterId = model.NextId;
        model.InsertFilter("Invert",new Point(250,75),9,pass);
        if (Editor.NodeId(model.Selected!) != filterId) throw new Exception("Wire selection "+model.Json);
        if (Editor.MainInput(Editor.Node(model.Layers,pass)) != Editor.PortId(model.Selected!) ||
            Editor.MainInput(model.Selected!) != Editor.PortId(Editor.Node(model.Layers,9)))
            throw new Exception("Image wire insertion "+model.Json);
        Console.WriteLine("FLOW_GRAPH_OK");
        model.Annotate([filterId],n=>n with {Comment="sample",Group="checking"});
        var snapshotNotes=Editor.ReadProject(System.Text.Encoding.UTF8.GetBytes(model.SerializeProject()));
        if (snapshotNotes.Scenes[model.SceneIndex].Annotations?["/"+filterId].Comment!="sample")
            throw new Exception("Node notes");
        model.Bypass([filterId]);
        if (model.Selected!["effects"]![0]!["enabled"]!.GetValue<bool>()) throw new Exception("Bypass");
        model.Bypass([filterId]);
        if (!model.Selected!["effects"]![0]!["enabled"]!.GetValue<bool>()) throw new Exception("Restore bypass");
        model.SelectedNodes.UnionWith([9,filterId]);
        int beforePaste=model.Layers.Count;
        SendKey(board,Key.D,OperatingSystem.IsMacOS()?KeyModifiers.Meta:KeyModifiers.Control);
        if (model.Layers.Count!=beforePaste+2 || model.SelectedNodes.Count!=2 ||
            Editor.MainInput(model.Layers[^1]!)!=Editor.PortId(model.Layers[^2]!))
            throw new Exception("Copy graph selection "+model.Status);
        Console.WriteLine("NODE_COPY_OK");
        model.SetComposition("Cross-layer keys",64,32,2,30,"New composition");
        for(int i=1;i<=2;i++)
        {
            var testSolid=System.Text.Json.Nodes.JsonNode.Parse("""{"id":1,"source":{"solid":{"size":[64,32],"rgba":[255,0,0,255]}}}""")!.AsObject();
            testSolid["id"]=(ulong)i;
            model.Add(testSolid);
            model.Frame=i*3;
            model.KeyAtCursor(false,0);
        }
        model.Marked.Clear();
        for(int i=0;i<2;i++) model.Marked.Add((i,"x",Editor.Seconds(model.RowKeys(i,"x")![0]!["time"]!)));
        model.Batch("move",.1);
        model.Frame=12;
        model.Batch("align");
        if (model.Marked.Any(k=>Math.Abs(k.Time-.4)>1e-6)) throw new Exception("Align key tracks");
        model.CopyKeys();
        model.Frame=15;
        model.PasteKeys();
        if (model.RowKeys(0,"x")!.Count!=2 || model.RowKeys(1,"x")!.Count!=2)
            throw new Exception("Cross-layer key copy");
        model.LinkScale=true;
        var scaleChannel=model.TransformRows[2];
        scaleChannel.Value="130";
        model.ChangeChannel(scaleChannel,false);
        model.LinkScale=false;
        if (Math.Abs(model.TransformRows[3].Initial-130)>.001) throw new Exception("Linked scale");
        Console.WriteLine("CROSS_LAYER_KEYS_OK");
        model.InspectorQuery="scale_";
        if (model.VisibleTransforms.Count()!=2 || model.VisibleFilters.Any()) throw new Exception("Inspector filtering");
        model.ResetVisible(true);
        model.InspectorQuery="";
        if (model.TransformRows[2].Initial!=100 || model.TransformRows[3].Initial!=100) throw new Exception("Reset scale");
        if (NodeDialog.Completion("value + wig",11).Word!="wiggle(5, 10)") throw new Exception("Expression completion");
        var formulaDialog = new NodeDialog(model);
        if (formulaDialog.ContextCompletion("prop",4).Word is not { } reference ||
            !reference.StartsWith($"property({model.PropertySources[model.Selection].Split(' ')[0]}, ",StringComparison.Ordinal))
            throw new Exception("Contextual property completion");
        formulaDialog.Close();
        var portable=System.Text.Json.Nodes.JsonNode.Parse("""[{"type_id":"test","curves":{"x":[{"value":2}]}}]""")!.AsArray();
        var saved=EffectsView.PortableStack(portable);
        portable.Clear();
        if (saved[0]!["curves"]!["x"]![0]!["value"]!.GetValue<int>()!=2) throw new Exception("Preset keys");
        Console.WriteLine("INSPECTOR_PRESETS_OK");
        effectsView.LayerFilter.Text="no-such-layer-123456";
        await Task.Delay(50);
        if (model.HasLayer || model.SelectedNodes.Count != 0) throw new Exception("Hidden layer selection");
        effectsView.LayerFilter.Text="";
        Console.WriteLine("FILTER_SELECTION_OK");
        model.SetComposition("Picker",640,360,2,30,"New composition");
        model.Add(System.Text.Json.Nodes.JsonNode.Parse("""{"id":1,"source":{"solid":{"size":[640,360],"rgba":[255,0,0,255]}}}""")!.AsObject());
        UpdateLayout();
        var solidPicker = (ParameterColorPicker)effectsView.SolidPicker.Content!;
        async Task SetSolid(string hex)
        {
            solidPicker.SwatchButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            var popup = solidPicker.Children.OfType<Avalonia.Controls.Primitives.Popup>().Single();
            var input = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(popup.Child!).OfType<TextBox>().Single();
            input.Text = hex;
            await Task.Delay(35);
            SendKey(input, Key.Enter, KeyModifiers.None);
            if (model.SolidHex != hex) throw new Exception("Solid color commit " + model.SolidHex);
        }
        await SetSolid("#00FF0080");
        var solidFrame = FrameAtZero(model.Json);
        if (solidFrame[1] <= solidFrame[0] || Math.Abs(solidFrame[3]-128)>1) throw new Exception("Solid color render");
        await SetSolid("#FF0000FF");
        Console.WriteLine("SOLID_PICKER_OK");
        effectsView.ApplyLibraryEffect("Transform");
        var shift = model.Stack.Single().Inputs.Single(i=>i.Key=="x");
        shift.Value="160";
        model.SetInput(shift);
        var shiftedPixels = FrameAtZero(model.Json);
        if (shiftedPixels[3]!=0 || shiftedPixels[320*4+3]!=255) throw new Exception("Transform filter");
        Console.WriteLine("TRANSFORM_FILTER_OK");
        model.Add(LayerFactory.Title(2,640,360));
        model.Quality = 1;
        UpdateLayout();
        var area = effectsView.ColorSampleArea;
        foreach (var host in new[] { effectsView.FillPicker,effectsView.BackgroundPicker,effectsView.StrokePicker,effectsView.GlowPicker })
        {
            var picker = (ParameterColorPicker)host.Content!;
            picker.EyedropperButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            UpdateLayout();
            if (!area.IsVisible || area.Bounds.Width<=0) throw new Exception($"Eyedropper overlay {host.Name} {area.IsVisible} {area.Bounds}");
            var origin = area.TranslatePoint(new Point(area.Bounds.Width/2,area.Bounds.Height/2),this)!.Value;
            using var pointer = new Pointer(713,PointerType.Mouse,true);
            area.RaiseEvent(new PointerPressedEventArgs(area,pointer,this,origin,0,
                new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed),KeyModifiers.None,1));
            for (int i=0;i<400 && area.IsVisible;i++) await Task.Delay(15);
            if (area.IsVisible || picker.Value.R<.95 || picker.Value.G>.05 || picker.Value.B>.05 || picker.Value.A<.95)
                throw new Exception($"Title sample {host.Name}: {picker.Value} {model.Status}");
        }
        Console.WriteLine("TITLE_PICKER_OK");
        var colorInspector = new InspectorDialog(model,effectsView);
        _ = colorInspector.ShowDialog(this);
        colorInspector.Form.Items.OfType<PropertyRow>().Single(r=>r.Label=="Source · text").Run!();
        colorInspector.UpdateLayout();
        var colorRow = colorInspector.Form.Items.OfType<PropertyRow>().Single(r=>r.IsColor);
        ((ParameterColorPicker)colorRow.Picker!).EyedropperButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        UpdateLayout();
        if (!area.IsVisible || colorInspector.IsVisible) throw new Exception("Inspector eyedropper");
        SendKey(area,Key.Escape,KeyModifiers.None);
        if (!colorInspector.IsVisible || area.IsVisible) throw new Exception("Inspector eyedropper cancel");
        colorInspector.Close();
        effectsView.ApplyLibraryEffect("ChromaKey");
        UpdateLayout();
        if (!Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(effectsView.InspectorPane)
            .OfType<ParameterColorPicker>().Any(p => p.Value == new Oak.Application.RgbaColor(0,1,0,1)))
            throw new Exception("Missing key color swatch");
        Console.WriteLine("SHARED_PICKER_OK");
        model.SetComposition("Vectors",640,360,2,30,"New composition");
        var shapesMenu = (StackPanel)((Flyout)effectsView.VectorButton.Flyout!).Content!;
        effectsView.PolygonSides.Value = 7;
        foreach (var choice in shapesMenu.Children.OfType<Button>())
        {
            int vectorCount = model.Rows.Count;
            choice.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            UpdateLayout();
            if (choice.Tag is "Freehand")
            {
                await Task.Delay(80);
                var sketch = effectsView.Sketch;
                var p = sketch.TranslatePoint(new Point(sketch.Bounds.Width/2,sketch.Bounds.Height/2),this)!.Value;
                using var pen = new Pointer(719,PointerType.Mouse,true);
                sketch.RaiseEvent(new PointerPressedEventArgs(sketch,pen,this,p,0,
                    new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed),KeyModifiers.None,1));
                sketch.RaiseEvent(new PointerEventArgs(PointerMovedEvent,sketch,pen,this,p+new Point(30,25),1,
                    new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.Other),KeyModifiers.None));
                sketch.RaiseEvent(new PointerReleasedEventArgs(sketch,pen,this,p+new Point(60,0),2,
                    new(RawInputModifiers.None,PointerUpdateKind.LeftButtonReleased),KeyModifiers.None,MouseButton.Left));
            }
            if (model.Rows.Count != vectorCount+1 || !model.IsVector) throw new Exception($"Vector {choice.Tag} {model.Status}");
            var source = model.Selected!["source"]!["vector"]!.AsObject();
            var clip = new Rect(0,0,640,360);
            var vectorBox = PathCanvas.VectorInk(model,source,clip);
            if (vectorBox.Width >= 500 || vectorBox.Height >= 320 || vectorBox.Height < 4) throw new Exception($"Vector bounds {choice.Tag}: {vectorBox}");
            if (choice.Tag is "Polygon" && source["shapes"]![0]!["contours"]![0]!["keys"]![0]!["vertices"]!.AsArray().Count != 7)
                throw new Exception("Polygon sides");
            if (choice.Tag is "Diamond")
            {
                var blur = model.FilterRows.Single(c=>c.Spec.Id=="blur");
                blur.Value="20";
                model.ChangeChannel(blur,false);
                var expanded = PathCanvas.VectorInk(model,source,clip);
                if (expanded.Width != vectorBox.Width+40 || expanded.Height != vectorBox.Height+40) throw new Exception($"Blur bounds {vectorBox} {expanded}");
            }
        }
        if (model.Rows.Count != 6 || !FrameAtZero(model.Json).Any(b=>b!=0)) throw new Exception("Vector tools");
        Console.WriteLine("VECTOR_TOOLS_OK");
        foreach (var id in new[] { "scale_x", "scale_y", "rotation", "opacity" })
        {
            UpdateLayout();
            await Task.Delay(40);
            var bar = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(effectsView.InspectorPane)
                .OfType<Slider>().Single(s=>s.Tag is Channel ch && ch.Spec.Id==id);
            bar.Value=75;
            using var mouse = new Pointer(720,PointerType.Mouse,true);
            bar.RaiseEvent(new PointerReleasedEventArgs(bar,mouse,this,new Point(),2,
                new(RawInputModifiers.None,PointerUpdateKind.LeftButtonReleased),KeyModifiers.None,MouseButton.Left));
            if (Math.Abs(model.TransformRows.Single(c=>c.Spec.Id==id).Initial-75)>.001) throw new Exception($"Slider {id} {model.Status}");
        }
        Console.WriteLine("TRANSFORM_SLIDERS_OK");
        model.ChannelIndex = 0;
        UpdateLayout();
        var fieldBox = effectsView.LaneValue;
        fieldBox.Focus();
        string? oldNumber = fieldBox.Text;
        var beforeNumber = model.Json;
        fieldBox.Text = "42";
        SendKey(fieldBox,Key.Escape,KeyModifiers.None);
        if (model.Json != beforeNumber || fieldBox.Text != oldNumber) throw new Exception("Cancel number edit");
        fieldBox.Text = "42";
        SendKey(fieldBox,Key.Enter,KeyModifiers.None);
        if (model.TransformRows[0].Initial != 42) throw new Exception("Commit number edit "+model.Status);
        Console.WriteLine("NUMBER_EDIT_OK");
        model.SetComposition("Masks",640,360,2,30,"New composition");
        model.Add(System.Text.Json.Nodes.JsonNode.Parse("""{"id":1,"source":{"solid":{"size":[640,360],"rgba":[255,0,0,255]}}}""")!.AsObject());
        effectsView.MaskSides.Value = 6;
        effectsView.PolygonMask.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        model.Frame = 24;
        model.MaskAction("key");
        model.Frame = 12;
        UpdateLayout();
        var pathEditor = effectsView.Paths;
        pathEditor.Refresh();
        Point MaskPoint(double x,double y)
        {
            double scale = Math.Min(pathEditor.Bounds.Width/640,pathEditor.Bounds.Height/360);
            return new Point(pathEditor.Bounds.Width/2+x*scale,pathEditor.Bounds.Height/2+y*scale);
        }
        var edge = MaskPoint(-45*Math.Sin(Math.PI/3),-67.5);
        if (!pathEditor.InsertMaskPoint(edge)) throw new Exception($"Mask closing edge {pathEditor.Bounds} {model.Status}");
        var maskKeys = model.Selected!["masks"]![0]!["keys"]!.AsArray();
        if (maskKeys.Count!=2 || maskKeys.Any(k=>k!["vertices"]!.AsArray().Count!=7))
            throw new Exception("Polygon mask key topology");
        if (!pathEditor.Begin(edge,KeyModifiers.None)) throw new Exception("Inserted vertex not selectable");
        pathEditor.Move(edge+new Point(0,15));
        pathEditor.Commit();
        if (model.Selected!["masks"]![0]!["keys"]!.AsArray().Count != 3) throw new Exception("Inserted vertex animation");
        model.MaskAction("remove");
        effectsView.OvalMask.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        pathEditor.Refresh();
        if (!pathEditor.InsertMaskPoint(MaskPoint(160/Math.Sqrt(2),-90/Math.Sqrt(2))))
            throw new Exception("Ellipse insertion");
        var mid = model.Selected!["masks"]![0]!["keys"]![0]!["vertices"]![1]!;
        if (Math.Abs(mid[0]!.GetValue<double>()-320-160/Math.Sqrt(2))>.01 || mid[2]!.GetValue<double>()==0 ||
            mid[4]!.GetValue<double>()==0 || !FrameAtZero(model.Json).Any(b=>b!=0))
            throw new Exception("Ellipse subdivision");
        Console.WriteLine("MASK_VERTICES_OK");
        model.MaskAction("remove");
        effectsView.RectMask.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        UpdateLayout();
        effectsView.MaskFeather.Text = "32";
        await Task.Delay(50);
        effectsView.MaskApply.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        var featherFrame = FrameAtZero(model.Json);
        int AlphaAt(int x) => featherFrame[(640*180+x)*4+3];
        Console.WriteLine($"MASK_ALPHA {model.Feather} {model.Selected!["masks"]![0]!["feather"]} {AlphaAt(144)} {AlphaAt(160)} {AlphaAt(176)} {model.Status}");
        if (model.Feather != "32" || AlphaAt(144) <= 0 || AlphaAt(144)>=AlphaAt(160) ||
            AlphaAt(160)>=AlphaAt(176) || AlphaAt(176)>=255) throw new Exception("Rectangle feather");
        Console.WriteLine("RECT_FEATHER_OK");
        model.SetComposition("Vector feather",640,360,2,30,"New composition");
        model.Add(LayerFactory.Shape(model.NextId,640,360));
        effectsView.RectMask.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        UpdateLayout();
        await Task.Delay(60);
        var hardEdge = FrameAtZero(model.Json);
        var featherBar = effectsView.FeatherSlider;
        featherBar.Value=16;
        using (var mouse = new Pointer(721,PointerType.Mouse,true))
            featherBar.RaiseEvent(new PointerReleasedEventArgs(featherBar,mouse,this,new Point(),2,
                new(RawInputModifiers.None,PointerUpdateKind.LeftButtonReleased),KeyModifiers.None,MouseButton.Left));
        var softEdge = FrameAtZero(model.Json);
        int edgePixel = (180*640+275)*4+3;
        if (hardEdge[edgePixel]!=0 || softEdge[edgePixel] is 0 or 255 || model.FeatherRadius != 16)
            throw new Exception($"Vector mask feather {hardEdge[edgePixel]} {softEdge[edgePixel]} {model.Feather}");
        effectsView.MaskFeather.Text="24";
        await Task.Delay(35);
        SendKey(effectsView.MaskFeather,Key.Enter,KeyModifiers.None);
        if (model.Selected!["masks"]![0]!["feather"]!.GetValue<double>()!=24 || featherBar.Value!=24)
            throw new Exception("Mask feather Enter");
        Console.WriteLine("VECTOR_FEATHER_OK");
        model.SetComposition("Ramp",640,360,2,30,"New composition");
        model.Add(System.Text.Json.Nodes.JsonNode.Parse("""{"id":1,"source":{"solid":{"size":[640,360],"rgba":[255,0,0,255]}},"effects":[{"type_id":"org.olivevideoeditor.Olive.ramp","params":{}}]}""")!.AsObject());
        UpdateLayout();
        var ramp = model.Stack.Single();
        if (ramp.Colors.Count!=2 || ramp.Inputs.Count(i=>i.Vector!=null)!=4 ||
            Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(effectsView.InspectorPane)
                .OfType<ParameterColorPicker>().Count(p=>p.IsEffectivelyVisible)<2)
            throw new Exception($"Ramp defaults {ramp.Colors.Count} {ramp.Inputs.Length}");
        var rampFrame = FrameAtZero(model.Json);
        var stopEditor = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(effectsView.InspectorPane)
            .OfType<RampStops>().Single(c=>c.IsEffectivelyVisible);
        stopEditor.Insert(.4);
        stopEditor.MoveStop(0,.55);
        var stopEffect=model.Selected!["effects"]![0]!;
        if (stopEffect["params"]!["stop0_pos_in"]!.GetValue<double>()!=.55 ||
            stopEffect["vectors"]!["stop0_color_in"]![0]!.GetValue<double>()!=.4 ||
            FrameAtZero(model.Json).SequenceEqual(rampFrame)) throw new Exception("Stop move");
        stopEditor.RemoveStop(0);
        if (!FrameAtZero(model.Json).SequenceEqual(rampFrame)) throw new Exception("Stop removal");
        foreach (double at in new[] {.05599,.16954,.40242}) stopEditor.Insert(at);
        UpdateLayout();
        var stopPickers = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(stopEditor)
            .OfType<ParameterColorPicker>().ToArray();
        if (stopPickers.Length != 3) throw new Exception("Missing stop color editors");
        for (int slot=0;slot<3;slot++)
        {
            var control=stopPickers[slot];
            control.SwatchButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            var popup=control.Children.OfType<Avalonia.Controls.Primitives.Popup>().Single();
            var input=Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(popup.Child!).OfType<TextBox>().Single();
            input.Text=new[] { "#FF0000FF","#00FF00FF","#0000FFFF" }[slot];
            SendKey(input,Key.Enter,KeyModifiers.None);
            if (!popup.IsOpen || model.Selected!["effects"]![0]!["vectors"]![$"stop{slot}_color_in"]![slot]!.GetValue<double>()!=1)
                throw new Exception($"Stop color {slot}");
            popup.IsOpen=false;
        }
        for(int slot=0;slot<3;slot++) stopEditor.RemoveStop(slot);
        Console.WriteLine("RAMP_STOPS_OK");
        foreach (var expression in new[] { "wiggle(5,100)", "loopOut()", "loopOut(\"pingpong\")",
            "loopOut('offset')", "valueAtTime(time - 0.5)", "Math.sin(time / 2)", "wiggle(2, 5) + Math.sin(time * Math.PI * 2) * 10", "seedRandom(8,true); random(-5,5)" })
        {
            var tree = new Formula(expression).Parse();
            if (!System.Text.Json.Nodes.JsonNode.DeepEquals(tree,new Formula(Formula.Print(tree)).Parse()))
                throw new Exception("Expression round trip: " + expression);
        }
        var prevPatch = new byte[64*64*4];
        var nextPatch = new byte[prevPatch.Length];
        new Random(42).NextBytes(prevPatch);
        for(int y=10;y<48;y++)
            Array.Copy(prevPatch,(y*64+10)*4,nextPatch,((y-4)*64+17)*4,38*4);
        var tracked = PatchTracker.Match(prevPatch,nextPatch,64,64,new Avalonia.Point(30,30)) ?? throw new Exception("Lost patch");
        if(Math.Abs(tracked.X-37)>.1 || Math.Abs(tracked.Y-26)>.1) throw new Exception("Patch tracking");
        var quad = PlaneTracker.Follow(prevPatch,nextPatch,64,64,[new(17,17),new(40,17),new(40,40),new(17,40)]);
        if(Math.Abs(quad[2].X-47)>.2 || Math.Abs(quad[2].Y-36)>.2) throw new Exception("Plane tracking");
        Console.WriteLine("MOTION_TRACK_OK");
        using (var animatedFx = new Editor())
        {
            animatedFx.Restore(Editor.ReadProject(System.Text.Encoding.UTF8.GetBytes(model.SerializeProject())),null,false);
            EffectInput PointX() => animatedFx.Stack.Single().Inputs.Single(v=>v.Key=="point0_in" && v.Component==0);
            var startX = PointX();
            animatedFx.ToggleEffect(0,startX.Key,-100,0,startX.Vector);
            animatedFx.ToggleColor(0,"color0_in",animatedFx.Stack.Single().Vectors["color0_in"]!.AsArray());
            animatedFx.EditStop(animatedFx.Stack.Single(),0,.2,new Oak.Application.RgbaColor(0,1,0,1));
            animatedFx.ToggleEffect(0,"stop0_pos_in",.2);
            animatedFx.Frame=30;
            var endX=PointX();
            endX.Value="20";
            animatedFx.SetInput(endX);
            animatedFx.EditColor(animatedFx.Stack.Single(),"color0_in",new System.Text.Json.Nodes.JsonArray(1d,0d,0d,1d));
            animatedFx.EditStop(animatedFx.Stack.Single(),0,.8,null);
            using var reopened=new Editor();
            reopened.Restore(Editor.ReadProject(System.Text.Encoding.UTF8.GetBytes(animatedFx.SerializeProject())),null,false);
            reopened.Frame=15;
            var midRow=reopened.Stack.Single();
            if (Math.Abs(Editor.Scalar(midRow.Vectors["point0_in"]![0])+40)>.001 ||
                Math.Abs(Editor.Scalar(midRow.Vectors["color0_in"]![0])-.5)>.001 ||
                Math.Abs(midRow.Stops!.Single(s=>s.Slot==0).At-.5)>.001 ||
                reopened.KeysOf("fx:0:color0_in[0]")?.Count!=2)
                throw new Exception("Effect animation round trip "+reopened.Status);
            using var player=Editor.Player(reopened.Json,reopened.Bindings,0);
            var pixelsA=new byte[player.FrameBytes];
            var pixelsB=new byte[player.FrameBytes];
            player.Render(0,1,pixelsA);
            player.Render(1,1,pixelsB);
            Console.WriteLine("COMPOSITION_BACKEND " + player.Backend);
            if (Environment.GetEnvironmentVariable("QUERCUS_WGSL_ONLY") != null &&
                player.Backend != "CPU" && !player.Backend.StartsWith("wgpu · ", StringComparison.Ordinal))
                throw new Exception("Unexpected portable compositor: " + player.Backend);
            if (pixelsA.SequenceEqual(pixelsB)) throw new Exception("Static animated effect");
            reopened.ChannelIndex=Array.FindIndex(reopened.AllSpecs,c=>c.Id=="fx:0:point0_in[0]");
            reopened.JumpKey(1);
            if (reopened.Frame!=30 || !reopened.OnKey) throw new Exception("Effect key navigation");
            reopened.Batch("remove");
            if (reopened.KeysOf("fx:0:point0_in[0]")?.Count!=1) throw new Exception("Effect key deletion");
        }
        using (var rampKeys = new Editor())
        {
            rampKeys.Restore(Editor.ReadProject(System.Text.Encoding.UTF8.GetBytes(model.SerializeProject())),null,false);
            rampKeys.Frame=50;
            rampKeys.KeyAtCursor(false,0);
            rampKeys.Frame=30;
            rampKeys.KeyAtCursor(false,0);
            var selectedKeys=rampKeys.Marked.ToArray();
            var staticInput=rampKeys.Stack.Single().Inputs.Single(i=>i.Key=="point0_in" && i.Component==0);
            staticInput.Value="12";
            rampKeys.SetInput(staticInput);
            if (rampKeys.KeysOf("fx:0:point0_in[0]") != null)
                throw new Exception("Unrelated selection created animation");
            rampKeys.AutoKey=true;
            var originalColor=Editor.Scalar(rampKeys.Stack.Single().Vectors["color0_in"]![0]);
            foreach (double red in new[] {.35,.65})
                rampKeys.EditColor(rampKeys.Stack.Single(),"color0_in",new System.Text.Json.Nodes.JsonArray(red,0d,0d,1d));
            var coord=rampKeys.Stack.Single().Inputs.Single(i=>i.Key=="point0_in" && i.Component==0);
            coord.Value="17";
            rampKeys.SetInput(coord);
            if (selectedKeys.Length!=1 || !rampKeys.Marked.SetEquals(selectedKeys) ||
                rampKeys.KeysOf("fx:0:color0_in[0]")?.Count!=2 || rampKeys.KeysOf("fx:0:point0_in[0]")?.Count!=2)
                throw new Exception("Selected key lost while editing ramp "+rampKeys.Status);
            foreach (int frame in new[]{0,50,30})
            {
                rampKeys.Frame=frame;
                double red=Editor.Scalar(rampKeys.Stack.Single().Vectors["color0_in"]![0]);
                if (Math.Abs(red-(frame>=30 ? .65 : originalColor))>.001) throw new Exception("Ramp key changed neighbouring frames");
            }
        }
        Console.WriteLine("EFFECT_ANIMATION_OK");
        var localRamp = EffectsView.NewEffect("Ramp",model);
        if (localRamp["params"]!["ramp_mode_in"]!.ToString() != "2" ||
            ramp.Inputs.Single(i=>i.Key=="ramp_mode_in").Options.Count != 3) throw new Exception("Ramp mode");
        var layered = System.Text.Json.Nodes.JsonNode.Parse(model.Json)!;
        layered["root"]!["layers"]![0]!["effects"]!.AsArray().Add((System.Text.Json.Nodes.JsonNode)localRamp);
        var stacked = FrameAtZero(layered.ToJsonString());
        int middle = 4*(180*640+320);
        if (stacked[middle] <= rampFrame[middle] || !stacked.AsSpan(0,640*4).SequenceEqual(rampFrame.AsSpan(0,640*4)))
            throw new Exception("Radial fade must retain the earlier ramp outside its radius");
        Console.WriteLine("RADIAL_STACK_OK");
        using (var probe = Editor.Player(model.Json,model.Bindings,0))
        {
            foreach (uint divisor in new uint[] { 1,2,4 })
            {
                var pixels = new byte[probe.PreviewBytes(divisor)];
                probe.Render(0,1,pixels,divisor);
                var display = new float[pixels.Length];
                probe.RenderDisplay(0,1,display,divisor);
                int stride = (int)(640/divisor)*4;
                for (int k=0;k<pixels.Length;k+=4)
                {
                    int column = k%stride;
                    if (!float.IsFinite(display[k]) || Math.Abs(display[k]-display[column])>.002 ||
                        Math.Abs(pixels[k]-pixels[column])>1 || pixels[k+3]!=255 ||
                        (column>0 && pixels[k]+1<pixels[k-4]) ||
                        (column*divisor<800 && pixels[k]>1) || (column*divisor>1720 && pixels[k]<250))
                        throw new Exception($"Ramp discontinuity {divisor} {k} {pixels[k]} {pixels[column]} {pixels[k+3]}");
                }
            }
        }
        Console.WriteLine("RAMP_PIXELS_OK");
        var rampX = ramp.Inputs.Single(i=>i.Key=="point0_in" && i.Component==0);
        rampX.Value="-250";
        model.SetInput(rampX);
        if (model.Stack.Single().Inputs.Single(i=>i.Key=="point0_in" && i.Component==0).Value!="-250" ||
            FrameAtZero(model.Json).SequenceEqual(rampFrame)) throw new Exception("Ramp coordinate render");
        Console.WriteLine("RAMP_FIELDS_OK");
        UpdateLayout();
        var rampPicker = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(effectsView.InspectorPane)
            .OfType<ParameterColorPicker>().First(p=>p.IsEffectivelyVisible && p.Value.R==0);
        rampPicker.SwatchButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        var rampPopup = rampPicker.Children.OfType<Avalonia.Controls.Primitives.Popup>().Single();
        var rampHex = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(rampPopup.Child!).OfType<TextBox>().Single();
        rampHex.Text="#FF0000FF";
        await Task.Delay(40);
        SendKey(rampHex,Key.Enter,KeyModifiers.None);
        if (model.Selected!["effects"]![0]!["vectors"]!["color0_in"]?[0]?.ToString()!="1" ||
            model.Stack.Single().Inputs.Single(i=>i.Key=="point0_in" && i.Component==0).Value!="-250")
            throw new Exception("Ramp color commit");
        UpdateLayout();
        var rampChannels = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(rampPopup.Child!).OfType<Slider>().ToArray();
        foreach (int component in new[] { 1, 2, 1 })
        {
            var slider = rampChannels[component];
            slider.Value += .125;
            slider.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyUpEvent, Key = Key.Right });
            UpdateLayout();
            await Task.Delay(35);
            if (!rampPopup.IsOpen || model.Selected!["effects"]![0]!["vectors"]!["color0_in"]![component]!.GetValue<double>() != slider.Value)
                throw new Exception("Ramp picker lost a repeated adjustment");
        }
        rampPopup.IsOpen = false;
        var pickStart = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(effectsView.InspectorPane)
            .OfType<Button>().Single(b=>b.Tag is EffectInput { Key: "point0_in", CanPick: true } && b.Content is "预览选点" or "Pick XY");
        pickStart.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        UpdateLayout();
        if (!area.IsVisible) throw new Exception("No point picker");
        var pSize = Math.Min(area.Bounds.Width/640,area.Bounds.Height/360);
        var clicked = area.TranslatePoint(new Point(area.Bounds.Width/2-160*pSize,area.Bounds.Height/2+45*pSize),this)!.Value;
        using (var pickerPointer = new Pointer(737,PointerType.Mouse,true))
            area.RaiseEvent(new PointerPressedEventArgs(area,pickerPointer,this,clicked,0,
                new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed),KeyModifiers.None,1));
        var picked = model.Selected!["effects"]![0]!["vectors"]!["point0_in"]!;
        if (area.IsVisible || Math.Abs(picked[0]!.GetValue<double>()+160)>.01 || Math.Abs(picked[1]!.GetValue<double>()-45)>.01)
            throw new Exception($"Effect coordinate pick {picked} {model.Status}");
        Console.WriteLine("EFFECT_PICK_OK");
        model.AutoKey=true;
        model.Frame=30;
        model.KeyAtCursor(false,0);
        effectsPanels[2].Select(1);
        UpdateLayout();
        effectsPanels[2].Select(0);
        UpdateLayout();
        var activePicker=Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(effectsView.InspectorPane)
            .OfType<ParameterColorPicker>().First(p=>p.IsEffectivelyVisible && p.DataContext is EffectRow && p.Value.R==1 && p.Value.G<1);
        activePicker.SwatchButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        var activePopup=activePicker.Children.OfType<Avalonia.Controls.Primitives.Popup>().Single();
        var activeHex=Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(activePopup.Child!).OfType<TextBox>().Single();
        foreach (var hexValue in new[] {"#00FF00FF","#0000FFFF"})
        {
            activeHex.Text=hexValue;
            SendKey(activeHex,Key.Enter,KeyModifiers.None);
            UpdateLayout();
            if (!activePopup.IsOpen || model.Marked.Count!=1 || model.KeysOf("fx:0:color0_in[0]")?.Count!=2)
                throw new Exception($"Gradient selection lost after panel switch {activePopup.IsOpen} marks={model.Marked.Count} keys={model.KeysOf("fx:0:color0_in[0]")?.Count} {model.Status}");
        }
        activePopup.IsOpen=false;
        model.Frame=0;
        if (Editor.Scalar(model.Stack.Single().Vectors["color0_in"]![0])!=1) throw new Exception("Gradient start overwritten");
        Console.WriteLine("RAMP_SELECTION_OK");
        effectsView.RectMask.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        UpdateLayout();
        pathEditor.Refresh();
        var vertex = MaskPoint(-160,-90);
        if (!pathEditor.Begin(vertex,KeyModifiers.None)) throw new Exception("Missing mask vertex");
        pathEditor.Move(new Point(-35,vertex.Y));
        pathEditor.Commit();
        pathEditor.Refresh();
        var pinned = new Point(9,vertex.Y);
        double EdgeX() => double.Parse(model.Selected!["masks"]![0]!["keys"]![0]!["vertices"]![0]![0]!.ToString(),System.Globalization.CultureInfo.InvariantCulture);
        var outsideX = EdgeX();
        if (!pathEditor.Begin(pinned,KeyModifiers.None)) throw new Exception("Missing offscreen mask handle");
        pathEditor.Move(pinned+new Point(55,0));
        pathEditor.Commit();
        if (Math.Abs(EdgeX()-outsideX-55/Math.Min(pathEditor.Bounds.Width/640,pathEditor.Bounds.Height/360))>.01)
            throw new Exception("Offscreen handle jumped");
        Console.WriteLine("EDGE_HANDLES_OK");
        for (int i=0; i<400 && effectsView.PreviewPending; i++) await Task.Delay(25);
        if (effectsView.PreviewPending || model.HasError) throw new Exception("Edge preview: "+model.Status);
        await Task.Delay(400);
        Console.WriteLine("EFFECTS_HOST_OK");
        Close();
    }
}
