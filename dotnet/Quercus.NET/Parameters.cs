using Microsoft.Win32.SafeHandles;

namespace Quercus;

internal sealed class ParamHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    /// <summary>Own a native parameter enumeration.</summary>
    internal ParamHandle(nint address) : base(true) => SetHandle(address);
    /// <summary>Release parameter storage after copying the descriptors.</summary>
    protected override bool ReleaseHandle()
    {
        Native.editor_params_release(handle);
        return true;
    }
}

public enum CurveMode { Hold, Linear, Bezier }
public sealed record EffectKey(Rational Time, string Value, CurveMode Mode, double InX, double InY, double OutX, double OutY);
public sealed record EffectParameter(string Id, string Label, int Element, ParameterKind Kind, string Value,
    bool Animatable, IReadOnlyList<EffectKey> Keys, IReadOnlyList<string> Options)
{
    public IReadOnlyList<double>? Minimum { get; init; }
    public IReadOnlyList<double>? Maximum { get; init; }
}

public sealed unsafe partial class EditorSession
{
    /// <summary>Enumerate value inputs for a specific graph node.</summary>
    public IReadOnlyList<EffectParameter> Parameters(EffectGraph graph, ulong node) =>
        Parameters(graph, node, includeButtons: false);

    /// <summary>Optionally expose momentary actions alongside value inputs.</summary>
    public IReadOnlyList<EffectParameter> Parameters(EffectGraph graph, ulong node, bool includeButtons)
    {
        CheckAccess();
        if (graph.Owner != this || !graph.Nodes.Any(n => n.Id == node && n.Role == GraphRole.Effect))
            throw new ArgumentException("Not an effect in this graph");
        string type = graph.Nodes.First(n => n.Id == node).Type;
        using var handle = new ParamHandle(Native.editor_params_snapshot(session, node));
        if (handle.IsInvalid) throw new InvalidOperationException("Missing effect");
        return ReadParameters(type,handle,includeButtons);
    }

    [System.Runtime.InteropServices.LibraryImport("quercus_engine",EntryPoint="quercus_editor_params_defaults")]
    private static partial nint ParameterDefaults(byte* id,nuint length);

    public static IReadOnlyList<EffectParameter> BuiltinParameters(string type)
    {
        var bytes = Utf8.GetBytes(type);
        fixed (byte* id = bytes)
        {
            using var handle = new ParamHandle(ParameterDefaults(id,(nuint)bytes.Length));
            return handle.IsInvalid ? [] : ReadParameters(type,handle,false);
        }
    }

