using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Oak.Application;

public sealed partial class AutonomousTools
{
    private void RegisterBin()
    {
        Register("bin_list", "List project folders, sequences and media with IDs and parent IDs. Root items have null parent. Pass next_offset as offset.",
            """{"type":"object","properties":{"offset":{"type":"integer","minimum":0,"maximum":2147483647}},"additionalProperties":false}""", false, args =>
        {
            var entries = document.BinEntries;
            var names = document.Sources.ToDictionary(f => f.Id, f => Path.GetFileName(f.Path));
            var sequences = document.Sequences.ToDictionary(s => s.Id, s => s.Name);
            var items = new JsonArray();
            int offset = args["offset"] is { } start ? (int)Number(start) : 0;
            foreach (var entry in entries.Skip(offset).Take(100))
                items.Add((JsonNode)new JsonObject {
                    ["id"] = entry.Id.ToString(CultureInfo.InvariantCulture),
                    ["parent"] = entry.Parent?.ToString(CultureInfo.InvariantCulture),
                    ["kind"] = entry.Folder != null ? "folder" : sequences.ContainsKey(entry.Id) ? "sequence" : "media",
                    ["name"] = entry.Folder ?? sequences.GetValueOrDefault(entry.Id) ?? names.GetValueOrDefault(entry.Id)
                });
            return new() { ["items"] = items, ["next_offset"] = offset + items.Count < entries.Count ? offset + items.Count : null };
        });

        ulong? Destination(JsonObject args)
        {
            if (!args.ContainsKey("folder")) return null;
            var id = Id(args, "folder");
            if (!document.BinEntries.Any(b => b.Id == id && b.Folder != null)) throw new JsonException("Unknown destination folder");
            return id;
        }

        Register("bin_create_folder", "Create a project folder under folder ID (omit for root). Returns its ID.",
            """{"type":"object","properties":{"name":{"type":"string","minLength":1,"maxLength":256},"folder":{"type":"string"}},"required":["name"],"additionalProperties":false}""", true, args =>
        {
            var before = document.BinEntries.Select(b => b.Id).ToHashSet();
            document.NewFolder(args["name"]!.GetValue<string>().Trim(), Destination(args));
            return new() { ["id"] = document.BinEntries.Single(b => !before.Contains(b.Id)).Id.ToString(CultureInfo.InvariantCulture) };
        });

        const string transfer = """{"type":"object","properties":{"ids":{"type":"array","items":{"type":"string"},"minItems":1,"maxItems":64},"folder":{"type":"string"}},"required":["ids"],"additionalProperties":false}""";
        const string removal = """{"type":"object","properties":{"ids":{"type":"array","items":{"type":"string"},"minItems":1,"maxItems":64}},"required":["ids"],"additionalProperties":false}""";
        static ulong[] Roots(JsonObject args) => args["ids"]!.AsArray()
            .Select(n => ulong.Parse(n!.GetValue<string>(), NumberStyles.None, CultureInfo.InvariantCulture)).Distinct().ToArray();

        Register("bin_copy", "Copy media and folders recursively to folder ID (omit for root). Creates independent media IDs without copying files. Returns new IDs.",
            transfer, true, args =>
        {
            var before = document.BinEntries.Select(b => b.Id).ToHashSet();
            document.PasteBin(document.CopyBin(Roots(args)), Destination(args));
            return new() { ["ids"] = ClipIds(document.BinEntries.Select(b => b.Id).Where(id => !before.Contains(id))) };
        });
        Register("bin_move", "Move project items into folder ID (omit for root). IDs and timeline references stay intact.",
            transfer, true, args =>
        {
            var destination = Destination(args);
            var roots = Roots(args).ToHashSet();
            var items = document.BinEntries;
            var included = new HashSet<ulong>();
            var moving = new List<ulong>();
            foreach (var entry in items)
            {
                if (entry.Parent is ulong parent && included.Contains(parent)) included.Add(entry.Id);
                else if (roots.Contains(entry.Id))
                {
                    included.Add(entry.Id);
                    if (entry.Parent != destination) moving.Add(entry.Id);
                }
            }
            if (!roots.IsSubsetOf(included) || destination is ulong id && included.Contains(id))
                throw new JsonException("Unknown item or folder cycle");
            if (moving.Count > 0) document.EditBin(moving.ToArray(), destination);
            return new() { ["ok"] = true };
        });

        JsonObject Remove(JsonObject args, bool applyRemoval)
        {
            var ids = Roots(args);
            var plan = document.BinRemoval(ids);
            bool active = plan.Includes(sequence.Id);
            if (applyRemoval)
            {
                if (active || plan.Locked) throw new JsonException("Selection includes the active sequence or a locked clip");
                document.RemoveFromBin(ids, plan);
            }
            return new() { ["removed"] = applyRemoval, ["items"] = plan.ItemNames.Length, ["clips"] = plan.ClipCount,
                ["affected_sequences"] = plan.SequenceNames.Length, ["locked"] = plan.Locked, ["includes_active_sequence"] = active };
        }
        Register("bin_remove_preview", "Count selected items, descendants and affected timeline clips before removal. No changes.",
            removal, false, args => Remove(args, false));
        Register("bin_remove", "Remove project items recursively and all timeline clips using those IDs across sequences. Use bin_remove_preview first. Never deletes disk files or other imports of the same path.",
            removal, true, args => Remove(args, true));
    }
}
