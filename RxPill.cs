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
            v.Opacity = 0; v.Offset = new Vector3(0, -70, 0);
            var slide = c.CreateSpringVector3Animation(); slide.FinalValue = Vector3.Zero; slide.DampingRatio = 0.6f; slide.Period = TimeSpan.FromMilliseconds(55); slide.DelayTime = TimeSpan.FromMilliseconds(450);
            var fade = c.CreateScalarKeyFrameAnimation(); fade.InsertKeyFrame(1f, 1f); fade.Duration = TimeSpan.FromMilliseconds(260); fade.DelayTime = TimeSpan.FromMilliseconds(450);
            v.StartAnimation("Offset", slide); v.StartAnimation("Opacity", fade);
            RxPill.Opacity = 1;
        }
        catch { RxPill.Opacity = 1; }
    }

    void HideRxPill()
    {
        try { var v = ElementCompositionPreview.GetElementVisual(RxPill); v.StopAnimation("Offset"); v.StopAnimation("Opacity"); v.Offset = Vector3.Zero; v.Opacity = 1; } catch { }
        RxPill.Opacity = 0; RxPill.Visibility = Visibility.Collapsed;
    }
}
