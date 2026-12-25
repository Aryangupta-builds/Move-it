using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MoveIt;

// Tools (Clean junk, Storage manager, Organize a folder, Send files to a phone) open as a normal page INSIDE the app, not as a pop-up box.
// ShowToolPage() puts the tool's panel on ToolPage and waits until the user presses Close or Back; then it returns to the page the user came from.
public sealed partial class MainWindow
{
    TaskCompletionSource? toolTcs;
    Action? toolOnClose;
    Grid? toolReturn;

    async Task ShowToolPage(string title, FrameworkElement content, Action? opened = null, Action? onClose = null)
    {
        toolTcs = new TaskCompletionSource(); toolOnClose = onClose;
        if (current != ToolPage) toolReturn = current;
        ToolBody.MaxWidth = 1000; ToolTitle.Text = title; ToolHost.Content = content;
        ShowPage(ToolPage);
        FitBody(ToolScroll, ToolBody);   // the last page may have left a different width
        try { opened?.Invoke(); } catch { }
        await toolTcs.Task;
    }

    // makes a tool page block as tall as the visible area, so its content can sit in the middle (follows window resizing)
    void FillToolHeight(FrameworkElement e)
    {
        void Fit() => e.MinHeight = Math.Max(0, ToolScroll.ActualHeight - 110);   // 110 = page title and margins
        SizeChangedEventHandler resized = (_, _) => Fit();
        e.Loaded += (_, _) => { Fit(); ToolScroll.SizeChanged -= resized; ToolScroll.SizeChanged += resized; };
        e.Unloaded += (_, _) => ToolScroll.SizeChanged -= resized;
    }

    // a tool page that fills the window exactly and never scrolls as a whole (16:9 and every other window size): only lists INSIDE it scroll.
    // In a small window (shorter than 300) it stops shrinking and the page scrolls again so nothing is cut off.
    Grid FixedToolPage(Grid g, double reserve = 96, double maxWidth = 1400)
    {
        ToolBody.MaxWidth = maxWidth; FitBody(ToolScroll, ToolBody);
        void Fit() { double h = ToolScroll.ActualHeight; g.Height = h > 0 ? Math.Max(300, h - reserve) : double.NaN; }
        SizeChangedEventHandler resized = (_, _) => Fit();
        g.Loaded += (_, _) => { Fit(); ToolScroll.SizeChanged -= resized; ToolScroll.SizeChanged += resized; };
        g.Unloaded += (_, _) => ToolScroll.SizeChanged -= resized;
        Fit(); return g;
    }

