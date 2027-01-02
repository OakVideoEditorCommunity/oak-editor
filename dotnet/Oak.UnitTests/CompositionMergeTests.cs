using Oak.Application;
using System.Text.Json.Nodes;
using Xunit;

public sealed class CompositionMergeTests
{
    static JsonObject Snapshot() => JsonNode.Parse("""
        {"Scenes":[{"Id":"a","Name":"One"},{"Id":"b","Name":"Two"}],
         "SceneFolders":{"a":3},"Media":{"footage":"oak:1"}}
        """)!.AsObject();

    [Fact]
    public void IndependentScenesAndRelinkSurvive()
    {
        var local=Snapshot();
        var remote=Snapshot();
        local["Scenes"]![0]!["Name"]="Local";
        remote["Scenes"]![1]!["Name"]="Remote";
        remote["Media"]!["footage"]="oak:2";
        var result=ProjectDocument.MergeCompositions(Snapshot(),local,remote,out var copies);
        Assert.Empty(copies);
        Assert.Equal("Local",result["Scenes"]![0]!["Name"]!.ToString());
        Assert.Equal("Remote",result["Scenes"]![1]!["Name"]!.ToString());
        Assert.Equal("oak:2",result["Media"]!["footage"]!.ToString());
    }

    [Fact]
    public void SameSceneConflictPreservesPublishedIdentity()
    {
        var local=Snapshot();
        var remote=Snapshot();
        local["Scenes"]![0]!["Name"]="Local";
        remote["Scenes"]![0]!["Name"]="Remote";
        var result=ProjectDocument.MergeCompositions(Snapshot(),local,remote,out var copies);
        Assert.Equal("Remote",result["Scenes"]![0]!["Name"]!.ToString());
        Assert.Equal("a",result["Scenes"]![0]!["Id"]!.ToString());
        Assert.Equal(copies["a"],result["Scenes"]![2]!["Id"]!.ToString());
        Assert.Equal(3,result["SceneFolders"]![copies["a"]]!.GetValue<int>());
    }

    [Fact]
    public void ConcurrentRelinkCannotSilentlyReplaceMedia()
    {
        var local=Snapshot();
        var remote=Snapshot();
        local["Media"]!["footage"]="oak:3";
        remote["Media"]!["footage"]="oak:2";
        Assert.Throws<InvalidOperationException>(()=>ProjectDocument.MergeCompositions(Snapshot(),local,remote,out _));
    }
}
