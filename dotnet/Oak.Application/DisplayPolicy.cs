namespace Oak.Application;

/// <summary>Only one stage owns the display transform. On macOS Avalonia
/// does not expose an untagged pass-through layer. Leave that to ColorSync.</summary>
public enum DisplayHost { Wayland, X11, Windows, MacOS, Other }

public static class DisplayPolicy
{
    public static bool UseProfile(DisplayHost host, bool acm, bool enabled) =>
        enabled && (host == DisplayHost.X11 || (host == DisplayHost.Windows && !acm));

    public static DisplayHost Host => Detect(OperatingSystem.IsWindows(), OperatingSystem.IsMacOS(),
        OperatingSystem.IsLinux(), Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"),
        Environment.GetEnvironmentVariable("XDG_SESSION_TYPE"));

    public static DisplayHost Detect(bool windows, bool mac, bool linux, string? display, string? session) =>
        windows ? DisplayHost.Windows
        : mac ? DisplayHost.MacOS
        : !linux ? DisplayHost.Other
        : !string.IsNullOrEmpty(display) ||
          string.Equals(session, "wayland", StringComparison.OrdinalIgnoreCase)
            ? DisplayHost.Wayland : DisplayHost.X11;
}
