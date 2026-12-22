using System.Numerics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Hosting;
using Windows.UI.ViewManagement;

namespace SimpleVideoEditor.Views;

/// <summary>Movement that explains what happened, unless the person switched it off in Windows.</summary>
public static class Motion
{
    private static readonly UISettings windows = new();
    private static readonly List<Action> set = [];

    public static bool On => windows.AnimationsEnabled;

    static Motion()
    {
        var queue = DispatcherQueue.GetForCurrentThread();
        windows.AnimationsEnabledChanged += (_, _) => queue.TryEnqueue(() => set.ForEach(s => s()));
    }

    /// <summary>Does something now, and again whenever animations are switched on or off. For parts that stay around.</summary>
    private static void Keep(Action apply)
    {
        set.Add(apply);
        apply();
    }

    /// <summary>Fades an element in and out, while it moves or grows a little, whenever its Visibility changes.</summary>
    public static void Appear(UIElement element, float x = 0, float y = 0, float scale = 1, double seconds = 0.25) => Keep(() =>
    {
        if (!On)
        {
            ElementCompositionPreview.SetImplicitShowAnimation(element, null);
            ElementCompositionPreview.SetImplicitHideAnimation(element, null);
            return;
        }
        ElementCompositionPreview.SetIsTranslationEnabled(element, true);
        ElementCompositionPreview.SetImplicitShowAnimation(element, Group(true));
        ElementCompositionPreview.SetImplicitHideAnimation(element, Group(false));

        Microsoft.UI.Composition.ICompositionAnimationBase Group(bool show)
        {
            var c = CompositionTarget.GetCompositorForCurrentThread();
            var ease = show ? c.CreateCubicBezierEasingFunction(new(0.1f, 0.9f), new(0.2f, 1)) : c.CreateCubicBezierEasingFunction(new(0.7f, 0), new(1, 0.5f));
            var time = TimeSpan.FromSeconds(show ? seconds : seconds * 0.6);
            var group = c.CreateAnimationGroup();
            var fade = c.CreateScalarKeyFrameAnimation();
            fade.Target = "Opacity";
            fade.InsertKeyFrame(0, show ? 0 : 1);
            fade.InsertKeyFrame(1, show ? 1 : 0);
            fade.Duration = time;
            group.Add(fade);
            if (x != 0 || y != 0)
            {
                Vector3 rest = element.Translation, away = rest + new Vector3(x, y, 0);
                var move = c.CreateVector3KeyFrameAnimation();
                move.Target = "Translation";
                move.InsertKeyFrame(0, show ? away : rest);
                move.InsertKeyFrame(1, show ? rest : away, ease);
                move.Duration = time;
                group.Add(move);
            }
            if (scale != 1)
            {
                var size = c.CreateVector3KeyFrameAnimation();
                size.Target = "Scale";
                size.InsertKeyFrame(0, show ? new Vector3(scale, scale, 1) : Vector3.One);
                size.InsertKeyFrame(1, show ? Vector3.One : new Vector3(scale, scale, 1), ease);
                size.Duration = time;
                group.Add(size);
            }
            return group;
        }
    });

    /// <summary>Changes of an element's Opacity take a moment instead of happening at once.</summary>
    public static void Fade(UIElement element, double seconds) =>
        Keep(() => element.OpacityTransition = On ? new ScalarTransition { Duration = TimeSpan.FromSeconds(seconds) } : null);

    /// <summary>Likewise for changes of its Scale.</summary>
    public static void Grow(UIElement element, double seconds) =>
        element.ScaleTransition = On ? new Vector3Transition { Duration = TimeSpan.FromSeconds(seconds) } : null;

    /// <summary>A short hop, to show where something went.</summary>
    public static void Bounce(UIElement element)
    {
        if (!On) return;
        var visual = ElementCompositionPreview.GetElementVisual(element);
        visual.CenterPoint = new(element.ActualSize / 2, 0);
        var hop = visual.Compositor.CreateVector3KeyFrameAnimation();
        hop.InsertKeyFrame(0.35f, new(1.3f, 1.3f, 1));
        hop.InsertKeyFrame(0.7f, new(0.94f, 0.94f, 1));
        hop.InsertKeyFrame(1, Vector3.One);
        hop.Duration = TimeSpan.FromSeconds(0.45);
        visual.StartAnimation("Scale", hop);
    }
}
