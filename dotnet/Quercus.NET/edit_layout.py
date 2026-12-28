"""Emit blittable command layouts and verify every offset against the C compiler."""
import re

structs = ("OffsetEstimate", "StretchEstimate", "SourceClip", "SyncPlacement", "EncodingParams", "OfxProjectMetadata", "QuercusClipAudioEffectInfo", "QuercusClipAudioState", "ValueRaw", "KeyframeRaw", "PropertyRaw", "ParamRaw", "GraphEdgeRaw", "GraphNodeRaw", "GraphPortRaw", "RawProxyStatus", "ThumbnailInfo", "MinMax", "WaveformInfo", "VideoFrameInfo", "RawMulticamState", "StreamVideoParams", "TimeRange", "AudioBlockInfo", "AudioParams", "ChannelStats", "QuercusLevelStats", "QuercusTrackPlacement", "NodeValue", "ProxyParams", "EditorMarkerRaw", "QuercusClipboardClip", "QuercusEditParams", "QuercusEditResult")
operations = ("CreateSequence", "CreateSequenceFromFootage", "SetSequenceParameters", "CreateFolder", "CreateTextFootage", "PlaceTextClip", "PlaceGeneratorClip", "ImportFootage", "ReprobeUnprobedFootage", "MarkerAdd", "PlaceFootageClip", "PlaceFootageClipsLinked", "CreateMulticamSequence", "SwitchMulticam", "AddTrack", "SetTrackLocked", "SetTrackMuted", "SetTrackSolo", "SplitClipsPreservingLinks", "DeleteClip", "CopyClips", "PasteClips", "PasteClipsInsert", "DuplicateClips", "SetClipsSpeed", "RenameBlocks", "NestClips", "MarkerRemove", "WorkareaSetUndoable", "RemoveTrack", "AddDefaultTransition", "AddTransitionAtSeam", "AddTransitionAtEdge", "CreateAdjustmentLayer", "DeleteArea", "RippleDeleteClip", "RippleTrimClip", "SlipClip", "SlideClip", "RollEdit", "SetBlocksEnabled", "SetClipsLinked", "MoveClipWithLinks", "TrimClip", "DeleteProxy", "SetProxyEnabled", "EffectInsert", "EffectMove", "EffectRemove", "EffectSetEnabled", "CreateNode", "RemoveNode", "Connect", "Disconnect", "SetNodeStandardValue", "PushNodeButton", "SetNodeTextValue", "UpsertNodeKeyframe", "RemoveNodeKeyframe", "UpsertClipAudioKeyframe", "RemoveClipAudioKeyframe", "DeleteEntry", "MoveEntry", "PlaceNestedSequenceClip", "SetMulticamEnabled", "SetAudioRouting", "AlignMulticamAudio", "LinkProxy")


def fields(header, name):
    body, = re.findall(rf"struct {name} {{\n([^}}]+)}};", header)
    for line in body.strip().splitlines():
        kind, field, count = re.fullmatch(r"([\w*]+) (\w+)(?:\[(\d+)\])?;",
                                          line.strip().removeprefix("const ")).groups()
        yield kind, field, count


def declarations(header, types):
    print("public enum EditOperation : uint\n{")
    for name in operations:
        value, = re.findall(rf"^#define QUERCUS_EDITOP_{name.upper()} (\d+)U$", header, re.M)
        print(f"    {name} = {value},")
    print("}\n")
    for name in structs:
        print(f"[StructLayout(LayoutKind.Sequential)]\ninternal unsafe struct {name}\n{{")
        for kind, field, count in fields(header, name):
            cs = "nint" if kind.endswith("*") else types[kind]
            if count:
                print(f"    internal fixed {cs} @{field}[{count}];")
            else:
                print(f"    internal {cs} @{field};")
        print("}\n")


def layout(header, lang):
    if lang == "c":
        print('#include <quercus_engine.h>\n#include <stdio.h>\nint main(void) {')
    else:
        print('using System.Runtime.CompilerServices;\nusing System.Runtime.InteropServices;')
        print('namespace Quercus;')
        print('internal static class Layout { internal static void Print() {')
    for name in ("Rational", *structs):
        if lang == "c":
            print(f'printf("{name} %zu\\n", sizeof({name}));')
        else:
            print(f'Console.WriteLine($"{name} {{Unsafe.SizeOf<{name}>()}}");')
        for _, field, _ in fields(header, name):
            if lang == "c":
                print(f'printf("{field} %zu\\n", offsetof({name}, {field}));')
            else:
                member = {"num": "Numerator", "den": "Denominator"}.get(field, field) if name == "Rational" else field
                print(f'Console.WriteLine("{field} " + Marshal.OffsetOf<{name}>("{member}"));')
    print("}" if lang == "c" else "} }")
