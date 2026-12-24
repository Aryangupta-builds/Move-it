using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace MoveIt;

// The ONE look for every dialog and drop-down menu. Use MiDialog and MiMenu, never ContentDialog / MenuFlyout directly
// (tools/test_ui_style.py checks this). Keyboard (arrows, Enter, Esc) comes from the WinUI controls themselves.
static class MiUi
{
    /// the theme chosen in Settings (set by ApplyTheme); Default follows Windows
    public static ElementTheme Theme = ElementTheme.Default;

    public static Style? Find(string key) => Application.Current.Resources.TryGetValue(key, out var v) ? v as Style : null;

    // first word of the item text -> Segoe icon, used only when the item has no icon of its own
    static readonly (string Start, string Glyph)[] Icons =
    {
        ("Copy", "\uE8C8"), ("Select", "\uE8B3"), ("Remove", "\uE74D"), ("Delete", "\uE74D"), ("Rename", "\uE8AC"),
        ("Nickname", "\uE8AC"), ("Add", "\uE710"), ("Send", "\uE724"), ("Summary", "\uE74E"), ("Detailed", "\uE8A5"),
        ("Export", "\uE74E"), ("Save", "\uE74E"), ("Open", "\uE8E5"), ("Options", "\uE713"), ("Go Global", "\uE774"),
        ("Renew", "\uE72C"), ("Turn off", "\uE711"), ("Contact", "\uE77B"), ("Info", "\uE946"), ("Block", "\uE8F8"),
        ("Verify", "\uE73E"), ("Leave", "\uE711"), ("Clear", "\uE711")
    };

    public static string? Glyph(string text)
    {
        foreach (var (start, glyph) in Icons) if (text.StartsWith(start, StringComparison.OrdinalIgnoreCase)) return glyph;
        return null;
    }

    /// items that take something away are shown in red
    public static bool IsDanger(string text) => text.StartsWith("Remove", StringComparison.OrdinalIgnoreCase) || text.StartsWith("Delete", StringComparison.OrdinalIgnoreCase);
}

/// a dialog with the app's theme, rounded corners and rounded buttons
sealed partial class MiDialog : ContentDialog
{
    public MiDialog()
    {
        // a subclass gets no default look by itself, so it is named here
        if (MiUi.Find("DefaultContentDialogStyle") is { } look) Style = look;
        RequestedTheme = MiUi.Theme;
        CornerRadius = new CornerRadius(14);
        Opened += (_, _) =>
        {
            var normal = MiUi.Find("MiButton");
            PrimaryButtonStyle ??= DefaultButton == ContentDialogButton.Primary ? MiUi.Find("MiPrimaryButton") : normal;
            SecondaryButtonStyle ??= normal;
            CloseButtonStyle ??= normal;
        };
    }
}

/// a compact rounded drop-down: icon on the left, red for items that remove something
sealed partial class MiMenu : MenuFlyout
{
    public MiMenu()
    {
        Opening += (_, _) =>
        {
            var look = new Style(typeof(MenuFlyoutPresenter));
            if (MiUi.Find("DefaultMenuFlyoutPresenterStyle") is { } basic) look.BasedOn = basic;
            look.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(14)));
            look.Setters.Add(new Setter(FrameworkElement.RequestedThemeProperty, MiUi.Theme));
            MenuFlyoutPresenterStyle = look;
            foreach (var entry in Items)
            {
                if (entry is not MenuFlyoutItem item) continue;
                item.MinHeight = Math.Max(item.MinHeight, 36);   // compact rows
                item.CornerRadius = new CornerRadius(8);
                if (item is ToggleMenuFlyoutItem or RadioMenuFlyoutItem) continue;   // the check mark is their icon
                if (item.Icon is null && MiUi.Glyph(item.Text) is { } glyph) item.Icon = new FontIcon { Glyph = glyph };
                if (MiUi.IsDanger(item.Text) && Application.Current.Resources.TryGetValue("ErrBrush", out var red) && red is Brush brush)
                {
                    item.Foreground = brush;
                    if (item.Icon is { } icon) icon.Foreground = brush;
                }
            }
        };
    }
}
