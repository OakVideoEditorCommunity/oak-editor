using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Input;
using System.Text.Json.Nodes;
namespace OakEffects;

public sealed partial class EffectsView
{
    async void ProjectAction(object? s, RoutedEventArgs e)
    {
        vm.Playing = false;
        try
        {
            var command = (s as Control)?.Tag?.ToString() ?? "Settings";
            switch (command)
            {
                case "Import":
                    if (await Pick("Import compositions", "*.oakfx", "*.aep", "*.json") is { } path)
                    {
                        var bytes = await File.ReadAllBytesAsync(path);
                        if (path.EndsWith(".oakfx", StringComparison.OrdinalIgnoreCase))
                            vm.ImportScenes(Editor.ReadProject(bytes));
                        else if (path.EndsWith(".aep", StringComparison.OrdinalIgnoreCase))
                            ImportAepProject(path,bytes);
                        else
                        {
                            using var source = new Editor();
                            source.Open(bytes, Path.GetFileNameWithoutExtension(path), false);
                            vm.ImportScenes(Editor.ReadProject(System.Text.Encoding.UTF8.GetBytes(source.SerializeProject())));
                        }
                    }
                    return;
                case "Remove":
                    if (host.UsesScene(vm.SceneKey))
                        throw new InvalidOperationException(L.T("Remove linked timeline clips before deleting this composition"));
                    host.DeleteCompositions([vm.SceneKey]);
                    Synchronize();
                    HostChanged();
                    return;
                case "Save as":
                    await SaveProject(true);
                    return;
                case "Portable":
                    await SaveFile("oakfx", null, true);
                    return;
                case "JSON":
                    await SaveFile("json", null);
                    return;
                case "Nest":
                    vm.Nest(NestChoice.SelectedIndex);
                    return;
            }
            await new ProjectDialog(vm, command).ShowDialog(Owner);
        }
        catch (Exception ex) { vm.Status = ex.Message; }
    }
    async void Save(object? sender, RoutedEventArgs e) => await SaveProject(false);
    Task SaveProject(bool choose)
    {
        HostSave(choose);
        return Task.CompletedTask;
    }
    bool saving;
    async Task SaveFile(string ext, string? destination, bool portable = false)
    {
        if (saving)
            return;
        saving = true;
        try
        {
            var path = destination ?? await Destination(ext);
            if (path == null)
                return;
            if (!path.EndsWith("." + ext, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Wrong extension");
            var json = ext == "oakfx" ? vm.SerializeProject() : vm.Json;
            var version = vm.Version;
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await File.WriteAllTextAsync(temp, json);
                File.Move(temp, path, true);
            }
            finally { File.Delete(temp); }
            if (!portable && vm.Version == version && ext == "oakfx")
                vm.SavedProject(path);
            vm.Status = L.Format("Saved {0}", path);
        }
        finally { saving = false; }
    }
    void LayerAction(object? s, RoutedEventArgs e) => Change(() =>
    {
        var command = (s as Control)?.Tag?.ToString();
        switch (command)
        {
            case "camera":
            case "light":
                JsonArray Center(double v) => new(LayerFactory.Fields(("time",new[] {0,1}),("value",v)));
                var settings = command == "camera" ? LayerFactory.Fields(("focal",1200),("depth",0)) :
                    LayerFactory.Fields(("light",80),("depth",-800));
                var controller = LayerFactory.Fields(("type_id","org.olivevideoeditor.Olive."+command),("params",settings));
                vm.Add(LayerFactory.Fields(("id",vm.NextId),("name",L.T(command=="camera" ? "Camera" : "Point light")),
                    ("source","null"),("effects",new JsonArray(controller)),("curves",LayerFactory.Fields(
                        ("x",Center(vm.Width/2d)),("y",Center(vm.Height/2d))))));
                return;
            case "Up":
                vm.MoveLayer(1);
                return;
            case "Down":
                vm.MoveLayer(-1);
                return;
            case "Duplicate":
                vm.Duplicate();
                return;
        }
        object source = command switch
        {
            "solid" => LayerFactory.Fields(("solid", LayerFactory.Fields(("size", new[] { vm.Width, vm.Height }), ("rgba", new[] { 48, 43, 82, 255 })))),
            "ellipse" => LayerFactory.Fields(("ellipse", LayerFactory.Fields(("size", new[] { Math.Max(1, vm.Width / 3), Math.Max(1, vm.Height / 3) }), ("rgba", new[] { 250, 180, 110, 255 })))),
            "adjustment" => "adjustment",
            _ => "null"
        };
        vm.Add(LayerFactory.Object(LayerFactory.Fields(("id", vm.NextId), ("name", command), ("source", source))));
    });
}
