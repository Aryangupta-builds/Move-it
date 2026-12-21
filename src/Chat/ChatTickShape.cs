using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

namespace MoveIt;

/// Delivery ticks of a sent message, drawn as vectors (Phase 2a). The same shape and colours are drawn by TickMarks.kt on Android.
///   "sent"      one tick
///   "delivered" two overlapping ticks
///   "read"      two overlapping ticks in the read colour (Move It does not send read receipts yet, so nothing sets this state today)
/// The colours follow the sent bubble: soft grey for sent / delivered, sky blue for read, a little darker on the pale light-theme bubble.
static class ChatTickShape
{
    static readonly Windows.UI.Color IdleDark = Windows.UI.Color.FromArgb(0xFF, 0x9F, 0xA1, 0xA1);
    static readonly Windows.UI.Color IdleLight = Windows.UI.Color.FromArgb(0xFF, 0x66, 0x77, 0x81);
    static readonly Windows.UI.Color ReadDark = Windows.UI.Color.FromArgb(0xFF, 0x53, 0xBD, 0xEB);
    static readonly Windows.UI.Color ReadLight = Windows.UI.Color.FromArgb(0xFF, 0x02, 0x70, 0xA3);

    public static FrameworkElement Make(string state, bool dark = true)
    {
        var brush = new SolidColorBrush(state == "read" ? (dark ? ReadDark : ReadLight) : (dark ? IdleDark : IdleLight));
        var box = new Canvas { Width = 16, Height = 11, VerticalAlignment = VerticalAlignment.Center };
        void Check(double dx) => box.Children.Add(new Polyline
        {
            Stroke = brush, StrokeThickness = 1.5, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
            Points = new PointCollection { new Point(1 + dx, 6), new Point(4 + dx, 9), new Point(9.2 + dx, 2.2) }
        });
        if (state != "sent") Check(0);   // the second check mark (right) overlaps the first one by 4.6 units
        Check(4.4);
        AutomationProperties.SetName(box, state == "read" ? "Read" : state == "delivered" ? "Delivered" : "Sent");
        return box;
    }
}
