using Avalonia;
using Avalonia.Controls;
using Avalonia.Styling;

/// <summary>
/// Shared spacing for popup menu rows. Top-level menu-bar entries stay
/// compact while dropdown and context-menu items (including nested submenus)
/// keep their labels at least 12 DIP from the popup edge.
/// </summary>
internal static class MenuSpacing
{
    internal const double HorizontalPadding = 12;

    /// <summary>Install consistent padding for menu entries.</summary>
    internal static void Install(Styles styles)
    {
        styles.Add(new Style(x => x.OfType<MenuItem>())
        {
            Setters =
            {
                new Setter(MenuItem.PaddingProperty, new Thickness(HorizontalPadding, 4))
            }
        });

        styles.Add(new Style(x => x.OfType<MenuItem>().Class(":top-level"))
        {
            Setters =
            {
                new Setter(MenuItem.PaddingProperty, new Thickness(8, 0))
            }
        });

        styles.Add(new Style(x => x.OfType<MenuItem>().Template()
            .OfType<TextBlock>().Name("PART_InputGestureText"))
        {
            Setters =
            {
                new Setter(TextBlock.MarginProperty, new Thickness(24, 0, 0, 0))
            }
        });
    }
}
