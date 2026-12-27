using System.Security.Cryptography;
using Oak.Application;
using Xunit;

public sealed class SpeechSetupTests : IDisposable
{
    private static readonly byte[] Payload = [0x4f, 0x61, 0x6b];
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory();

    private OakPaths Paths => new(root.FullName, Path.Combine(root.FullName, "config"),
        Path.Combine(root.FullName, "data"), Path.Combine(root.FullName, "state"),
        Path.Combine(root.FullName, "cache"), Path.Combine(root.FullName, "preview"));

    /// <summary>Remove the isolated model directory.</summary>
    public void Dispose() => root.Delete(true);

    /// <summary>Compute a fixture digest for download verification.</summary>
    private static string Sha(byte[] data) =>
        Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    /// <summary>Simulate model transfer.</summary>
    private static SpeechDownload Download(string? sha = null) =>
        new("tiny.bin", Payload.Length, sha ?? Sha(Payload));

    /// <summary>Resolve the model storage directory.</summary>
    private string ModelDirectory() => Directory.CreateDirectory(Path.Combine(root.FullName, "models")).FullName;

    /// <summary>Check the bundled model description and destination.</summary>
    [Fact]
    public void BaseMetadataUsesWhisperBaseModelAndDataLocation()
    {
        var model = SpeechDownload.Base;
        Assert.Equal("ggml-base.bin", model.FileName);
        Assert.Equal(147951465, model.Bytes);
        Assert.Equal(64, model.Sha256.Length);
        Assert.Equal(32, Convert.FromHexString(model.Sha256).Length);
        Assert.Equal("https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-base.bin", model.Url);
        Assert.Equal(Path.Combine(Paths.Data, "models", "ggml-base.bin"), model.Destination(Paths));
    }

    /// <summary>Publish verified bytes and report transfer progress.</summary>
    [Fact]
    public async Task StoreWritesVerifiedBytesAndReportsProgress()
    {
        string destination = Path.Combine(ModelDirectory(), "tiny.bin");
        using var source = new MemoryStream(Payload);
        var progress = new ProgressSink();
        await Download().StoreAsync(source, destination, progress, default);

        Assert.Equal(Payload, File.ReadAllBytes(destination));
        Assert.Equal(1d, progress.Values[^1]);
        Assert.Equal([destination], Directory.GetFiles(Path.GetDirectoryName(destination)!));
    }

    /// <summary>Protect existing models against invalid downloads.</summary>
    [Theory]
    [InlineData("short")]
    [InlineData("long")]
    [InlineData("hash")]
    public async Task StoreRejectsInvalidDownloadAndPreservesDestination(string kind)
    {
        string destination = Path.Combine(ModelDirectory(), "tiny.bin");
        File.WriteAllBytes(destination, [9, 9, 9]);
        byte[] bytes = kind == "short" ? Payload[..2] :
            kind == "long" ? Payload.Append((byte)0).ToArray() : Payload;
        string sha = kind == "hash" ? Sha([0]) : Sha(Payload);
        using var source = new MemoryStream(bytes);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            Download(sha).StoreAsync(source, destination, new ProgressSink(), default));

        Assert.Equal([9, 9, 9], File.ReadAllBytes(destination));
        Assert.Equal([destination], Directory.GetFiles(Path.GetDirectoryName(destination)!));
    }

    /// <summary>Clean partial files and retain the original on cancellation.</summary>
    [Fact]
    public async Task StoreCancellationPreservesDestinationAndCleansTempFiles()
    {
        string destination = Path.Combine(ModelDirectory(), "tiny.bin");
        File.WriteAllBytes(destination, [9, 9, 9]);
        using var cancel = new CancellationTokenSource();
        using var source = new CancelingStream(cancel);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Download().StoreAsync(source, destination, new ProgressSink(), cancel.Token));

        Assert.Equal([9, 9, 9], File.ReadAllBytes(destination));
        Assert.Equal([destination], Directory.GetFiles(Path.GetDirectoryName(destination)!));
    }

    private sealed class ProgressSink : IProgress<double>
    {
        public List<double> Values { get; } = [];
        /// <summary>Capture transfer progress for assertions.</summary>
        public void Report(double value) => Values.Add(value);
    }

    private sealed class CancelingStream(CancellationTokenSource cancel) : MemoryStream(Payload)
    {
        /// <summary>Cancel when the downloader starts reading into a span.</summary>
        public override int Read(Span<byte> buffer) { cancel.Cancel(); return base.Read(buffer); }
        /// <summary>Cancel at the synchronous array read boundary.</summary>
        public override int Read(byte[] buffer, int offset, int count)
        { cancel.Cancel(); return base.Read(buffer, offset, count); }
        /// <summary>Cancel during a memory-based asynchronous read.</summary>
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        { cancel.Cancel(); return base.ReadAsync(buffer, token); }
        /// <summary>Cancel during an array-based asynchronous read.</summary>
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token)
        { cancel.Cancel(); return base.ReadAsync(buffer, offset, count, token); }
    }
}
