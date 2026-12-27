using Avalonia;
using Avalonia.Automation;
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

    private readonly PanelSlot sourceHome = new(), binHome = new();

    private void UpdateMediaPreview()
    {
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

    private void SetMediaPage(bool visible)
    {
        if (MediaWorkspace.IsVisible == visible) return;
        var bin = visible ? BinSlot : binHome;
        var source = visible ? SourceSlot : sourceHome;
        (visible ? binHome : BinSlot).Children.Remove(browserView);
        (visible ? sourceHome : SourceSlot).Children.Remove(sourceViewer);
        bin.Children.Add(browserView);
        source.Children.Add(sourceViewer);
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
            var source = document.Sources.Single(f => f.Id == chosenMedia);
            SelectPage("effects");
            if (compositor.IsVisible) effectsView!.AttachSource(source.Width <= 0, false);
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
                HostSave=copy=>Pick(Operation.Save,current:!copy),
                HostHistory=HistoryStep,
                HostChanged = () =>
                {
                    undoItem.IsEnabled = undo.IsEnabled = CanUndo;
                    redoItem.IsEnabled = redo.IsEnabled = CanRedo;
                    UpdateHistory();
                },
                QueueWindow=()=>ShowExportQueue(),
                SelectedFootage=()=>chosenMedia,
                Submit=(path,job)=>Export(0,path,ExportPreset.H264,false,null,composition:job)
            };
            try {view.Connect(document,selected??DefaultFormat);}
            catch {view.Dispose();throw;}
            view.Model.PropertyChanged += (_, e) =>
            {
                if (compositor.IsVisible && e.PropertyName == nameof(Editor.Status))
                    status.Text = view.Model.Status;
            };
            compositor.Content=effectsView=view;
        }
        if(!fx) effectsView?.Deactivate();
        SetMediaPage(id == "media");
        shellBody.IsVisible = id == "edit";
        Delivery.IsVisible = id == "deliver";
        if (!Delivery.IsVisible) ExportSlot.Content = null;
        compositor.IsVisible=fx;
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
        SelectPage("media");
        SelectPage("effects");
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
        model.Add(LayerFactory.Shape(model.NextId,model.Width,model.Height));
        if(Editor.ReadProject(Convert.FromBase64String(document.EffectsSnapshot)).Scenes[0].Document["root"]!["layers"]!.AsArray().Count!=3)
            throw new Exception("Effects UI edits not committed");
        var frozen=effectsView.FreezeExport();
        if(Environment.GetEnvironmentVariable("OAK_LINKED_MEDIA") is { } file)
        {
            document.Import(file);
            Refresh();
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
            if(loaded.EffectsSnapshot()!=document.EffectsSnapshot)throw new Exception("Library effects mismatch");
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
            SelectPage("edit");
            if (browserView.Parent != binHome || sourceViewer.Parent != sourceHome)
                throw new Exception("Edit docks not restored");
        }
        finally {folder.Delete(true);}
        using var restored=EditorSession.RestoreOve(session.CaptureOve());
        if(restored.EffectsSnapshot()!=document.EffectsSnapshot)throw new Exception("Snapshot mismatch");
        await Task.Delay(400);
        Console.WriteLine("EFFECTS_HOST_OK");
        Close();
    }
}
