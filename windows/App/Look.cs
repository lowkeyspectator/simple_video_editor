using Microsoft.UI.Xaml.Automation.Peers;
using Windows.UI.ViewManagement;

namespace SimpleVideoEditor.Views;

/// <summary>Turns values into what is shown. The XAML files call these.</summary>
public static class Look
{
    public static Visibility When(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;
    public static Visibility Unless(bool hidden) => hidden ? Visibility.Collapsed : Visibility.Visible;
    public static bool Not(bool value) => !value;

    public const string PlayGlyph = "\uF5B0", PauseGlyph = "\uF8AE";
    public static string PlayIcon(bool playing) => playing ? PauseGlyph : PlayGlyph;
    public static string PlayName(bool playing) => playing ? "Pause" : "Play";
    public static string PlayTip(bool playing) => playing ? "Pause (Space)" : "Play (Space)";
    public static string Rate(double rate) => $"{Clock.Number(rate)}×";
    public static string Percent(double part) => part.ToString("P0", System.Globalization.CultureInfo.CurrentCulture);
    public static string Seconds(double seconds) => $"{Clock.Number(seconds)} {(seconds == 1 ? "second" : "seconds")}";
    public static string Clips(int count) => count == 1 ? "1 clip" : $"{count} clips";

    /// <summary>A picture that stands for the whole video. Many begin with a black screen, so not the very first one.</summary>
    public static PictureRequest Cover(Video video, double length, int width) => new(video.File, Math.Min(length * 0.12, 30), width, 3, video.Modified);

    /// <summary>When it was recorded or what part it is, how long it takes, and how much of it is used already.</summary>
    public static string About(Video video, double? length, int used)
    {
        var parts = new List<string> { video.Name.ClipLabel ?? video.Modified.ToLocalTime().ToString("d MMMM yyyy", System.Globalization.CultureInfo.CurrentCulture) };
        if (length is { } seconds) parts.Add(Clock.Text(seconds));
        if (used > 0) parts.Add($"{used} added");
        return string.Join("  ·  ", parts);
    }

    /// <summary>What the person has chosen in Windows.</summary>
    public static readonly UISettings Desktop = new();
    /// <summary>How much bigger than usual text is.</summary>
    public static double TextScale => Desktop.TextScaleFactor;

    private static readonly AccessibilitySettings access = new();
    public static bool HighContrast => access.HighContrast;

    /// <summary>A ring that has stopped is still there, only see-through, and would be drawn again and again over a video.</summary>
    public static void Spin(ProgressRing ring, bool on)
    {
        ring.IsActive = on;
        ring.Visibility = When(on);
    }

    /// <summary>The highlights are being laid out, often only again after a change. What shows where they are waits for that, or it would flicker.</summary>
    public static bool Laying => App.Editor is { Showing.Screen: Screen.Reel, Duration: 0 };

    /// <summary>Whether it, or something in it, has the keyboard.</summary>
    public static bool HasFocus(UIElement area)
    {
        if (area.XamlRoot is null) return false;
        for (var at = FocusManager.GetFocusedElement(area.XamlRoot) as DependencyObject; at is not null; at = VisualTreeHelper.GetParent(at)) if (at == area) return true;
        return false;
    }

    /// <summary>Tells Narrator something that is only visible for a moment.</summary>
    public static void Announce(FrameworkElement from, string text) =>
        (FrameworkElementAutomationPeer.FromElement(from) ?? FrameworkElementAutomationPeer.CreatePeerForElement(from))?.RaiseNotificationEvent(
            AutomationNotificationKind.ActionCompleted, AutomationNotificationProcessing.ImportantMostRecent, text, "message");
}