    private static IReadOnlyList<EffectParameter> ReadParameters(string type, ParamHandle handle, bool includeButtons)
    {
        var result = new List<EffectParameter>();
        int count = Native.editor_params_count(handle);
        for (int i = 0; i < count; i++)
        {
            ParamRaw raw;
            if (Native.editor_params_at(handle, i, &raw) == 0) throw new InvalidDataException("Missing input");
            var id = GraphText((p, n) => Native.editor_params_input_at(handle, i, p, n));
            var label = GraphText((p, n) => Native.editor_params_label_at(handle, i, p, n));
            const int pushButtonType = 22; // Quercus ValueType::PushButton
            if (raw.value_type == pushButtonType)
            {
                if (includeButtons)
                    result.Add(new(id, label, -1, ParameterKind.Button, "", false, [], []));
                continue;
            }
            var options = new List<string>();
            double[]? min = null, max = null;
            for (int j = 0; j < raw.property_count; j++)
            {
                var name = GraphText((p, n) => Native.editor_params_property_key_at(handle, i, j, p, n));
                if (name is "min" or "max")
                {
                    PropertyRaw property;
                    if (Native.editor_params_property_at(handle, i, j, &property) == 0)
                        throw new InvalidDataException("Missing parameter limits");
                    if (property.value.has_pod != 0 && property.value.pod.kind is >= 1 and <= 9)
                    {
                        var bound = ParameterValue.Components(property.value.pod);
                        if (name == "min") min = bound;
                        else max = bound;
                    }
                }
                if (name == "combo_option")
                    options.Add(GraphText((p, n) => Native.editor_params_property_text_at(handle, i, j, p, n)));
            }
            for (int j = 0; j < raw.value_count; j++)
            {
                int element = Native.editor_params_value_element_at(handle, i, j);
                const uint arrayFlag = 1u << 2;
                if (element >= 0 && (raw.flags & arrayFlag) == 0) continue;
                ValueRaw value;
                if (Native.editor_params_value_at(handle, i, element, &value) == 0)
                    throw new InvalidDataException("Missing value");
                var kind = value.has_text != 0 ? ParameterKind.Text : (ParameterKind)value.pod.kind;
                if (kind != ParameterKind.Text && (value.has_pod == 0 || kind is < ParameterKind.Integer or > ParameterKind.Combo))
                    continue;
                string text = kind == ParameterKind.Text ?
                    GraphText((p, n) => Native.editor_params_value_text_at(handle, i, element, p, n)) :
                    ParameterValue.Format(value.pod);
                int keyCount = Native.editor_params_keyframe_count(handle, i, element);
                var keys = new List<EffectKey>();
                for (int k = 0; k < keyCount; k++)
                {
                    KeyframeRaw key;
                    if (Native.editor_params_keyframe_at(handle, i, element, k, &key) == 0)
                        throw new InvalidDataException("Missing key");
                    if (key.value.has_pod == 0 || key.value.pod.kind != (int)kind) continue;
                    keys.Add(new(key.time, ParameterValue.Format(key.value.pod), (CurveMode)key.interpolation,
                        key.bezier_in_x, key.bezier_in_y, key.bezier_out_x, key.bezier_out_y));
                }
                if (kind is ParameterKind.Float or ParameterKind.Integer or ParameterKind.Vector2 or ParameterKind.Vector3 or ParameterKind.Vector4 &&
                    ParameterLimits.For(type, id) is { } policy)
                {
                    min = min?.Select(x => Math.Max(x, policy.Minimum)).ToArray() ?? [policy.Minimum];
                    max = max?.Select(x => Math.Min(x, policy.Maximum)).ToArray() ?? [policy.Maximum];
                }
                result.Add(new(id, label, element, kind, text, kind != ParameterKind.Text && (raw.flags & 2) == 0,
                    keys.AsReadOnly(), options.AsReadOnly()) { Minimum = min, Maximum = max });
            }
        }
        return result.AsReadOnly();
    }

    // The engine stores reduced fractions with signed 32-bit components.
    // Reject approximations before they can target a neighbouring key.
    /// <summary>Normalize key positions to a valid nonnegative rational time.</summary>
    internal static Rational KeyTime(Rational time)
    {
        long n = time.Numerator, d = time.Denominator;
        if (n < 0 || d <= 0) throw new ArgumentOutOfRangeException(nameof(time));
        long a = n, b = d;
        while (b != 0) (a, b) = (b, a % b);
        if (n / a > int.MaxValue || d / a > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(time));
        return new(n / a, d / a);
    }

    /// <summary>Verify graph ownership and node editability before parameter writes.</summary>
    private void CheckEditableParameter(EffectGraph graph, ulong node)
    {
        graph.Validate(this);
        if (graph.Nodes.Any(n => n.Id == node && n.Type == TextType) &&
            Native.editor_text_has_caption_design(session, node) != 0)
            throw new InvalidOperationException("Edit the caption design instead of plain text parameters");
    }

    /// <summary>Trigger a transient plug-in command without storing it as a parameter value.</summary>
    public void PushParameterButton(EffectGraph graph, ulong node, string id)
    {
        CheckEditableParameter(graph, node);
        byte[] input = Utf8.GetBytes(id);
        fixed (byte* p = input)
            RunEdit(EditOperation.PushNodeButton, new() { a = node, input_id = (nint)p, input_id_len = (nuint)input.Length }, "");
    }

