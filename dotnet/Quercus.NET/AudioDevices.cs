using System.Runtime.InteropServices;
using System.Text;

namespace Quercus;

// Quercus exports these vector helpers through export_vec! in vecs.rs.
// The generated header only includes the device-list producers. Elements
// are borrowed UTF-8 slices, valid until the owning vector is released.
internal static unsafe partial class Native
{
    [LibraryImport("quercus_engine", EntryPoint = "quercus_vec_string_len")]
    internal static partial nuint vec_string_len(nint vector);
    [LibraryImport("quercus_engine", EntryPoint = "quercus_vec_string_get")]
    internal static partial byte* vec_string_get(nint vector, nuint index, nuint* length);
    [LibraryImport("quercus_engine", EntryPoint = "quercus_vec_string_release")]
    internal static partial void vec_string_release(nint vector);
}

public sealed unsafe partial class AudioOutput
{
    public static string[] DeviceNames(bool output)
    {
        nint vector = output ? Native.audio_manager_output_device_names() : Native.audio_manager_input_device_names();
        if (vector == 0) throw new IOException("Audio device discovery failed");
        try
        {
            var names = new string[checked((int)Native.vec_string_len(vector))];
            for (int i = 0; i < names.Length; i++)
            {
                nuint length;
                var bytes = Native.vec_string_get(vector, (nuint)i, &length);
                if (bytes == null) throw new InvalidDataException("Missing audio device name");
                names[i] = Encoding.UTF8.GetString(bytes, checked((int)length));
            }
            return names;
        }
        finally { Native.vec_string_release(vector); }
    }

    // Resolve names just before use. Saved indices could target a completely
    // different device after a reboot or a USB interface being unplugged.
    public static (int Output, int Input) ResolveDevices(string output, string input)
    {
        static int Resolve(string name, bool playback)
        {
            if (name.Length == 0) return -1;
            byte[] utf8 = Encoding.UTF8.GetBytes(name);
            fixed (byte* text = utf8)
                return Native.audio_manager_device_index_by_name(text, (nuint)utf8.Length, playback ? (byte)1 : (byte)0);
        }
        return (Resolve(output, true), Resolve(input, false));
    }

    public void SelectDevices((int Output, int Input) devices)
    {
        Check();
        if (devices.Output < -1 || devices.Input < -1) throw new ArgumentOutOfRangeException(nameof(devices));
        if (Native.audio_manager_set_output_device(devices.Output) == 0 ||
            Native.audio_manager_set_input_device(devices.Input) == 0)
            throw new IOException("Could not select audio devices");
    }
}
