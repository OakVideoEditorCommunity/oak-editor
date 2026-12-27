using System.Security.Cryptography;

namespace Oak.Application;

/// <summary>Committed sizes and checksums for the multilingual whisper.cpp weights.</summary>
public sealed record SpeechDownload(string FileName, long Bytes, string Sha256)
{
    public static SpeechDownload Base { get; } = new("ggml-base.bin", 147951465,
        "60ED5BC3DD14EEA856493D334349B405782DDCAF0028D4B5DF4088345FBA2EFE");
    public static SpeechDownload Turbo { get; } = new("ggml-large-v3-turbo-q5_0.bin", 574041195,
        "394221709CD5AD1F40C46E6031CA61BCE88931E6E088C188294C6D5A55FFA7E2");
    public string Url => $"https://huggingface.co/ggerganov/whisper.cpp/resolve/main/{FileName}";
    /// <summary>Keep downloaded models in application data outside project folders.</summary>
    public string Destination(OakPaths paths) => Path.Combine(paths.Data, "models", FileName);

    /// <summary>Stream model data into staging storage before publication.</summary>
    internal async Task StoreAsync(Stream source, string destination, IProgress<double> progress, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        string temp = destination + "." + Guid.NewGuid().ToString("N");
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
            {
                byte[] buf = new byte[65536];
                long reported = 0;
                int n;
                while ((n = await source.ReadAsync(buf, cancel).ConfigureAwait(false)) != 0)
                {
                    if (output.Position + n > Bytes) throw new InvalidDataException("Unexpected model size");
                    hash.AppendData(buf, 0, n);
                    await output.WriteAsync(buf.AsMemory(0, n), cancel).ConfigureAwait(false);
                    // Slow links can return thousands of tiny chunks. Avoid queuing UI work per read.
                    if (output.Position - reported >= 262144 && output.Position < Bytes)
                    {
                        reported = output.Position;
                        progress.Report((double)reported / Bytes);
                    }
                }
                if (output.Position != Bytes || !Convert.ToHexString(hash.GetHashAndReset()).Equals(Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Whisper model checksum mismatch");
            }
            cancel.ThrowIfCancellationRequested();
            File.Move(temp, destination, true);
            progress.Report(1);
        }
        finally { File.Delete(temp); }
    }
}
