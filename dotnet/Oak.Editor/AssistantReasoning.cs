using System.Text;
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Layout;
using Avalonia.Media;

internal sealed partial class Workspace
{
    // The provider may emit thousands of tiny deltas per turn. Only append on
    // the transport thread. Layout and navigation stay on the UI thread.
    private sealed class ReasoningView
    {
        internal const int PageSize = 2048;
        private readonly object gate = new();
        private StringBuilder stream = new();
        private string? saved;
        private int renderedLength;
        private int page;
        private bool follow = true;
        private readonly Button previous = new() { Content = "‹" };
        private readonly Button next = new() { Content = "›" };
        private readonly Button latest = new() { Content = "»" };
        private readonly TextBlock counter = new() { VerticalAlignment = VerticalAlignment.Center };
        private readonly StackPanel navigation = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
        internal readonly SelectableTextBlock Body = new()
        {
            TextWrapping = TextWrapping.Wrap, FontSize = 11, LineHeight = 17, Foreground = assistantMutedBrush
        };
        internal readonly Expander Panel = new()
        {
            Tag = "assistant-reasoning", HorizontalAlignment = HorizontalAlignment.Stretch,
            Header = Labels.Translate("ui.AssistantSessions.reasoning", "Reasoning")
        };

        /// <summary>Initialize paged provider reasoning from saved text or a live stream.</summary>
        internal ReasoningView(string? history = null)
        {
            saved = history;
            Panel.IsVisible = !string.IsNullOrEmpty(history);
            follow = history == null;
            // Expose the navigation action through its tooltip and accessible name.
            static void Describe(Button button, string name)
            {
                ToolTip.SetTip(button, name);
                AutomationProperties.SetName(button, name);
            }
            Describe(previous, Labels.Translate("ai.reasoning.previous", "Previous page"));
            Describe(next, Labels.Translate("ai.reasoning.next", "Next page"));
            Describe(latest, Labels.Translate("ai.reasoning.latest", "Follow latest"));
            navigation.Children.Add(previous);
            navigation.Children.Add(counter);
            navigation.Children.Add(next);
            navigation.Children.Add(latest);
            Panel.Content = new StackPanel { Spacing = 4, Children = { navigation, Body } };
            Panel.PropertyChanged += (_, change) =>
            {
                if (change.Property != Expander.IsExpandedProperty) return;
                if (Panel.IsExpanded) Refresh(true);
                else Body.Text = null;
            };
            previous.Click += (_, _) => Navigate(page - 1);
            next.Click += (_, _) => Navigate(page + 1);
            latest.Click += (_, _) => Navigate(int.MaxValue);
        }

        /// <summary>Select a page without following the growing tail automatically.</summary>
        internal void Navigate(int destination)
        {
            page = Math.Max(0, destination);
            follow = destination == int.MaxValue;
            Refresh(true);
        }

        /// <summary>Buffer a provider fragment without forcing a full text layout.</summary>
        internal void Append(string part)
        {
            if (string.IsNullOrEmpty(part)) return;
            lock (gate) stream.Append(part);
        }

        /// <summary>Capture accumulated text under the stream lock for history persistence.</summary>
        internal string? Snapshot()
        {
            lock (gate) return saved ?? (stream.Length == 0 ? null : stream.ToString());
        }

        /// <summary>Seal the live text for later navigation without forcing the panel open.</summary>
        internal void Finish()
        {
            if (!Panel.IsExpanded) follow = false;
            lock (gate)
            {
                saved = stream.Length == 0 ? null : stream.ToString();
                stream = new();
            }
            Refresh();
        }

        // Never split a surrogate pair at the boundary. Compute the same
        // boundary for both adjacent pages, including during live updates.
        /// <summary>Move page breaks off the low surrogate of a UTF-16 pair.</summary>
        private int Boundary(int offset) => offset > 0 && char.IsLowSurrogate(
            saved != null ? saved[offset] : stream[offset]) ? offset - 1 : offset;

        /// <summary>Refresh only the visible reasoning page and avoid rebuilding unchanged text.</summary>
        internal bool Refresh(bool force = false)
        {
            int length;
            lock (gate) length = saved?.Length ?? stream.Length;
            if (length == 0 || (!force && length == renderedLength)) return false;
            int oldLength = renderedLength;
            renderedLength = length;
            Panel.IsVisible = true;
            if (!Panel.IsExpanded) return true;

            int last = (length - 1) / PageSize;
            page = follow ? last : Math.Min(page, last);
            navigation.IsVisible = last != 0;
            previous.IsEnabled = page > 0;
            next.IsEnabled = page < last;
            latest.IsEnabled = !follow;
            counter.Text = $"{page + 1} / {last + 1}";
            // Once the visible page is full, later deltas affect the page count only.
            // Avoid laying out the same text on every token while the user reads back.
            if (!force && oldLength >= (page + 1) * PageSize) return true;
            string text;
            lock (gate)
            {
                int start = Boundary(page * PageSize);
                int end = page == last ? length : Boundary((page + 1) * PageSize);
                text = saved != null ? saved[start..end] : stream.ToString(start, end - start);
            }
            Body.Text = text;
            return true;
        }
    }
}