    /// <summary>Write a typed element as a static value or a key at the supplied time.</summary>
    public void SetParameter(EffectGraph graph, ulong node, string id, int element, string text,
        Rational? time = null, CurveMode mode = CurveMode.Linear)
    {
        CheckEditableParameter(graph, node);
        var fields = Parameters(graph, node);
        var field = fields.SingleOrDefault(p => p.Id == id && p.Element == element);
        if (field == null && id == "args_in" && element >= 1 &&
            graph.Nodes.Any(n => n.Id == node && n.Type == TextType))
            field = new(id, "Arguments", element, ParameterKind.Text, "", false, [], []);
        if (field == null) throw new ArgumentException("Missing parameter");
        if (time.HasValue && (!field.Animatable || !Enum.IsDefined(mode)))
            throw new ArgumentException("Invalid keyframe");
        if (field.Options.Count > 0 && field.Kind == ParameterKind.Combo &&
            (!int.TryParse(text, out int index) || index < 0 || index >= field.Options.Count))
            throw new ArgumentOutOfRangeException(nameof(text));
        byte[] input = Utf8.GetBytes(id);
        fixed (byte* p = input)
        {
            var args = new QuercusEditParams { a = node, input_id = (nint)p, input_id_len = (nuint)input.Length, element = element };
            if (field.Kind == ParameterKind.Text)
            {
                if (text.Contains('\0')) throw new ArgumentException("NUL in text");
                RunEdit(EditOperation.SetNodeTextValue, args, text);
                return;
            }
            args.node_value = ParameterValue.Parse(field.Kind, text);
            ParameterValue.Validate(args.node_value, field.Minimum?.ToArray(), field.Maximum?.ToArray());
            if (time is { } keyTime)
            {
                args.rate = keyTime = KeyTime(keyTime);
                args.kind = (int)mode;
                var previous = field.Keys.FirstOrDefault(k => k.Time.Equals(keyTime));
                if (previous != null)
                {
                    args.bezier_in_x = previous.InX;
                    args.bezier_in_y = previous.InY;
                    args.bezier_out_x = previous.OutX;
                    args.bezier_out_y = previous.OutY;
                }
            }
            var edit = time.HasValue ? EditOperation.UpsertNodeKeyframe : EditOperation.SetNodeStandardValue;
            // A manual resize owns the text box until automatic sizing is enabled again.
            // Reuse the viewer gesture's transaction when a corner also moves the box.
            if (id != "size_in" || !fields.Any(f => f.Id == "auto_size_in" && f.Value == "1") ||
                !graph.Nodes.Any(n => n.Id == node && n.Type == TextType))
            {
                RunEdit(edit, args, "");
                return;
            }
            bool ownGroup = !editGroupOpen;
            if (ownGroup) BeginEditGroup("Resize text box");
            try
            {
                SetParameter(graph, node, "auto_size_in", -1, "0");
                RunEdit(edit, args, "");
            }
            catch
            {
                if (ownGroup) FinishEditGroup(false);
                throw;
            }
            if (ownGroup) FinishEditGroup(true);
        }
    }

    /// <summary>Delete the selected element’s key at one exact position.</summary>
    public void RemoveKey(EffectGraph graph, ulong node, string id, int element, Rational time)
    {
        CheckEditableParameter(graph, node);
        var field = Parameters(graph, node).Single(p => p.Id == id && p.Element == element);
        time = KeyTime(time);
        if (!field.Keys.Any(k => k.Time.Equals(time))) throw new ArgumentException("Missing key");
        byte[] input = Utf8.GetBytes(id);
        fixed (byte* p = input)
            RunEdit(EditOperation.RemoveNodeKeyframe, new()
            {
                a = node, input_id = (nint)p, input_id_len = (nuint)input.Length, element = element, rate = time
            }, "");
    }
}
