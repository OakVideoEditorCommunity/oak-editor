using Oak.Application;
using Xunit;

public class RecoveryTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory();
    /// <summary>Remove temporary recovery data.</summary>
    public void Dispose() => root.Delete(true);

    /// <summary>Limit discovery to well-formed recovery filenames.</summary>
    [Fact]
    public void FindRejectsUnrelatedAndMalformedNames()
    {
        string id = Guid.NewGuid().ToString("N");
        foreach (var filename in new[] { "other.ove", "oak-recovery-x.ove", $"oak-recovery-{id}.ove" })
            File.WriteAllText(Path.Combine(root.FullName, filename), "");
        Assert.Equal(Guid.Parse(id), Assert.Single(RecoveryJournal.Find(root.FullName)));
        Assert.Empty(RecoveryJournal.Find(Path.Combine(root.FullName, "absent")));
        Assert.Empty(RecoveryJournal.Find(Path.Combine(root.FullName, "absent", "child")));
        Assert.Throws<IOException>(() => RecoveryJournal.Find(Path.Combine(root.FullName, "other.ove")).ToList());
    }

    /// <summary>Keep missing libraries absent when opening recovery fails.</summary>
    [Fact]
    public async Task MissingOrCancelledLibraryNeverCreatesSource()
    {
        var path = Path.Combine(root.FullName, "absent.db");
        await Assert.ThrowsAsync<FileNotFoundException>(() => LibrarySnapshot.CreateAsync(path));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => LibrarySnapshot.CreateAsync(path, new(true)));
        Assert.False(File.Exists(path));
    }
}
