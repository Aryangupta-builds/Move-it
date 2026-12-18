using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace MoveIt;

/// One device on the radar. Key must stay the same for the same device (channel + address), so its circle never moves.
public sealed record RadarDevice(string Key, string Name, bool Laptop, string Detail);

/// Phase 6: the radar with one circle per nearby device (used by Send > nearby devices and by Receive).
///  - Every device has its own fixed slot on two rings. The slot comes from a hash of the key, so a device gets the same place
///    each time, and nothing overlaps (20 slots; any further device is in the "+N" menu, see Hidden).
///  - Hover or keyboard focus shows the full name (and what Move It knows about it) in a popup above the circle.
///  - Click / Enter / Space on a circle raises DeviceChosen with its key: the page then starts the normal connect step.
///  - Devices appear and disappear live; the other circles stay where they are.
/// The names are never drawn on the radar itself, so 10+ devices stay readable.
public sealed class DeviceRadar : UserControl
{
    const double Box = 300, Center = 150, Dot = 38;
    const int RingA = 8, RingB = 12, Slots = RingA + RingB;
    static readonly (double x, double y)[] SlotPos = BuildSlots();

    readonly Radar radar = new();
    readonly Canvas layer = new() { Width = Box, Height = Box };
    readonly TextBlock caption = new() { TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Opacity = 0.8, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 360 };
    readonly Dictionary<string, (int slot, Button btn, ToolTip tip, TextBlock name, TextBlock detail, FontIcon icon)> bubbles = new();
    readonly bool[] used = new bool[Slots];
    string label = "";

    /// Raised on the UI thread with the key of the circle that was chosen.
    public event Action<string>? DeviceChosen;

    /// Start of the accessible name of every circle, for example "Send to " or "Connect to ".
    public string ActionVerb { get; set; } = "Connect to ";

    /// Number of devices that have a circle.
    public int Count => bubbles.Count;

    /// Devices that did not get a circle (more than 20 at once). They are in the "+N" button, so none is ever lost.
    public int Hidden { get; private set; }
    readonly Button more = new() { Width = 40, Height = 40, MinWidth = 40, MinHeight = 40, Padding = new Thickness(0), CornerRadius = new CornerRadius(20), Visibility = Visibility.Collapsed };
    readonly TextBlock moreText = new() { FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 13 };
    List<RadarDevice> overflow = new();

    /// This laptop's name, shown under the radar.
    public string DeviceLabel { set { label = value; ShowCaption(); } }

