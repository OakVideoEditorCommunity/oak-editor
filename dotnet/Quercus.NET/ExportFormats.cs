namespace Quercus;

public enum AudioEncoding { MP3 = 11, AAC = 12, PCM = 13, Opus = 14, Vorbis = 15, FLAC = 16 }

public sealed record ExportFormat(string Container, string Extension, int FormatId,
    (ExportPreset Preset, string Video, int Codec)[] VideoOptions, AudioEncoding[] AudioOptions)
{
    public bool AudioOnly => VideoOptions[0].Video.Length == 0;
    public static readonly ExportFormat[] All =
    [
        new("MP4",".mp4",2,[(ExportPreset.H264,"H.264",1),(ExportPreset.Hevc,"HEVC",3)],
            [AudioEncoding.AAC,AudioEncoding.MP3]),
        new("QuickTime (MOV)",".mov",4,[(ExportPreset.ProRes,"ProRes 422",6),(ExportPreset.H264Mov,"H.264",1),
            (ExportPreset.HevcMov,"HEVC",3),(ExportPreset.CineForm,"CineForm",7)],[AudioEncoding.PCM,AudioEncoding.AAC]),
        new("WAV",".wav",7,[(ExportPreset.Wave,"",1)],[AudioEncoding.PCM]),
        new("Matroska (MKV)",".mkv",1,[(ExportPreset.H264Mkv,"H.264",1),(ExportPreset.HevcMkv,"HEVC",3),
            (ExportPreset.Vp9Mkv,"VP9",9)],[AudioEncoding.AAC,AudioEncoding.Opus,AudioEncoding.FLAC,
            AudioEncoding.PCM,AudioEncoding.MP3,AudioEncoding.Vorbis]),
        new("WebM",".webm",12,[(ExportPreset.Vp9WebM,"VP9",9)],[AudioEncoding.Opus,AudioEncoding.Vorbis]),
        new("FLAC",".flac",10,[(ExportPreset.Flac,"",1)],[AudioEncoding.FLAC]),
        new("M4A",".m4a",14,[(ExportPreset.M4a,"",1)],[AudioEncoding.AAC]),
        new("MP3",".mp3",9,[(ExportPreset.Mp3,"",1)],[AudioEncoding.MP3]),
        new("Ogg",".ogg",11,[(ExportPreset.Ogg,"",1)],[AudioEncoding.Opus,AudioEncoding.Vorbis])
    ];
    public static ExportFormat For(ExportPreset preset) =>
        Array.Find(All,f => f.VideoOptions.Any(v => v.Preset == preset)) ?? throw new ArgumentOutOfRangeException(nameof(preset));
    public string VideoName(ExportPreset preset) => VideoOptions.Single(v => v.Preset == preset).Video;
    public static bool Quality(ExportPreset preset) => For(preset).VideoName(preset) is "H.264" or "HEVC";
    public static bool Lossy(AudioEncoding codec) => codec is not (AudioEncoding.PCM or AudioEncoding.FLAC);
}
