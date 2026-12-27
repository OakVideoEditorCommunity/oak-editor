using Oak.Application;
using Xunit;

public sealed class ShortcutFileTests
{
    /// <summary>Distinguish unbinding from restoring defaults across repeated overrides.</summary>
    [Fact]
    public void LastOverrideWinsAndAnEmptyBindingDiffersFromReset()
    {
        Assert.Equal("v", ShortcutFile.Parse("action\tv\naction\tbad", (_, key) => key != "bad")["action"]);
        var file = ShortcutFile.Parse("xx\n\tbad\n \tctrl-z\nsplit\tsecondary-b\r\nsplit\t alt-k \r\nzoom\t\nextra\tfoo\tbar\n");
        Assert.Equal("alt-k", file["split"]);
        Assert.Equal("", file["zoom"]);
        Assert.Null(file["extra"]);
        Assert.Equal(2, file.Entries.Count());
        file.Set("zoom", null);
        Assert.Null(file["zoom"]);
        Assert.Equal("split\talt-k", file.ToString());
        Assert.Throws<ArgumentException>(() => file.Set("bad\tid", "v"));
        Assert.Throws<ArgumentException>(() => file.Set("id", "v\n"));
        Assert.Throws<ArgumentException>(() => file.Set(" ", null));
    }

    /// <summary>Round-trip unfamiliar actions and protect existing exports.</summary>
    [Fact]
    public void SavePreservesUnknownActionsAndRefusesClobberOnExport()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.FullName, "新", "shortcuts");
            var file = ShortcutFile.Parse("future\tf16\nsplit\t");
            file.Save(path, false);
            file.Set("split", "ctrl-k");
            Assert.Throws<IOException>(() => file.Save(path, false));
            Assert.Equal("", ShortcutFile.Read(path)["split"]);
            file.Save(path, true);
            Assert.Equal(file.ToString(), ShortcutFile.Read(path).ToString());
            new ShortcutFile().Save(path, true, export: true);
            var defaults = ShortcutFile.Read(path);
            Assert.True(defaults.HasHeader);
            Assert.Empty(defaults.Entries);
            Assert.False(ShortcutFile.Parse("editUndo := Ctrl+Z").HasHeader);
            File.WriteAllBytes(path, new byte[1048577]);
            Assert.Throws<InvalidDataException>(() => ShortcutFile.Read(path));
        }
        finally { dir.Delete(true); }
    }
}
