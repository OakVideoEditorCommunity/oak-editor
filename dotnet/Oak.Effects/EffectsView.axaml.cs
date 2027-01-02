using Avalonia.VisualTree;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Quercus;

namespace OakEffects;

public sealed partial class EffectsView : UserControl, IDisposable
{
    readonly Editor vm;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(12) };
    readonly Stopwatch clock = new();
    int origin;
    AudioPreview? audio;

    CompositionPlayer? player;
    long loaded = -1;
    uint previewBudget = 128;
    int cacheEpoch, loadedEpoch = -1;
    void ResetPreview(object? sender, RoutedEventArgs e)
    {
        previewBudget = CacheChoice.SelectedIndex switch
        {
            0 => 0,
            2 => 256,
            3 => 512,
            4 => 1024,
            _ => 128
        };
        if (DiskCache.IsChecked == true)
            previewBudget |= CompositionPlayer.DiskCacheFlag;
        cacheEpoch++;
        Request();
    }
    internal Action? ShowGraph, ToggleGraph;
    internal ulong Solo;
    internal bool Comparing;
    CompositionPlayer? beforePlayer;
    WriteableBitmap? beforeBitmap;
    internal void PreviewGraph(ulong id,bool compare=false)
    {
        if (Solo == id && Comparing==compare) return;
        Comparing=compare;
        BeforeHost.IsVisible=compare;
        ((Grid)BeforeHost.Parent!).ColumnDefinitions[0].Width=compare ? GridLength.Star : new GridLength(0);
#if OAK_WAYLAND
        if (!compare) beforeSurface?.Hide();
#endif
        Solo = id;
        cacheEpoch++;
        UpdateHandles();
        Request();
    }
    void OpenGraph(object? sender, RoutedEventArgs e)
    {
        if (ToggleGraph != null) ToggleGraph();
        else OpenNodes(sender,e);
    }
    internal async void OpenNodes(object? sender, RoutedEventArgs e)
    {
        if (!vm.HasLayer)
            return;
        vm.Playing = false;
        await new NodeDialog(vm).ShowDialog(Owner);
    }
    WriteableBitmap? bitmap;
    byte[] previewBuffer = [];
    bool busy, pending, closed;
    internal bool PreviewPending => busy;

    public EffectsView() : this(new Editor())
    {
        if (Design.IsDesignMode)
            return;
        SetupDisplay();
        vm.RenderRequested += Request;
        Loaded += (_, _) => Request();
    }

    internal EffectsView(Editor editor)
    {
        InitializeComponent();
        DataContext = vm = editor;
        Tracks.InspectRow=(mask,effect)=>
        {
            RevealInspector?.Invoke();
            if (mask>=0) vm.MaskIndex=mask;
            else vm.InspectorQuery="";
            Dispatcher.UIThread.Post(()=>
            {
                if (mask>=0) MaskFeather.BringIntoView();
                else EffectStack.ContainerFromIndex(effect)?.BringIntoView();
            });
        };
        Tracks.EditKeyValue = () => { LaneValue.Focus(); LaneValue.SelectAll(); };
        Tracks.KeyDown += (_, e) =>
        {
            // Handle paging before the enclosing ScrollViewer consumes it.
            if (!readOnlyPreview && !e.Handled && (e.Key is Key.PageUp or Key.PageDown) && TimelineShortcut(e))
                e.Handled=true;
        };
        if (Design.IsDesignMode)
            return;
        SetupPresets();
        SetupTitleColors();
        vm.LoadPlugins();
        WireLayerSelection();
        SetupLayerTools();
        DeveloperJson.IsVisible = Environment.GetEnvironmentVariable("OAK_DEVELOPER") == "1";
        GuideX.ValueChanged+=(_,_)=>Request();
        GuideY.ValueChanged+=(_,_)=>Request();
        WireTimelineNavigation();
        Handles.Changed += () => { cacheEpoch++; Request(); };
        Paths.PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty) UpdateHandles(); };
        Handles.SizeChanged += (_, _) => { if (UsePlane) Request(); };
        vm.TimelineChanged += () => { Handles.Refresh(); Curves.InvalidateVisual(); Tracks.InvalidateMeasure(); Tracks.InvalidateVisual(); Paths.Refresh(); };
        vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(Editor.Selection))
            {
                Handles.Refresh();
                Dispatcher.UIThread.Post(Request);
            }
            if (args.PropertyName == nameof(Editor.PlayIcon)) UpdateHandles();
            if (args.PropertyName is nameof(Editor.ChannelIndex) or nameof(Editor.AnimatedOnly))
            {
                var layer = vm.Selected;
                Dispatcher.UIThread.Post(() => { if (layer != null && layer == vm.Selected) Tracks.Reveal(vm); });
            }
        };
        vm.Paused += () => { audio?.Dispose(); audio = null; timer.Stop(); };
        timer.Tick += (_, _) =>
        {
            if (!vm.Playing)
            {
                timer.Stop();
                return;
            }
            vm.Frame = vm.LoopStart + (origin - vm.LoopStart + (int)((audio?.Seconds ?? clock.Elapsed.TotalSeconds) * vm.Fps)) % (vm.LoopEnd - vm.LoopStart);
        };
    }
    public void Dispose()
    {
        closed = true;
        tracking?.Cancel();
        vm.Playing=false;
            timer.Stop();

            if (!busy) { player?.Dispose(); beforePlayer?.Dispose(); }
            beforeBitmap?.Dispose();
            bitmap?.Dispose();
            profile?.Dispose();
            vm.Dispose();
    }

    // Serialize native calls. During a scrub only the newest pending frame matters.
    async void Request()
    {
        pending = true;
        if (busy || closed || !IsEffectivelyVisible)
            return;
        busy = true;
        try
        {
            while (pending && !closed && IsEffectivelyVisible)
            {
                pending = false;
                var version = vm.Version;
                var divider = vm.Divider;
                var frame = vm.Frame;
                var fps = vm.Fps;
                bool compare=Comparing;
                byte[]? beforeBytes=null;
                bool native = UsePlane;
                bool pq = OutputChoice.SelectedIndex == 1;
#if OAK_WAYLAND
                float[]? pixels = null, beforePixels=null;
                int width = (vm.Width+(int)divider-1)/(int)divider;
                int height = (vm.Height+(int)divider-1)/(int)divider;
#endif
                var sample = titleSample;
                byte[]? snapshot = null;
                int epoch = cacheEpoch;
                uint budget = previewBudget;
                try
                {
                    string? json = version == loaded && epoch == loadedEpoch ? null : Solo != 0 && vm.Layers.Any(l => Editor.NodeId(l!) == Solo) ? vm.PreviewNode(Solo) : Handles.PreviewJson ?? DraftJson();
                    var beforeJson=compare && json!=null ? vm.PreviewNode(Solo,true) : null;
                    var files = json == null ? null : vm.Bindings;
                    var result = await Task.Run(() =>
                    {
                        if (json != null)
                        {
                            using var scene = Composition.Load(System.Text.Encoding.UTF8.GetBytes(json));
                            if (player == null)
                                player = scene.CreatePlayer(files!, budget);
                            else
                                player.Replace(scene, files!, budget);
                            if (beforeJson!=null)
                            {
                                using var prior=Composition.Load(System.Text.Encoding.UTF8.GetBytes(beforeJson));
                                if (beforePlayer==null) beforePlayer=prior.CreatePlayer(files!,budget);
                                else beforePlayer.Replace(prior,files!,budget);
                            }
                            else { beforePlayer?.Dispose(); beforePlayer=null; }
                            loaded = version;
                            loadedEpoch = epoch;
                        }
                        int length = player!.PreviewBytes(divider);
                        var (n, d) = Editor.Time(frame / fps);
#if OAK_WAYLAND
                        if (native)
                        {
                            if (compare)
                            {
                                beforePixels=beforeSurface!.Acquire(length);
                                beforePlayer!.RenderDisplay(n,d,beforePixels,divider,pq);
                            }
                            pixels = surface!.Acquire(length);
                            player.RenderDisplay(n, d, pixels, divider, pq);
                            // Text colors are straight sRGB bytes, independent of the
                            // display profile, PQ transfer and transform handles.
                            if (sample != null && Oak.Application.EyedropperColorMath.TryPixel(
                                sample.Unit.X,sample.Unit.Y,1,1,width,height,out int x,out int y))
                                snapshot = player.SamplePixel(n,d,divider,x,y);
                            return player.Backend;
                        }
#endif
                        if (previewBuffer.Length != length)
                            previewBuffer = new byte[length];
                        if (compare)
                        {
                            beforeBytes=new byte[length];
                            beforePlayer!.Render(n,d,beforeBytes,divider);
                        }
                        player.Render(n, d, previewBuffer, divider);
                        return player.Backend;
                    });
                    if (closed || !IsEffectivelyVisible || epoch != cacheEpoch || version != vm.Version || divider != vm.Divider || (!vm.Playing && frame != vm.Frame))
                        continue;
                    if (native != UsePlane || pq != (OutputChoice.SelectedIndex == 1))
                        continue;
#if OAK_WAYLAND
                    if (pixels != null)
                    {
                        int div = (int)divider;
                        if (beforePixels!=null)
                        {
                            BeforeViewer.IsVisible=false;
                            beforeSurface!.Show(beforePixels,new(width,height),pq,BeforeHost.Bounds.Size);
                        }
                        Guides(width,height,pixels,null,pq);
                        Handles.Paint(pixels,(vm.Width + div - 1) / div,(vm.Height + div - 1) / div,pq);
                        surface!.Show(pixels, new((vm.Width + div - 1) / div, (vm.Height + div - 1) / div), pq, SurfaceHost.Bounds.Size);
                        Viewer.IsVisible = false;
                    }
                    else
#endif
                    {
                        HidePlane();
                        if (beforeBytes!=null)
                        {
                            BeforeViewer.IsVisible=true;
                            Present(beforeBytes,BeforeViewer,ref beforeBitmap);
                        }
                        var display=previewBuffer;
                        if (Checker.IsChecked==true || Rulers.IsChecked==true || SafeFrames.IsChecked==true || CrossGuide.IsChecked==true)
                        {
                            display=(byte[])previewBuffer.Clone();
                            Guides((vm.Width+(int)divider-1)/(int)divider,(vm.Height+(int)divider-1)/(int)divider,null,display,false);
                        }
                        Present(display,Viewer,ref bitmap);
                        Signal.Text = "SDR · 8 bit";
                    }
                    Tracks.Previewed(version,epoch,frame,divider,budget,native ? checked(16*((vm.Width+(int)divider-1)/(int)divider)*((vm.Height+(int)divider-1)/(int)divider)) : previewBuffer.Length);
                    vm.Backend = result;
                    if (sample != null && sample == titleSample)
                        FinishTitleSample(snapshot ?? previewBuffer, (int)divider);
                    vm.Error = "";
                }
                catch (Exception ex)
                {
                    if (version == vm.Version && epoch == cacheEpoch && divider == vm.Divider && (vm.Playing || frame == vm.Frame))
                    {
                        vm.Playing = false;
                        StopTitleSample();
                        vm.Error = ex.Message;
                        HidePlane();
                        Viewer.Source = null;
                    }
                }
            }
        }
        finally { busy = false; if (closed) { player?.Dispose(); beforePlayer?.Dispose(); } }
    }

    void Present(byte[] bytes,Image target,ref WriteableBitmap? bitmap)
    {
        int div = (int)vm.Divider;
        var size = new PixelSize((vm.Width + div - 1) / div, (vm.Height + div - 1) / div);
        if (bytes.Length != checked(size.Width * size.Height * 4))
            throw new InvalidDataException("Unexpected preview size");
        if (bitmap?.PixelSize != size)
        {
            bitmap?.Dispose();
            bitmap = new WriteableBitmap(size, new Vector(96, 96), PixelFormat.Rgba8888, AlphaFormat.Unpremul);
        }
        bytes = ApplyProfile(bytes);
        using (var buffer = bitmap.Lock())
        {
            int stride = size.Width * 4;
            if (stride == buffer.RowBytes)
                Marshal.Copy(bytes, 0, buffer.Address, bytes.Length);
            else
                for (int y = 0; y < size.Height; y++)
                    Marshal.Copy(bytes, y * stride, buffer.Address + y * buffer.RowBytes, stride);
        }
        target.Source = bitmap;
        target.InvalidateVisual();
    }

    void ToggleHandles(object? sender, RoutedEventArgs args) => UpdateHandles();
    void UpdateHandles()
    {
        var visible = Solo == 0 && HandleToggle.IsChecked == true && !Paths.IsVisible && !vm.Playing;
        if (Handles.IsVisible == visible) return;
        Handles.IsVisible = visible;
        Handles.Refresh();
        Request();
    }
    void CenterLayer(object? sender, RoutedEventArgs args) => Handles.Center(sender == CenterHorizontal);

    void ShowPaths(object? s, RoutedEventArgs e)
    {
        vm.Playing = false;
        Paths.Motion = false;
        Paths.IsVisible = !Paths.IsVisible;
        Paths.Refresh();
    }
    void Seek(int frame)
    {
        vm.Playing = false;
        vm.Frame = frame;
    }
    void Start(object? s, RoutedEventArgs e) => Seek(0);
    void Previous(object? s, RoutedEventArgs e) => Seek(vm.Frame - 1);
    void Next(object? s, RoutedEventArgs e) => Seek(vm.Frame + 1);
    void Play(object? s, RoutedEventArgs e)
    {
        if (!vm.Playing && (vm.Frame < vm.LoopStart || vm.Frame >= vm.LoopEnd))
            vm.Frame = vm.LoopStart;
        vm.Playing = !vm.Playing;
        origin = vm.Frame;
        clock.Restart();
        if (vm.Playing)
        {
            if (vm.HasAudio && Mute.IsChecked != true)
                audio = new AudioPreview(vm, message =>
                {
                    audio?.Dispose();
                    audio = null;
                    origin = vm.Frame;
                    clock.Restart();
                    vm.Status = L.T("Silent preview · ") + message;
                });
            timer.Start();
        }
        else
            timer.Stop();
    }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!readOnlyPreview) HandleEffectsKey(e);
    }

    internal void AttachFloating(Window window)
    {
        window.KeyDown += (_, e) => HandleEffectsKey(e);
    }

    internal void HandleEffectsKey(KeyEventArgs e)
    {
        if (e.Key == Key.S && (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0)
        {
            e.Handled = true;
            _ = SaveProject(e.KeyModifiers.HasFlag(KeyModifiers.Shift));
            return;
        }
        if (e.Handled || e.Source is TextBox ||
            e.Source is Visual source && source.GetVisualAncestors().Any(v=>v is TextBox))
            return;
        if (WorkspaceShortcut(e) || TimelineShortcut(e)) { e.Handled=true; return; }
        if ((e.KeyModifiers & KeyModifiers.Alt)!=0) return;
        if ((e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0)
        {
            switch (e.Key)
            {
                case Key.F9:
                    Change(() => vm.Batch("out"));
                    break;
                case Key.A:
                    vm.MarkAll();
                    break;
                case Key.C:
                    vm.CopyKeys();
                    break;
                case Key.V:
                    Change(vm.PasteKeys);
                    break;
                case Key.Z:
                    HostHistory(e.KeyModifiers.HasFlag(KeyModifiers.Shift));
                    break;
                default:
                    return;
            }
            e.Handled = true;
            return;
        }
        if (vm.HasLayer && e.Key is Key.B or Key.N)
        {
            Change(() => vm.SetRange(e.Key == Key.B ? "begin" : "end"));
            e.Handled = true;
            return;
        }
        if (e.Key == Key.F9)
        {
            Change(() => vm.Batch(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? "in" : "ease"));
            e.Handled = true;
            return;
        }
        if (e.Key is Key.Delete or Key.Back && vm.HasLayer)
        {
            var target = e.Source as Visual;
            bool layerList = target == LayerList || target?.GetVisualAncestors().Contains(LayerList) == true;
            if (target == Tracks && vm.Marked.Count > 0) RemoveKeys(this,e);
            else if (layerList || target == Handles || target == Tracks && Tracks.LayerSelected) DeleteLayer();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Space)
        {
            Play(this, e);
            e.Handled = true;
        }
    }

    async Task<string?> Pick(string title, params string[] patterns)
    {
        vm.Playing = false;
        var items = await Owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = L.T(title),
            FileTypeFilter = [new FilePickerFileType(L.T(title)) { Patterns = patterns }]
        });
        return items.FirstOrDefault()?.TryGetLocalPath();
    }
    async Task<string?> Destination(string ext)
    {
        vm.Playing = false;
        var item = await Owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            DefaultExtension = ext,
            SuggestedFileName = "Composition." + ext,
            FileTypeChoices = [new FilePickerFileType(ext) { Patterns = ["*." + ext] }]
        });
        var path = item?.TryGetLocalPath();
        if (path != null && !path.EndsWith("." + ext, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Choose a ." + ext + " file");
        return path;
    }
    void ToggleMute(object? s, RoutedEventArgs e)
    {
        if (!vm.Playing)
            return;
        vm.Playing = false;
        Play(s, e);
    }

    void Change(Action action)
    {
        try
        {
            vm.Status = "Ready";
            action();
        }
        catch (Exception ex) { vm.Status = ex.Message; }
    }
    void Undo(object? s, RoutedEventArgs e) => HostHistory(false);
    void Redo(object? s, RoutedEventArgs e) => HostHistory(true);
    void AddText(object? s, RoutedEventArgs e) => Change(() => vm.Add(LayerFactory.Title(vm.NextId, vm.Width, vm.Height)));
    void Delete(object? s, RoutedEventArgs e) => DeleteLayer();
    // Draft changes are coalesced by Request. They never enter the project journal.
    (object Owner, long Version, int Frame, int Layer, JsonNode Scene, Action<JsonArray> Apply)? draft;
    void PreviewDraft(object owner, Action<JsonArray> apply)
    {
        if (!vm.HasLayer || vm.Playing || Solo!=0) return;
        var scene = draft is {} d && d.Owner == owner && d.Version == vm.Version &&
            d.Frame == vm.Frame && d.Layer == vm.Selection ? d.Scene : JsonNode.Parse(vm.Json)!;
        draft = (owner,vm.Version,vm.Frame,vm.Selection,scene,apply);
        cacheEpoch++;
        Request();
    }
    void EndDraft(object owner)
    {
        if (draft?.Owner!=owner) return;
        draft=null;
        cacheEpoch++;
        Request();
    }
    string DraftJson()
    {
        if (draft is not {} d || d.Version!=vm.Version || d.Frame!=vm.Frame || d.Layer!=vm.Selection)
            return vm.Json;
        var layers = d.Scene["root"]!["layers"]!.AsArray();
        layers[vm.Index] = vm.Selected!.DeepClone();
        d.Apply(layers);
        return d.Scene.ToJsonString();
    }
    void SliderPreview(object? sender, Avalonia.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (sender is Slider cancelled && cancelled == cancelledSlider && cancelled.Value != cancelledValue)
        {
            cancelled.Value = cancelledValue;
            return;
        }
        if (sender is Slider { Tag: Channel c } slider && activeSlider == slider && c.Editable && vm.Channels.Contains(c))
            PreviewDraft(slider,ls=>vm.WriteTransform(ls,new() { [c.Spec.Id]=e.NewValue/c.Spec.Factor }));
    }
    void SliderLoaded(object? sender, RoutedEventArgs e)
    {
        var slider = (Slider)sender!;
        slider.RemoveHandler(PointerPressedEvent, SliderPressed);
        slider.AddHandler(PointerPressedEvent, SliderPressed, RoutingStrategies.Tunnel);
        slider.ValueChanged -= SliderPreview;
        slider.ValueChanged += SliderPreview;
        slider.RemoveHandler(PointerReleasedEvent, SliderReleased);
        slider.AddHandler(PointerReleasedEvent, SliderReleased, RoutingStrategies.Bubble, true);
    }
    void SliderReleased(object? sender, PointerReleasedEventArgs e)
    {
        var slider = (e.Source as Avalonia.Visual)?.GetSelfAndVisualAncestors().OfType<Slider>().FirstOrDefault();
        if (cancelledSlider == slider && slider != null)
        {
            cancelledSlider = null;
            return;
        }
        activeSlider = null;
        CommitSlider(slider);
    }
    void SliderKey(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown)
            CommitSlider(sender as Slider);
    }
    void CommitSlider(Slider? slider)
    {
        if (slider != null) EndDraft(slider);
        if (slider != null && slider == FeatherSlider && vm.HasMask)
        {
            vm.Feather = slider.Value.ToString("0.##",System.Globalization.CultureInfo.InvariantCulture);
            Change(() => vm.MaskAction("apply"));
            return;
        }
        if (slider?.Tag is not Channel channel || !channel.HasSlider || Math.Abs(slider.Value - channel.Initial) < 1e-7)
            return;
        channel.Value = slider.Value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        Change(() => vm.ChangeChannel(channel, false));
    }
    void ApplyText(object? s, RoutedEventArgs e) => Change(vm.ApplyText);
    internal void RemoveKeys(object? sender, RoutedEventArgs e) => Change(() => vm.Batch("remove"));
    void Keyframe(object? s, RoutedEventArgs e) => Change(() => vm.ChangeChannel(vm.Channels.ElementAt(vm.ChannelIndex), true));
    void NextKey(object? s, RoutedEventArgs e) => vm.JumpKey(1);
    void PrevKey(object? s, RoutedEventArgs e) => vm.JumpKey(-1);
    void CycleMode(object? s, RoutedEventArgs e) => Change(() => vm.Interpolation((vm.ModeIndex + 1) % 3));
    void ToggleKey(object? s, RoutedEventArgs e) => Change(() => vm.ChangeChannel((Channel)((Control)s!).Tag!, true));
    void EffectUp(object? s, RoutedEventArgs e) => Change(() => vm.MoveEffect(((EffectRow)((Control)s!).Tag!).Index, -1));
    void EffectDown(object? s, RoutedEventArgs e) => Change(() => vm.MoveEffect(((EffectRow)((Control)s!).Tag!).Index, 1));
    async void Properties(object? s, RoutedEventArgs e)
    {
        vm.Playing = false;
        await new InspectorDialog(vm,this).ShowDialog(Owner);
    }
    async void Vertices(object? s, RoutedEventArgs e)
    {
        vm.Playing = false;
        await new VertexDialog(vm).ShowDialog(Owner);
    }
    async void EditLayer(object? s, RoutedEventArgs e)
    {
        vm.Playing = false;
        await new LayerDialog(vm).ShowDialog(Owner);
    }
    void ToggleLayer(object? s, RoutedEventArgs e)
    {
        if (s is Button { Tag: LayerRow row })
            Change(() => vm.Edit(ls =>
            {
                var layer = ls[ls.Count - 1 - row.Index]!;
                layer["enabled"] = !(layer["enabled"]?.GetValue<bool>() ?? true);
            }));
    }
    internal static JsonObject NewEffect(string name, Editor? editor = null, ulong? blendPort = null)
    {
        if (editor?.Plugins.ContainsKey(name) == true)
        {
            var parameters = new JsonObject();
            var types = new JsonObject();
            foreach (var (id,kind,value) in EditorSession.CompositionParameters(name))
            {
                parameters[id] = value;
                if (kind != "float") types[id] = kind;
            }
            return new JsonObject { ["type_id"]=name, ["params"]=parameters, ["param_types"]=types };
        }
        name = name.ToLowerInvariant();
        object values = name switch
        {
            "tint" => LayerFactory.Fields(("amount",100)),
            "posterize" => LayerFactory.Fields(("levels",6)),
            "vignette" => LayerFactory.Fields(("amount",65),("radius",45)),
            "particles" => LayerFactory.Fields(("spacing",90),("radius",4),("speed_x",10),("speed_y",60),
                ("life",4),("seed",1),("gravity",0),("mix",0)),
            "perspective" => LayerFactory.Fields(("rotate_x",0),("rotate_y",25),("depth",0),("focal",1200),
                ("camera_x",0),("camera_y",0),("light",0),("ambient",100)),
            "transform" => LayerFactory.Fields(("x",0),("y",0),("scale_x",100),("scale_y",100),
                ("rotation",0),("opacity",100),("anchor_x",0),("anchor_y",0)),
            "chromakey" => LayerFactory.Fields(("lower_tolerance_in", 0.05), ("upper_tolerance_in", 0.25), ("mask_only_in", 0), ("invert_in", 0)),
            "colordifferencekey" => LayerFactory.Fields(("shadows_in", 0), ("highlights_in", 1), ("mask_only_in", 0)),
            "colormatrix" => Enumerable.Range(0, 16).ToDictionary(i => "m" + i, i => i % 5 == 0 ? 1 : 0),
            "dropshadow" => LayerFactory.Fields(("distance_in", 10), ("angle_in", 45), ("radius_in", 6), ("opacity_in", 0.7)),
            "crop" => LayerFactory.Fields(("left_in", 0.05), ("right_in", 0.05), ("top_in", 0.05), ("bottom_in", 0.05), ("feather_in", 0)),
            "noise" => LayerFactory.Fields(("strength_in", 0.3)),
            "gamma" => LayerFactory.Fields(("gamma_in", 1.25)),
            "blur" => LayerFactory.Fields(("radius_in", 5)),
            "stroke" or "dilate" or "erode" => LayerFactory.Fields(("radius_in", 3)),
            "dirblur" => LayerFactory.Fields(("amount_in", 8), ("angle_in", 45)),
            "opacity" => LayerFactory.Fields(("opacity_in", 0.6)),
            "saturation" => LayerFactory.Fields(("saturation_in", 0.4)),
            "sharpen" => LayerFactory.Fields(("amount_in", 1)),
            _ => LayerFactory.Fields()
        };
        var fx = LayerFactory.Object(LayerFactory.Fields(("type_id", "org.olivevideoeditor.Olive." + name), ("params", values)));
        if (name is "keymix" or "merge")
        {
            if (blendPort == null && (editor == null || editor.Index < 1))
                throw new InvalidOperationException(L.T("Add a lower source layer first"));
            fx["sources"] = new JsonObject { ["blend_in"] = blendPort.HasValue ? JsonValue.Create(blendPort.Value) : editor!.Layers[editor.Index - 1]!["id"]!.DeepClone() };
        }
        if (name == "ramp" && editor != null)
        {
            var source = editor.Selected?["source"] as JsonObject;
            var size = (source?.FirstOrDefault().Value as JsonObject)?["size"];
            double half = (size?[0]?.GetValue<int>() ?? editor.Width)/2d;
            if (editor.Selected?["effects"] is JsonArray stack && stack.Any(e => e?["type_id"]?.ToString() == "org.olivevideoeditor.Olive.ramp"))
            {
                fx["params"]!["ramp_mode_in"] = 2;
                fx["vectors"] = LayerFactory.Fields(("point0_in",new[] { 0d,0d }),("point1_in",new[] { half/2,0d }),
                    ("color0_in",new[] { 1d,1d,1d,1d }));
            }
            else
                fx["vectors"] = LayerFactory.Fields(("point0_in",new[] { -half,0d }),("point1_in",new[] { half,0d }));
        }
        if (name == "particles")
            fx["vectors"] = LayerFactory.Fields(("color_in",new[] {1d,1d,1d,1d}));
        if (name == "tint")
            fx["vectors"] = LayerFactory.Fields(("color0_in",new[] {0d,0d,0d,1d}),("color1_in",new[] {1d,1d,1d,1d}));
        if (name == "chromakey")
            fx["vectors"] = LayerFactory.Object(LayerFactory.Fields(("color_key", new[] { 0, 1, 0, 1 })));
        return fx;
    }
    internal Action<string>? LibraryUsed;
    void AddEffect(object? s, RoutedEventArgs e) => Change(() =>
    {
        var name = vm.Effects[vm.EffectIndex];
        vm.Edit(ls =>
        {
            var effects = (ls[vm.Index]!["effects"] ??= new JsonArray()).AsArray();
            if (vm.Effects[vm.EffectIndex]=="Perspective" && effects.Any(e => e?["type_id"]?.ToString()=="org.olivevideoeditor.Olive.perspective"))
                throw new InvalidOperationException(L.T("This layer already has a perspective plane"));
            effects.Add((JsonNode)NewEffect(name, vm));
        });
        vm.InspectorQuery="";
        LibraryUsed?.Invoke(name);
    });
    void SetInput(object? s, RoutedEventArgs e)
    {
        if (s is Button { Tag: EffectInput input })
            Change(() => vm.SetInput(input));
    }
    void ToggleEffect(object? s, RoutedEventArgs e)
    {
        if (s is CheckBox { Tag: EffectRow row })
            Change(() => vm.Edit(ls =>
            ls[vm.Index]!["effects"]![row.Index]!["enabled"] = !row.Enabled));
    }
    void RemoveEffect(object? s, RoutedEventArgs e)
    {
        if (s is Button { Tag: EffectRow row })
            Change(() => vm.Edit(ls =>
            ls[vm.Index]!["effects"]!.AsArray().RemoveAt(row.Index)));
    }

}
