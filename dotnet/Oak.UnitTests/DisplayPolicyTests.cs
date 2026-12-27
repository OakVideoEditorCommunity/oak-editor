using Oak.Application;
using Xunit;

namespace Oak.Application.Tests;

public class DisplayPolicyTests
{
    /// <summary>Identify the active window compositor.</summary>
    [Theory]
    [InlineData(true, false, false, null, null, DisplayHost.Windows)]
    [InlineData(false, true, false, null, null, DisplayHost.MacOS)]
    [InlineData(false, false, false, null, null, DisplayHost.Other)]
    [InlineData(false, false, true, "wayland-0", "x11", DisplayHost.Wayland)]
    [InlineData(false, false, true, null, "Wayland", DisplayHost.Wayland)]
    [InlineData(false, false, true, "", "x11", DisplayHost.X11)]
    public void DetectCompositor(bool windows, bool mac, bool linux, string? display, string? session, DisplayHost expected) =>
        Assert.Equal(expected, DisplayPolicy.Detect(windows, mac, linux, display, session));

    /// <summary>Avoid applying display conversion twice.</summary>
    [Theory]
    [InlineData(DisplayHost.Windows, true, true, false)]
    [InlineData(DisplayHost.Windows, false, true, true)]
    [InlineData(DisplayHost.Windows, false, false, false)]
    [InlineData(DisplayHost.Wayland, false, true, false)]
    [InlineData(DisplayHost.X11, false, true, true)]
    [InlineData(DisplayHost.X11, false, false, false)]
    [InlineData(DisplayHost.MacOS, false, true, false)]
    [InlineData(DisplayHost.Other, false, true, false)]
    public void OnlyMapUnmanagedSurfaces(DisplayHost host, bool acm, bool enabled, bool expected) =>
        Assert.Equal(expected, DisplayPolicy.UseProfile(host, acm, enabled));
}
