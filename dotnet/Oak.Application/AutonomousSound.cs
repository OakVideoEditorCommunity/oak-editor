using System.Globalization;
using System.Text.Json.Nodes;
using Quercus;

namespace Oak.Application;

public sealed partial class AutonomousTools
{
    // Caption IDs are UUIDs, not graph node IDs. Publish the full 128 bits as
    // opaque decimal strings so reordering or deleting cues never retargets edits.
    /// <summary>Represent a caption GUID as a decimal 128-bit value for the tool protocol.</summary>
    private static string SoundId(Guid id) =>
        UInt128.Parse(id.ToString("N"), NumberStyles.HexNumber, CultureInfo.InvariantCulture)
            .ToString(CultureInfo.InvariantCulture);

    /// <summary>Register sound inspection and editing operations.</summary>
    private void RegisterSound()
    {
        Register("captions_list", "Read caption track IDs and cues on the active sequence. Times in seconds. Pass track to filter and offset for the next page (50 cues per track).",
            """{"type":"object","properties":{"track":{"type":"string"},"offset":{"type":"integer","minimum":0,"maximum":2147483647}},"additionalProperties":false}""", false, a =>
        {
            var tracks = new JsonArray();
            int offset = a["offset"] is { } n ? (int)Number(n) : 0;
            double seconds = (double)sequence.FrameRate.Denominator / sequence.FrameRate.Numerator;
            foreach (var t in document.ReadCaptions(sequence.Id).Tracks)
            {
                if (a["track"] is { } filter && filter.GetValue<string>() != SoundId(t.Id)) continue;
                var cues = new JsonArray();
                foreach (var c in t.Cues.Skip(offset).Take(50))
                    cues.Add((JsonNode)new JsonObject
                    {
                        ["id"] = SoundId(c.Id), ["start"] = c.Start * seconds,
                        ["end"] = c.End * seconds, ["text"] = c.Text
                    });
                tracks.Add((JsonNode)new JsonObject
                {
                    ["id"] = SoundId(t.Id), ["name"] = t.Name, ["language"] = t.Language,
                    ["visible"] = t.Visible, ["locked"] = t.Locked, ["count"] = t.Cues.Count, ["cues"] = cues
                });
            }
            return new JsonObject { ["tracks"] = tracks };
        });
        Register("caption_track_add", "Add a caption track. Optional language tag, e.g. zh-CN.",
            """{"type":"object","properties":{"name":{"type":"string","minLength":1,"maxLength":128},"language":{"type":"string","maxLength":35}},"required":["name"],"additionalProperties":false}""", true, a =>
        {
            var before = document.ReadCaptions(sequence.Id);
            var after = before.AddTrack(a["name"]!.GetValue<string>(), a["language"]?.GetValue<string>() ?? "und");
            document.ReplaceCaptions(sequence.Id, before, after);
            return new JsonObject { ["track"] = SoundId(after.Tracks[^1].Id) };
        });
        Register("caption_add", "Insert a cue on a free range of a caption track. Times in seconds, end exclusive.",
            """{"type":"object","properties":{"track":{"type":"string"},"start":{"type":"number","minimum":0},"end":{"type":"number","minimum":0},"text":{"type":"string","minLength":1}},"required":["track","start","end","text"],"additionalProperties":false}""",
            true, a => SoundCaption(a, insert: true));
        Register("caption_update", "Change cue text or timing in seconds. Omit unchanged fields. Cannot overlap adjacent cues.",
            """{"type":"object","properties":{"track":{"type":"string"},"cue":{"type":"string"},"start":{"type":"number","minimum":0},"end":{"type":"number","minimum":0},"text":{"type":"string","minLength":1}},"required":["track","cue"],"additionalProperties":false}""",
            true, a => SoundCaption(a));
        Register("caption_delete", "Remove a single cue by caption track and cue ID.",
            """{"type":"object","properties":{"track":{"type":"string"},"cue":{"type":"string"}},"required":["track","cue"],"additionalProperties":false}""",
            true, a => SoundCaption(a, delete: true));

        Register("audio_get", "Read gain, pan and fades in seconds on an audio clip.",
            """{"type":"object","properties":{"clip":{"type":"string"}},"required":["clip"],"additionalProperties":false}""", false, a =>
        {
            var v = document.AudioEffects(sequence.Id, Id(a, "clip"));
            // Express a sound boundary as elapsed seconds.
            static double Seconds(Rational r) => r.Denominator > 0 ? (double)r.Numerator / r.Denominator : 0;
            return new JsonObject
            {
                ["locked"] = v.Locked, ["gain"] = v.Gain, ["gain_automated"] = v.GainKeys.Count != 0,
                ["pan"] = v.Pan, ["fade_in"] = Seconds(v.FadeIn), ["fade_out"] = Seconds(v.FadeOut)
            };
        });
        Register("audio_gain", "Set linear gain of an audio clip without gain keyframes. 0 is silent, 1 is unity.",
            """{"type":"object","properties":{"clip":{"type":"string"},"gain":{"type":"number","minimum":0,"maximum":4}},"required":["clip","gain"],"additionalProperties":false}""", true, a =>
        {
            var v = SoundClip(a);
            if (!v.GainAutomationAvailable || v.GainKeys.Count != 0) throw new InvalidOperationException("Gain unavailable or automated");
            double gain = Number(a["gain"]!);
            if (gain != v.Gain) document.SetClipGain(v, gain);
            return new JsonObject { ["gain"] = gain };
        });
        Register("audio_pan", "Set audio clip pan from -1 (left) to 1 (right).",
            """{"type":"object","properties":{"clip":{"type":"string"},"pan":{"type":"number","minimum":-1,"maximum":1}},"required":["clip","pan"],"additionalProperties":false}""", true, a =>
        {
            var v = SoundClip(a);
            double pan = Number(a["pan"]!);
            if (pan != v.Pan) document.SetClipPan(v, pan);
            return new JsonObject { ["pan"] = pan };
        });
        Register("audio_fades", "Set both audio clip fade durations in seconds, zero disables a fade. Combined duration cannot exceed clip length.",
            """{"type":"object","properties":{"clip":{"type":"string"},"fade_in":{"type":"number","minimum":0},"fade_out":{"type":"number","minimum":0}},"required":["clip","fade_in","fade_out"],"additionalProperties":false}""", true, a =>
        {
            var v = SoundClip(a);
            var block = document.Tracks(sequence.Id).Single(t => t.Id == v.Track).Blocks.Single(b => b.Id == v.Clip);
            // Convert sound timing to the integer microsecond representation.
            long Micros(string key) => checked((long)Math.Round(Number(a[key]!) * 1_000_000, MidpointRounding.AwayFromZero));
            long head = Micros("fade_in"), tail = Micros("fade_out");
            double length = (double)block.End.Numerator / block.End.Denominator - (double)block.Start.Numerator / block.Start.Denominator;
            if (checked(head + tail) > Math.Round(length * 1_000_000)) throw new ArgumentException("Fades exceed clip duration");
            document.SetClipFades(v, new Rational(head, 1_000_000), new Rational(tail, 1_000_000));
            return new JsonObject { ["fade_in"] = head / 1e6, ["fade_out"] = tail / 1e6 };
        });
    }

