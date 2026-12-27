using Oak.Application;
using Xunit;

public class ResolveShortcutsTests
{
    /// <summary>Import only applicable Resolve commands and retain unrelated bindings.</summary>
    [Fact]
    public void ReadsResolveExportWithoutBindingOtherPagesOrClearingUnassignedCommands()
    {
        var updates = ResolveShortcuts.Parse("\uFEFFeditBladeRazor := Ctrl+B\r\r\neditBlade := B\n" +
            "editUndo := Unsupported | Ctrl+Z\neditMulticamSwitchToAngle3 := Alt+Num+3\n" +
            "editMulticamCutToAngle3 := 3\neditBackspace := Backspace\neditDelete := Shift+Backspace | Del\n" +
            "FusionWidget.fuHotkey := Ctrl+B\nfileNewProject := \nmarkOut := Ctrl+Ctrl+O\n" +
            "viewZoomSubZoomOut := -\ncontrolStepForward := Right\n", out int ignored).ToDictionary();
        Assert.Equal(2, ignored);
        Assert.Equal(9, updates.Count);
        Assert.Equal("ctrl-b", updates["split"]);
        Assert.Equal("b", updates["razortool"]);
        Assert.Equal("ctrl-z", updates["undo"]);
        Assert.Equal("alt-numpad3", updates["multicamswitch3nosplit"]);
        Assert.Equal("3", updates["multicamswitch3"]);
        Assert.Equal("backspace", updates["delete"]);
        Assert.Equal("shift-backspace", updates["rippledelete"]);
        Assert.Equal("-", updates["zoomout"]);
        Assert.Equal("right", updates["nextframe"]);
    }
}
