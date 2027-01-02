using Oak.Application;
using System.Text.Json.Nodes;
using Xunit;

public class CompositionReferenceTests
{
    static JsonObject Link(string id) => new()
    {
        ["root"]=new JsonObject { ["layers"]=new JsonArray(new JsonObject {
            ["comp_ref"]=id, ["source"]=new JsonObject { ["comp"]=new JsonObject() }
        }) }
    };

    [Fact]
    public void RefreshesAllAncestorsWithoutMutatingPriorSnapshots()
    {
        var docs = new Dictionary<string,JsonObject> {
            ["parent"]=Link("child"),["child"]=Link("leaf"),["second"]=Link("leaf"),
            ["leaf"]=JsonNode.Parse("""{"root":{"layers":[],"size":[3,4]}}""")!.AsObject()
        };
        var first = CompositionReferences.Resolve(docs);
        var again = CompositionReferences.Resolve(first);
        Assert.Same(first["parent"],again["parent"]);
        first["leaf"] = JsonNode.Parse("""{"root":{"layers":[],"size":[8,9]}}""")!.AsObject();
        var updated = CompositionReferences.Resolve(first);
        static JsonNode Child(JsonNode root) => root["layers"]![0]!["source"]!["comp"]!;
        Assert.Equal("3",Child(Child(first["parent"]["root"]!))["size"]![0]!.ToString());
        Assert.Equal("8",Child(Child(updated["parent"]["root"]!))["size"]![0]!.ToString());
        Assert.Equal("8",Child(updated["second"]["root"]!)["size"]![0]!.ToString());
    }

    [Fact]
    public void RejectsMissingOrRecursiveResources()
    {
        Assert.Throws<InvalidDataException>(()=>CompositionReferences.Resolve(new() { ["a"]=Link("b") }));
        Assert.Throws<InvalidDataException>(()=>CompositionReferences.Resolve(new() { ["a"]=Link("b"), ["b"]=Link("a") }));
    }

    [Fact]
    public void ChildEditAndParentRenameDoNotConflict()
    {
        var prior = JsonNode.Parse("""
            {"Scenes":[{"Id":"parent","Name":"A"},{"Id":"child","Name":"B","Document":{"root":{"layers":[],"duration":[1,1]}}}],"Media":{}}
            """)!;
        prior["Scenes"]![0]!["Document"]=Link("child");
        var remote = prior.DeepClone().AsObject();
        remote["Scenes"]![0]!["Name"]="Renamed";
        var local = prior.DeepClone().AsObject();
        local["Scenes"]![1]!["Document"]!["root"]!["duration"]![0]=4;
        local["Scenes"]![0]!["Document"]!["root"]!["layers"]![0]!["source"]!["comp"]=local["Scenes"]![1]!["Document"]!["root"]!.DeepClone();
        var merged = ProjectDocument.MergeCompositions(prior.AsObject(),local,remote,out var copies);
        Assert.Empty(copies);
        var parent=merged["Scenes"]![0]!;
        Assert.Equal("Renamed",parent["Name"]!.ToString());
        Assert.Equal("4",parent["Document"]!["root"]!["layers"]![0]!["source"]!["comp"]!["duration"]![0]!.ToString());
    }
}
