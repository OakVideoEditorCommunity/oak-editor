using Avalonia;
using Oak.Application;
using Quercus;
using System.Runtime.InteropServices;

namespace OakEffects;

public sealed partial class EffectsView
{
    DisplayProfile? profile;
    bool unavailable;
#if OAK_WAYLAND
    WaylandPreview? surface, beforeSurface;
#endif
    bool UsePlane => (!WindowBackend.SdrOnly) && !unavailable && !vm.Empty && !Paths.IsVisible && OutputChoice.SelectedIndex != 2;
    static bool CanProfile => DisplayPolicy.UseProfile(DisplayPolicy.Host, DisplayProfile.WindowsAcm, true);
    void SetupDisplay()
    {
        OutputChoice.IsEnabled = (!WindowBackend.SdrOnly);
        OutputChoice.SelectedIndex = (!WindowBackend.SdrOnly) ? 0 : 2;
        OutputChoice.SelectionChanged += (_, _) => { unavailable = false; RefreshDisplay(); };
        LoadIcc.IsEnabled = CanProfile;
        Loaded += (_, _) =>
        {
            LoadIcc.IsEnabled = CanProfile;
            if (!CanProfile && profile != null)
                SetProfile(null);
        };
        SystemColor.Click += (_, _) => SetProfile(null);
        LoadIcc.Click += async (_, _) =>
        {
            try
            {
                if (await Pick(L.T("Load display ICC…"), "*.icc", "*.icm", "*.ICC", "*.ICM") is { } path)
                    SetProfile(path);
            }
            catch (Exception error) { vm.Status = error.Message; }
        };
        ProfileName.Text = L.T("System / pass-through");
#if OAK_WAYLAND
        if (!(!WindowBackend.SdrOnly))
            return;
        surface = new(mode => Signal.Text = mode == 10 ? "HDR10 · PQ" : "SDR · Auto");
        surface.Plane.Failed += error =>
        {
            if (closed || unavailable)
                return;
            unavailable = true;
            vm.Status = error.Message;
            RefreshDisplay();
        };
        beforeSurface = new(_=>{});
        beforeSurface.Plane.Failed += error => { unavailable=true; vm.Status=error.Message; RefreshDisplay(); };
        BeforeHost.Children.Add(beforeSurface.Plane);
        BeforeHost.SizeChanged+=(_,_)=>beforeSurface.Fit(BeforeHost.Bounds.Size);
        SurfaceHost.Children.Add(surface.Plane);
        SurfaceHost.SizeChanged += (_, _) => surface.Fit(SurfaceHost.Bounds.Size);
        Paths.PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty) RefreshDisplay(); };
#endif
    }

    void RefreshDisplay()
    {
        if (!UsePlane)
            HidePlane();
        Signal.Text = "";
        Request();
    }

    void HidePlane()
    {
#if OAK_WAYLAND
        surface?.Hide();
        beforeSurface?.Hide();
#endif
        Viewer.IsVisible = true;
    }

    void SetProfile(string? path)
    {
        var next = path != null && CanProfile ? DisplayProfile.Open(path) : null;
        profile?.Dispose();
        profile = next;
        ProfileName.Text = profile == null ? L.T("System / pass-through") : Path.GetFileName(path);
        RefreshDisplay();
    }

    byte[] ApplyProfile(byte[] rgba)
    {
        if (profile == null || !CanProfile)
            return rgba;
        byte[] copy = (byte[])rgba.Clone();
        static void Swap(byte[] data)
        {
            for (int i = 0; i < data.Length; i += 4)
                (data[i], data[i + 2]) = (data[i + 2], data[i]);
        }
        Swap(copy);
        profile.Apply(MemoryMarshal.Cast<byte, int>(copy.AsSpan()));
        Swap(copy);
        return copy;
    }

}
