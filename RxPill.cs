using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;

namespace MoveIt;

// Receiving screen: when the transfer completes, a small pill ("Received 3 files") slides in from the top while the green dust rises (ParticleFlow.Rise).
public sealed partial class MainWindow
{
    void ShowRxPill(string text)
    {
        try
        {
            RxPillText.Text = text; RxPill.Visibility = Visibility.Visible;
            var v = ElementCompositionPreview.GetElementVisual(RxPill); var c = v.Compositor;
            v.Opacity = 0;
            var fade = c.CreateScalarKeyFrameAnimation(); fade.InsertKeyFrame(1f, 1f); fade.Duration = TimeSpan.FromMilliseconds(300); fade.DelayTime = TimeSpan.FromMilliseconds(350);
            v.StartAnimation("Opacity", fade);
            Fx.Rise(RxPill, -16, 320, 350);
            RxPill.Opacity = 1;
        }
        catch { RxPill.Opacity = 1; }
    }

    void HideRxPill()
    {
        try { var v = ElementCompositionPreview.GetElementVisual(RxPill); v.StopAnimation("Translation"); v.StopAnimation("Opacity"); v.Opacity = 1; } catch { }
        RxPill.Opacity = 0; RxPill.Visibility = Visibility.Collapsed;
    }
}
