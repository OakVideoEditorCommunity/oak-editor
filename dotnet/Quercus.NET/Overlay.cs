namespace Quercus;

public sealed unsafe partial class EditorSession
{
    private Overlay? overlay;

    public readonly record struct EffectClock(double Start, double MediaIn, double Length, double Speed, bool Reversed)
    {
        /// <summary>Convert sequence seconds to effect time using the clip’s speed and direction.</summary>
        public double At(double seconds)
        {
            double delta = (seconds - Start) * Speed;
            return MediaIn + (Reversed ? Length - delta : delta);
        }
    }

    /// <summary>Request a native interactive overlay for a node in the supplied graph.</summary>
    public Overlay? OpenOverlay(EffectGraph graph, ulong node)
    {
        CheckAccess();
        graph.Validate(this);
        if (!OpenFxEnabled || !graph.Effects.Contains(node) || !graph.Nodes.Single(n => n.Id == node).Enabled)
            return null;
        ulong instance = Native.effect_plugin_instance_handle(project, node);
        if (instance == 0) return null;
        // Convert rational clip timing to the plug-in’s floating-point clock.
        static double Seconds(Rational value) => (double)value.Numerator / value.Denominator;
        var clock = new EffectClock(Seconds(Native.block_in(project, graph.Clip)),
            Seconds(Native.block_media_in(project, graph.Clip)), Seconds(Native.block_length(project, graph.Clip)),
            Native.block_speed(project, graph.Clip), Native.block_reversed(project, graph.Clip) != 0);
        overlay?.Dispose();
        ulong id;
        int status = Native.ofx_interact_create_checked(instance, &id);
        if (status == 14) return null; // kOfxStatReplyDefault, no custom overlay
        if (status != 0 || id == 0) throw new InvalidOperationException($"OpenFX interact ({status})");
        return overlay = new Overlay(this, id, clock);
    }

    /// <summary>Editor-thread interaction with the selected effect. Coordinates use the
    /// last drawn viewport in pixels with the origin at the top left.</summary>
    public sealed class Overlay : IDisposable
    {
        private readonly EditorSession editor;
        private readonly ulong id;
        private bool focused;
        private double time;

        private readonly EffectClock clock;
        /// <summary>Associate the interact handle with its owning editor and clip clock.</summary>
        internal Overlay(EditorSession editor, ulong id, EffectClock clock) =>
            (this.editor, this.id, this.clock) = (editor, id, clock);

        /// <summary>Require live interaction on the session owner thread.</summary>
        private void Check()
        {
            editor.CheckAccess();
            ObjectDisposedException.ThrowIf(editor.overlay != this, this);
        }

        /// <summary>Retire the interact only if it still belongs to this editor.</summary>
        public void Dispose()
        {
            editor.CheckThread();
            if (editor.overlay != this) return;
            editor.overlay = null;
            if (focused) Native.ofx_interact_lose_focus(id, time);
            Native.ofx_interact_destroy(id);
        }

        /// <summary>Forward focus transitions once so plug-ins can start and stop input capture.</summary>
        public void Focus(bool value)
        {
            Check();
            if (focused == value) return;
            if (value) Native.ofx_interact_gain_focus(id, time);
            else Native.ofx_interact_lose_focus(id, time);
            focused = value;
        }

        /// <summary>Run idle processing at the current effect time and report redraw demand.</summary>
        public bool Idle()
        {
            Check();
            Native.ofx_interact_idle_at(id, time);
            return (Native.ofx_interact_take_redraw(id) | Native.ofx_interact_take_swap(id)) != 0;
        }

        /// <summary>Translate pointer state into native pen motion and button events.</summary>
        public bool Pen(double x, double y, bool pressed, bool motion)
        {
            Check();
            if (!double.IsFinite(x) || !double.IsFinite(y)) return false;
            if (motion) return Native.ofx_interact_pen_motion(id, x, y, pressed ? (byte)1 : (byte)0, time) == 0;
            return (pressed ? Native.ofx_interact_pen_down(id, x, y, time)
                : Native.ofx_interact_pen_up(id, x, y, time)) == 0;
        }

        /// <summary>Send both the key symbol and UTF-8 text for a keyboard transition.</summary>
        public bool Key(int symbol, string text, bool down)
        {
            Check();
            var bytes = Utf8.GetBytes(text);
            fixed (byte* p = bytes)
                return (down ? Native.ofx_interact_key_down(id, symbol, p, (nuint)bytes.Length, time)
                    : Native.ofx_interact_key_up(id, symbol, p, (nuint)bytes.Length, time)) == 0;
        }

        /// <summary>Rasterize the interactive overlay with separate buffer dimensions and logical
        /// extents.</summary>
        public float[] Draw(int width, int height, double extentWidth, double extentHeight, double seconds)
        {
            Check();
            if (width is < 1 or > 4096 || height is < 1 or > 4096 || width * height > 8388608 ||
                !double.IsFinite(seconds) || !double.IsFinite(extentWidth) || !double.IsFinite(extentHeight) ||
                extentWidth <= 0 || extentHeight <= 0) throw new ArgumentException("Invalid overlay viewport");
            var pixels = new float[width * height * 4];
            if (Native.ofx_gl_acquire() == 0) throw new InvalidOperationException("OpenFX GL context");
            int texture = 0, fbo = 0;
            try
            {
                texture = Native.ofx_gl_create_output_texture(width, height);
                if (texture <= 0) throw new InvalidOperationException("OpenFX GL texture");
                fbo = Native.ofx_gl_create_fbo(texture, width, height);
                if (fbo <= 0) throw new InvalidOperationException("OpenFX GL framebuffer");
                Native.ofx_gl_bind_fbo(fbo);
                Native.ofx_gl_set_viewport(width, height);
                Native.ofx_gl_clear_color(0, 0, 0, 0);
                Native.ofx_gl_clear();
                time = clock.At(seconds);
                int status = Native.ofx_interact_draw_scaled(id, width, height, width / extentWidth,
                    height / extentHeight, time, 1, 1);
                if (status == 14) return pixels;
                if (status != 0) throw new InvalidOperationException($"OpenFX draw ({status})");
                Native.ofx_gl_bind_fbo(fbo);
                fixed (float* p = pixels)
                    if (Native.ofx_gl_read_pixels_f32(width, height, p, (nuint)pixels.Length) != pixels.Length)
                        throw new InvalidOperationException("OpenFX GL readback");
                return pixels;
            }
            finally
            {
                if (fbo > 0) Native.ofx_gl_delete_fbo(fbo);
                if (texture > 0) Native.ofx_gl_delete_texture(texture);
                Native.ofx_gl_release();
            }
        }
    }
}
