using Oak.Application;
using Xunit;

public class PreferenceBatchTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RollbackRestoresExistingAndRemovesNew(bool failDuringRename)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var original = Path.Combine(root.FullName,"a");
            File.WriteAllText(original,"original");
            if (failDuringRename) Directory.CreateDirectory(Path.Combine(root.FullName,"z"));
            Assert.ThrowsAny<IOException>(() => PreferenceBatch.Publish(root.FullName, stage =>
            {
                foreach (var file in new[]{"a","b","z"}) File.WriteAllText(Path.Combine(stage,file),"next");
            }, () => throw new IOException("activation failed")));
            Assert.Equal("original",File.ReadAllText(original));
            Assert.False(File.Exists(Path.Combine(root.FullName,"b")));
            Assert.Single(root.GetFiles());
        }
        finally { root.Delete(true); }
    }
}
