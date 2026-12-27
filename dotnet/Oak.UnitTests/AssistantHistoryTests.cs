using Oak.Application;
using System.Text.Json;
using Xunit;

public sealed class AssistantHistoryTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "oak-history-tests-" + Guid.NewGuid().ToString("N"));

    /// <summary>Remove the isolated history store.</summary>
    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }

    /// <summary>Create history scoped to the test identity.</summary>
    private AssistantHistory History(string project = "project", string endpoint = "https://example.invalid/v1") =>
        new(root, project, endpoint);

    /// <summary>Construct a conversation entry for persistence.</summary>
    private static AssistantTurn Turn(string prompt = "prompt", string answer = "answer") =>
        new(prompt, answer, ["timeline.split_clip"], 1);

    /// <summary>Restore turns in order and list active threads first.</summary>
    [Fact]
    public void DuplicateImagesUseOneSlotBeforeAndAfterRestart()
    {
        var pending = Turn() with { Pending = "token" };
        var chat = History().Append(null, pending);
        var memory = new Assistant.Continuation();
        foreach (string value in new[] { "AQID", "BAUG", "BAUG" })
            memory.Remember(AssistantGrants.AnyFrame, value, "data:image/png;base64," + value, 2, 4096);
        Assert.All(memory.Snapshot(), entry => Assert.NotNull(entry.Image));
        History().Checkpoint(chat.Id, "token", pending, memory);
        var restored = History().LoadContinuation(chat.Id, new() { FrameLimit = 2 }).Snapshot();
        Assert.Equal(3, restored.Length);
        Assert.All(restored, entry => Assert.NotNull(entry.Image));
    }

    [Fact]
    public void ReopeningRestoresOnlyThisThreadsReceiptsAndPixels()
    {
        const string image = "data:image/png;base64,AQID";
        var pending = Turn() with { Pending = "token" };
        var chat = History().Append(null, pending);
        var other = History().Append(null, pending);
        var memory = new Assistant.Continuation();
        memory.Remember(AssistantGrants.AnyFrame, "preview_frame 42", image, 32, 4096);
        memory.Remember(AssistantGrants.AnyFrame, "preview_frame 43", image, 32, 4096);
        memory.Remember(AssistantGrants.Project, "clip_trim => done", null, 32, 4096);
        History().Checkpoint(chat.Id, "token", pending, memory);
        History().Rename(chat.Id, "Renamed");
        Assert.Single(Directory.GetFiles(root, "*.png", SearchOption.AllDirectories));
        Assert.All(Directory.GetFiles(root, "*.json", SearchOption.AllDirectories),
            file => Assert.DoesNotContain("base64", File.ReadAllText(file)));
        Assert.Empty(History().LoadContinuation(other.Id, new()).Snapshot());
        Assert.Empty(History("another project").List());
        Assert.Empty(History(endpoint: "https://other.invalid").List());
        var reopened = History().LoadContinuation(chat.Id, new());
        var entries = reopened.Snapshot();
        Assert.Equal(image, entries[0].Image);
        Assert.Equal("preview_frame 43", entries[1].Receipt);
        Assert.Equal("clip_trim => done", entries[2].Receipt);
        Assert.Equal(AssistantGrants.Project, entries[2].Grants);
        History().Checkpoint(chat.Id, "token", Turn(), reopened);
        History().Append(chat.Id, Turn("continue"));
        Assert.Equal(image, History().LoadContinuation(chat.Id, new()).Snapshot()[1].Image);
        History().Checkpoint(other.Id, "token", Turn(), memory);
        History().Delete(chat.Id);
        Assert.Single(Directory.GetFiles(root, "*.png", SearchOption.AllDirectories));
        Assert.Equal(image, History().LoadContinuation(other.Id, new()).Snapshot()[0].Image);
        History().Delete(other.Id);
        Assert.Empty(Directory.GetFiles(root, "*.png", SearchOption.AllDirectories));
    }

    [Fact]
    public void CheckpointsPruneExpiredFramesAndCorruptImagesDoNotBreakChat()
    {
        var pending = Turn() with { Pending = "token" };
        var chat = History().Append(null, pending);
        var memory = new Assistant.Continuation();
        memory.Remember(AssistantGrants.AnyFrame, "first", "data:image/png;base64,AQID", 1, 4096);
        History().Checkpoint(chat.Id, "token", pending, memory);
        memory.Remember(AssistantGrants.AnyFrame, "second", "data:image/png;base64,BAUG", 1, 4096);
        History().Checkpoint(chat.Id, "token", pending, memory);
        string path = Assert.Single(Directory.GetFiles(root, "*.png", SearchOption.AllDirectories));
        Assert.Equal(new byte[] { 4, 5, 6 }, File.ReadAllBytes(path));
        File.WriteAllBytes(path, [0, 0, 0]);
        Assert.All(History().LoadContinuation(chat.Id, new()).Snapshot(), entry => Assert.Null(entry.Image));
        File.Delete(path);
        Assert.Equal("second", History().LoadContinuation(chat.Id, new()).Snapshot()[1].Receipt);
        Assert.Equal(chat.Id, Assert.Single(History().List()).Id);
    }

    [Fact]
    public void AppendsTurnsAndListsThreadsNewestFirst()
    {
        var history = History();
        var first = history.Append(null, Turn("first prompt", "first answer"));
        var updated = history.Append(first.Id, Turn("second prompt", "second answer"));
        Thread.Sleep(20);
        var second = history.Append(null, Turn("other prompt", "other answer"));

        var threads = history.List();
        Assert.Equal([second.Id, first.Id], threads.Select(thread => thread.Id).ToArray());
        Assert.Equal(first.Id, updated.Id);
        Assert.Equal("first prompt", updated.Title);
        Assert.Equal(["first prompt", "second prompt"], updated.Turns.Select(turn => turn.Prompt).ToArray());
        Assert.Equal("second answer", threads.Single(thread => thread.Id == first.Id).Turns[^1].Answer);
        Assert.Equal(["timeline.split_clip"], updated.Turns[0].Tools);
        Assert.Equal(1, updated.Turns[0].Grants);
        Assert.True(updated.Updated >= first.Updated);
    }

    /// <summary>Protect manual titles from delayed checkpoints.</summary>
    [Fact]
    public void CheckpointsPreserveCustomTitleAndRejectStaleWriters()
    {
        var store = History();
        var draft = Turn("请帮我做《演唱会》的预告片", "") with { Pending = "a" };
        var thread = store.Append(null, draft);
        Assert.Equal("《演唱会》预告片", thread.Title);
        store.Rename(thread.Id, "开场剪辑");
        var partial = draft with { Answer = "剪辑中", Tools = Enumerable.Repeat("preview_frame", 1200).ToArray() };
        store.Checkpoint(thread.Id, "a", partial);
        var saved = Assert.Single(History().List());
        Assert.Equal("开场剪辑", saved.Title);
        Assert.Equal(1200, saved.Turns.Single().Tools.Length);
        Assert.Throws<ArgumentException>(() => store.Rename(thread.Id, " "));
        store.Checkpoint(thread.Id, "a", partial with { Pending = null, Answer = "完成" });
        Assert.Throws<IOException>(() => store.Checkpoint(thread.Id, "a", partial));
        Assert.Equal("完成", History().List().Single().Turns.Single().Answer);
    }

    /// <summary>Keep service and project identities out of history files.</summary>
    [Fact]
    public void IsolatesProjectsAndEndpointsWithoutPersistingTheirKeys()
    {
        History("private-project", "https://example.invalid/private-endpoint").Append(null, Turn());
        History("other-project", "https://example.invalid/private-endpoint").Append(null, Turn("other project"));
        History("private-project", "https://other.invalid/v1").Append(null, Turn("other endpoint"));

        Assert.Equal("prompt", Assert.Single(History("private-project", "https://example.invalid/private-endpoint").List()).Title);
        Assert.Equal("other project", Assert.Single(History("other-project", "https://example.invalid/private-endpoint").List()).Title);
        Assert.Equal("other endpoint", Assert.Single(History("private-project", "https://other.invalid/v1").List()).Title);
        foreach (string file in Directory.GetFiles(root, "*.json", SearchOption.AllDirectories))
        {
            string json = File.ReadAllText(file);
            Assert.DoesNotContain("private-project", json);
            Assert.DoesNotContain("private-endpoint", json);
        }
    }

    /// <summary>Avoid destroying unreadable conversations.</summary>
    [Fact]
    public void IgnoresCorruptEntriesAndRefusesToOverwriteThem()
    {
        var history = History();
        var thread = history.Append(null, Turn());
        string file = Assert.Single(Directory.GetFiles(root, "*.json", SearchOption.AllDirectories));
        File.WriteAllText(file, "{broken");

        Assert.Empty(history.List());
        Assert.ThrowsAny<JsonException>(() => history.Append(thread.Id, Turn("next")));
    }

    /// <summary>Treat conversation IDs as opaque data during file operations.</summary>
    [Fact]
    public void HashesIdsForLookupAndDeletion()
    {
        var history = History();
        string outside = Path.Combine(root, "outside.txt");
        Directory.CreateDirectory(root);
        File.WriteAllText(outside, "keep");

        Assert.Throws<KeyNotFoundException>(() => history.Append("../outside", Turn()));
        history.Delete("../outside");
        Assert.Equal("keep", File.ReadAllText(outside));

        var thread = history.Append(null, Turn());
        Assert.Equal(thread.Id, Assert.Single(history.List()).Id);
        history.Delete(thread.Id);
        Assert.Empty(history.List());
        Assert.Equal("keep", File.ReadAllText(outside));
    }

    /// <summary>Verify atomic and private history replacement.</summary>
    [Fact]
    public void WritesAtomicallyWithOwnerOnlyPermissions()
    {
        var history = History();
        var thread = history.Append(null, Turn());
        history.Append(thread.Id, Turn("next"));

        string file = Assert.Single(Directory.GetFiles(root, "*.json", SearchOption.AllDirectories));
        Assert.Empty(Directory.GetFiles(root, "*.tmp", SearchOption.AllDirectories));
        Assert.Equal(2, Assert.Single(history.List()).Turns.Length);
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));
            string directory = Assert.Single(Directory.GetDirectories(root));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
                File.GetUnixFileMode(directory));
        }
    }

    /// <summary>Apply the storage budget to encoded text.</summary>
    [Fact]
    public void EnforcesUtf8ByteLimitsAndValidText()
    {
        var history = History();
        string tooLong = new string('a', 1024 * 1024) + "é";
        Assert.Throws<ArgumentException>(() => history.Append(null, Turn(tooLong)));
        Assert.Throws<ArgumentException>(() => history.Append(null, Turn("\ud800")));
        Assert.Empty(history.List());
    }

    [Fact]
    public void MatchesResolvedEndpointKeyLimit()
    {
        const string prefix = "https://example.invalid/";
        const string suffix = "/chat/completions";
        string atLimit = Assistant.ResolveEndpoint(prefix + new string('a', AssistantHistory.MaxKeyBytes - prefix.Length - suffix.Length)).AbsoluteUri;
        Assert.Equal(AssistantHistory.MaxKeyBytes, System.Text.Encoding.UTF8.GetByteCount(atLimit));

        var store = History("project", atLimit);
        var saved = store.Append(null, Turn("hello", "world"));
        Assert.Equal(saved.Id, Assert.Single(store.List()).Id);

        Assert.Throws<ArgumentException>(() => History("project", new string('a', AssistantHistory.MaxKeyBytes + 1)));
        Assert.Throws<ArgumentException>(() => History(new string('p', AssistantHistory.MaxKeyBytes + 1), atLimit));
    }
}