    /// <summary>Resolve audio for the requested clip.</summary>
    private AudioChain SoundClip(JsonObject args)
    {
        // AudioEffects resolves the ID only among audio blocks in this sequence.
        var view = document.AudioEffects(sequence.Id, Id(args, "clip"));
        return !view.Locked ? view : throw new InvalidOperationException("Audio track locked");
    }

    /// <summary>Build an insert, update or deletion against the current caption snapshot.</summary>
    private JsonObject SoundCaption(JsonObject a, bool insert = false, bool delete = false)
    {
        var before = document.ReadCaptions(sequence.Id);
        int index = Enumerable.Range(0, before.Tracks.Count).Single(i => SoundId(before.Tracks[i].Id) == a["track"]!.GetValue<string>());
        var track = before.Tracks[index];
        if (track.Locked) throw new InvalidOperationException("Caption track locked");
        Captions after;
        Guid id;
        if (insert)
        {
            long start = Frame(a, "start");
            after = before.Insert(index, start, Frame(a, "end"), a["text"]!.GetValue<string>());
            id = after.Tracks[index].Cues.Single(c => c.Start == start).Id;
        }
        else
        {
            var cue = track.Cues.Single(c => SoundId(c.Id) == a["cue"]!.GetValue<string>());
            id = cue.Id;
            if (!delete && a.Count == 2) throw new ArgumentException("Missing caption changes");
            after = delete ? before.Remove(index, id) : before.Revise(index, id,
                a.ContainsKey("start") ? Frame(a, "start") : cue.Start,
                a.ContainsKey("end") ? Frame(a, "end") : cue.End,
                a["text"]?.GetValue<string>() ?? cue.Text);
        }
        document.ReplaceCaptions(sequence.Id, before, after);
        return new JsonObject { ["cue"] = SoundId(id) };
    }
}