    public DeviceRadar()
    {
        var stage = new Grid { Width = Box, Height = Box };
        stage.Children.Add(radar);
        stage.Children.Add(layer);
        more.Content = moreText;
        Canvas.SetLeft(more, 252); Canvas.SetTop(more, 252);   // outside the rings, bottom right
        layer.Children.Add(more);
        more.Click += (_, _) => ShowOverflow();
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(more, "More nearby devices");
        var box = new Viewbox { Child = stage, Stretch = Stretch.Uniform, MinWidth = 240, MaxWidth = 420, HorizontalAlignment = HorizontalAlignment.Center };
        var host = new StackPanel { Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
        host.Children.Add(box);
        host.Children.Add(caption);
        Content = host;
        HorizontalAlignment = HorizontalAlignment.Center;
    }

    public void Start() => radar.Start();
    public void Stop() => radar.Stop();

    static (double, double)[] BuildSlots()
    {
        var s = new (double, double)[Slots];
        for (int i = 0; i < RingA; i++) { double a = (i * 360.0 / RingA + 22.5) * Math.PI / 180; s[i] = (Center + 82 * Math.Cos(a), Center + 82 * Math.Sin(a)); }
        for (int i = 0; i < RingB; i++) { double a = (i * 360.0 / RingB) * Math.PI / 180; s[RingA + i] = (Center + 124 * Math.Cos(a), Center + 124 * Math.Sin(a)); }
        return s;
    }

    // FNV-1a: the same key gives the same preferred slot in every run (string.GetHashCode changes with every start)
    static int Pref(string key)
    {
        uint h = 2166136261;
        foreach (char c in key) { h ^= c; h *= 16777619; }
        return (int)(h % Slots);
    }

    void ShowCaption()
    {
        string t = label.Length > 0 ? "This laptop: " + label : "";
        caption.Text = t;
        caption.Visibility = t.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// Shows exactly these devices. Existing circles keep their place; new ones fade in; missing ones fade out.
    public void Update(IReadOnlyList<RadarDevice> devices)
    {
        var keys = new HashSet<string>(devices.Select(d => d.Key));
        foreach (var gone in bubbles.Keys.Where(k => !keys.Contains(k)).ToList())
        {
            var (slot, btn, tip, _, _, _) = bubbles[gone];
            bubbles.Remove(gone); used[slot] = false;
            tip.IsOpen = false;
            btn.IsHitTestVisible = false;
            Fade(btn, 1, 0, 0.25, () => layer.Children.Remove(btn));
        }
        var hiddenList = new List<RadarDevice>();
        foreach (var d in devices)
        {
            if (bubbles.TryGetValue(d.Key, out var b))
            {
                b.name.Text = d.Name; b.detail.Text = d.Detail; b.detail.Visibility = d.Detail.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
                b.icon.Glyph = d.Laptop ? "\uE7F8" : "\uE8EA";
                AutomationNames(b.btn, d);
                continue;
            }
            int slot = -1;
            int pref = Pref(d.Key);
            for (int i = 0; i < Slots; i++) { int s = (pref + i) % Slots; if (!used[s]) { slot = s; break; } }
            if (slot < 0) { hiddenList.Add(d); continue; }
            used[slot] = true;
            bubbles[d.Key] = Create(d, slot);
        }
        overflow = hiddenList; Hidden = hiddenList.Count;
        moreText.Text = "+" + Hidden;
        more.Visibility = Hidden > 0 ? Visibility.Visible : Visibility.Collapsed;
        ToolTipService.SetToolTip(more, Hidden + " more device(s). Click to choose one.");
        ShowCaption();
    }

    // the devices without a circle: one menu, the same choice as a circle
    void ShowOverflow()
    {
        var fly = new MenuFlyout();
        foreach (var d in overflow)
        {
            string key = d.Key;
            var item = new MenuFlyoutItem { Text = d.Name + (d.Detail.Length > 0 ? "  (" + d.Detail.Split('\n')[0] + ")" : "") };
            item.Click += (_, _) => DeviceChosen?.Invoke(key);
            fly.Items.Add(item);
        }
        fly.ShowAt(more);
    }

    void AutomationNames(Button btn, RadarDevice d)
    {
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(btn, ActionVerb + d.Name);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(btn, d.Detail);
    }

    (int, Button, ToolTip, TextBlock, TextBlock, FontIcon) Create(RadarDevice d, int slot)
    {
        var color = d.Laptop ? Windows.UI.Color.FromArgb(255, 47, 128, 237) : Windows.UI.Color.FromArgb(255, 22, 163, 74);
        var hover = d.Laptop ? Windows.UI.Color.FromArgb(255, 86, 160, 250) : Windows.UI.Color.FromArgb(255, 52, 190, 100);
        var press = d.Laptop ? Windows.UI.Color.FromArgb(255, 30, 100, 200) : Windows.UI.Color.FromArgb(255, 15, 120, 55);
        var icon = new FontIcon { Glyph = d.Laptop ? "\uE7F8" : "\uE8EA", FontSize = 18, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) };
        var btn = new Button
        {
            Width = Dot, Height = Dot, MinWidth = Dot, MinHeight = Dot, Padding = new Thickness(0), CornerRadius = new CornerRadius(Dot / 2),
            BorderThickness = new Thickness(2), Content = icon, RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
            RenderTransform = new ScaleTransform(), UseSystemFocusVisuals = true,
        };
        foreach (var (k, c) in new[] { ("", color), ("PointerOver", hover), ("Pressed", press) })
        {
            btn.Resources["ButtonBackground" + k] = new SolidColorBrush(c);
            btn.Resources["ButtonBorderBrush" + k] = new SolidColorBrush(Windows.UI.Color.FromArgb(200, 255, 255, 255));
            btn.Resources["ButtonForeground" + k] = new SolidColorBrush(Microsoft.UI.Colors.White);
        }
        var name = new TextBlock { Text = d.Name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, MaxWidth = 300 };
        var detail = new TextBlock { Text = d.Detail, TextWrapping = TextWrapping.Wrap, MaxWidth = 300, Opacity = 0.8, FontSize = 12, Visibility = d.Detail.Length > 0 ? Visibility.Visible : Visibility.Collapsed };
        var tipBody = new StackPanel { Spacing = 2 };
        tipBody.Children.Add(name); tipBody.Children.Add(detail);
        var tip = new ToolTip { Content = tipBody, Placement = PlacementMode.Top };
        ToolTipService.SetToolTip(btn, tip);
        ToolTipService.SetPlacement(btn, PlacementMode.Top);
        // keyboard focus shows the same popup as hovering
        btn.GotFocus += (_, e) => { if (btn.FocusState == FocusState.Keyboard) tip.IsOpen = true; };
        btn.LostFocus += (_, _) => tip.IsOpen = false;
        string key = d.Key;
        btn.Click += (_, _) => DeviceChosen?.Invoke(key);
        AutomationNames(btn, d);

        Canvas.SetLeft(btn, SlotPos[slot].x - Dot / 2); Canvas.SetTop(btn, SlotPos[slot].y - Dot / 2);
        layer.Children.Add(btn);
        // appears with a small pop; it does not change the position
        Fade(btn, 0, 1, 0.3, null);
        var st = (ScaleTransform)btn.RenderTransform;
        var sb = new Storyboard();
        foreach (var p in new[] { "ScaleX", "ScaleY" })
        {
            var a = new DoubleAnimation { From = 0.2, To = 1, Duration = TimeSpan.FromSeconds(0.35), EasingFunction = new BackEase { Amplitude = 0.5, EasingMode = EasingMode.EaseOut } };
            Storyboard.SetTarget(a, st); Storyboard.SetTargetProperty(a, p); sb.Children.Add(a);
        }
        sb.Begin();
        return (slot, btn, tip, name, detail, icon);
    }

    static void Fade(UIElement el, double from, double to, double seconds, Action? done)
    {
        var a = new DoubleAnimation { From = from, To = to, Duration = TimeSpan.FromSeconds(seconds) };
        Storyboard.SetTarget(a, el); Storyboard.SetTargetProperty(a, "Opacity");
        var sb = new Storyboard(); sb.Children.Add(a);
        if (done != null) sb.Completed += (_, _) => done();
        sb.Begin();
    }
}