    // two columns that fill the window (16:9 laptop and every other size): only lists INSIDE the columns scroll, never the whole page.
    // Narrow or short window: one column, the page scrolls again so nothing is cut off. left / right should put their own scrolling list in a star row.
    Grid TwoColPage(FrameworkElement left, FrameworkElement right, double leftStar = 1, double rightStar = 1, double reserve = 96, double maxWidth = 1400, double minHeight = 560)
    {
        ToolBody.MaxWidth = maxWidth; FitBody(ToolScroll, ToolBody);
        var wrap = new Grid { ColumnSpacing = 24, RowSpacing = 16, Padding = new Thickness(0, 6, 0, 0) };
        wrap.Children.Add(left); wrap.Children.Add(right);
        bool? narrow = null;
        void Arrange()
        {
            double w = Math.Max(320, ToolScroll.ActualWidth - 48), h = ToolScroll.ActualHeight;
            bool nw = w < 860 || h < minHeight;   // minHeight: pages with short columns (Apps & Updates, Folder Sync) keep two columns on a 1366 x 768 screen
            wrap.Height = nw || h <= 0 ? double.NaN : h - reserve;
            if (narrow == nw) return;
            narrow = nw;
            wrap.ColumnDefinitions.Clear(); wrap.RowDefinitions.Clear();
            if (nw)
            {
                wrap.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                wrap.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); wrap.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetRow(left, 0); Grid.SetColumn(left, 0); Grid.SetRow(right, 1); Grid.SetColumn(right, 0);
            }
            else
            {
                wrap.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(leftStar, GridUnitType.Star) });
                wrap.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(rightStar, GridUnitType.Star) });
                Grid.SetRow(left, 0); Grid.SetColumn(left, 0); Grid.SetRow(right, 0); Grid.SetColumn(right, 1);
            }
        }
        SizeChangedEventHandler resized = (_, _) => Arrange();
        wrap.Loaded += (_, _) => { ToolScroll.SizeChanged -= resized; ToolScroll.SizeChanged += resized; Arrange(); };
        wrap.Unloaded += (_, _) => ToolScroll.SizeChanged -= resized;
        Arrange();
        return wrap;
    }

    // a soft rounded panel (the same grey tone the other tool pages already use)
    static Border SoftCard(FrameworkElement c, double pad = 16) => new() { Padding = new Thickness(pad), CornerRadius = new CornerRadius(16), Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(22, 128, 128, 128)), Child = c };

    void CloseToolPage()
    {
        var t = toolTcs; toolTcs = null;
        try { toolOnClose?.Invoke(); } catch { }
        toolOnClose = null; toolPaste = null; ToolHost.Content = null;
        ShowPage(toolReturn ?? SettingsPage); toolReturn = null;
        t?.TrySetResult();
    }

    // immersive transfer view for a tool page: the particle stage fills the whole window behind the page text (no box). on=false removes it.
    void ToolStageShow(ParticleFlow? flow, bool on)
    {
        if (on && flow != null) { if (flow.Parent is Border old && old != ToolStage) old.Child = null; ToolStage.Child = flow; ToolStage.Visibility = Visibility.Visible; ToolBody.RequestedTheme = ElementTheme.Dark; }
        else { ToolStage.Child = null; ToolStage.Visibility = Visibility.Collapsed; ToolBody.RequestedTheme = ElementTheme.Default; }
        ToolBody.Spacing = on && flow != null ? 24 : 14;   // live transfer page: 24 between title, orb block and what follows (the normal tool pages keep 14)
        UpdateHeaderStage();
    }

    // ONE centre column for a live transfer page: the icon (orb) of the particle stage is kept exactly in the middle of an empty spacer element of the page's own layout.
    // Without this the orb sat in the middle of the WINDOW while the line and the status text sat under the spacer, so the line crossed the orb.
    // stageHost = the element the ParticleFlow fills (same size), spacer = the empty box above the progress line.
    static void AnchorOrb(ParticleFlow flow, FrameworkElement stageHost, FrameworkElement spacer)
    {
        void Place()
        {
            try
            {
                if (spacer.Visibility != Visibility.Visible || stageHost.ActualHeight < 10 || spacer.ActualHeight < 10) return;
                double y = spacer.TransformToVisual(stageHost).TransformPoint(new Windows.Foundation.Point(0, 0)).Y + spacer.ActualHeight / 2;
                flow.CenterPx = y;
            }
            catch { }
        }
        spacer.LayoutUpdated += (_, _) => Place();   // runs after every layout pass; Place() does nothing when the value did not change
        stageHost.SizeChanged += (_, _) => Place();
    }

    // shared building blocks for tool pages: a small heading and two columns (no box around the page)
    static TextBlock ToolHead(string t) => new() { Text = t, Style = (Style)Application.Current.Resources["MiHeading"], FontSize = 18, Margin = new Thickness(0, 4, 0, 0) };
    static Grid ToolCols(FrameworkElement left, FrameworkElement right, double gap = 48, double minWidth = 640)
    {
        var g = new Grid { ColumnSpacing = gap, MinWidth = minWidth };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(left, 0); Grid.SetColumn(right, 1); g.Children.Add(left); g.Children.Add(right);
        return g;
    }
    static void ToolStyle(Button b, bool accent = false) => b.Style = (Style)Application.Current.Resources[accent ? "MiPrimaryButton" : "MiButton"];
}
