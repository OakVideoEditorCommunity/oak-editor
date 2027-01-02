using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace OakEffects;

internal static class GestureCapture
{
    internal static void Start(Control owner, IPointer pointer, Action? restore = null)
    {
        owner.Focusable = true;
        owner.Focus();
        pointer.Capture(owner);
        owner.AddHandler(InputElement.KeyDownEvent, Cancel, RoutingStrategies.Tunnel);
        owner.PointerCaptureLost += Lost;
        void Cancel(object? sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape || pointer.Captured != owner) return;
            e.Handled = true;
            pointer.Capture(null);
            restore?.Invoke();
        }
        void Lost(object? sender, PointerCaptureLostEventArgs e)
        {
            owner.RemoveHandler(InputElement.KeyDownEvent, Cancel);
            owner.PointerCaptureLost -= Lost;
        }
    }
}
