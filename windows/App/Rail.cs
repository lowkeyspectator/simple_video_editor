using System.ComponentModel;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Windows.Foundation;
using Ellipse = Microsoft.UI.Xaml.Shapes.Ellipse;
using Rectangle = Microsoft.UI.Xaml.Shapes.Rectangle;

namespace SimpleVideoEditor.Views;

/// <summary>
/// The line that shows where the video is. Over the trim strip it draws the yellow handles instead. Its shapes are
/// made once. After that they are only moved and stretched, so neither playing nor dragging causes any layout.
/// </summary>
public sealed partial class Rail : Grid
{
    /// <summary>How wide a handle is. There is this much room for them on both sides.</summary>
    public const double Grip = 16;

    private readonly Editor editor = App.Editor;
    private readonly bool trimming;
    private readonly Rectangle cursor, chosen, chosenBelow, before, after;
    private readonly Rectangle track = new() { Height = 4, RadiusX = 2, RadiusY = 2, VerticalAlignment = VerticalAlignment.Center };
    private readonly Rectangle past = new() { Height = 4, RadiusX = 2, RadiusY = 2, VerticalAlignment = VerticalAlignment.Center };
    private readonly RectangleGeometry pastClip = new();
    private readonly Ellipse knob = new() { Width = 14, Height = 14, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
    private readonly Grid marks = new() { IsHitTestVisible = false };
    private readonly TrimHandle start, end;
    private readonly SoundBand sound = new();
    private double origin, span = 1;

    public Rail() : this(false) { }

    public Rail(bool trimming)
    {
        this.trimming = trimming;
        Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0));
        (before, after) = (Bar("RailShadeBrush"), Bar("RailShadeBrush"));
        (chosen, chosenBelow) = (Bar("ActionBrush"), Bar("ActionBrush"));
        cursor = Bar("RailFillBrush");
        (start, end) = (new(this, true), new(this, false));
        if (trimming)
        {
            chosen.VerticalAlignment = VerticalAlignment.Top;
            chosenBelow.VerticalAlignment = VerticalAlignment.Bottom;
            chosen.Height = chosenBelow.Height = 3;
            // The sound is dimmed outside the clip, like the pictures.
            foreach (var part in (UIElement[])[sound, before, after, chosen, chosenBelow, cursor, start, end]) Children.Add(part);
            editor.Waveform.Changed += DrawSound;
        }
        else
        {
            Fill(track, "RailTrackBrush");
            Fill(past, "RailFillBrush");
            Fill(knob, "RailFillBrush");
            past.Clip = pastClip;
            knob.RenderTransform = new TranslateTransform();
            chosen.VerticalAlignment = VerticalAlignment.Center;
            chosen.Height = 6;
            foreach (var part in (UIElement[])[track, past, marks, chosen, knob]) Children.Add(part);
            IsTabStop = true;
            UseSystemFocusVisuals = true;
            FocusVisualMargin = new(-4, 2, -4, 2);
            AutomationProperties.SetName(this, "Position in video");
        }

        SizeChanged += (_, _) => Careful.Do(Arrange);
        PointerPressed += Pressed;
        PointerMoved += Moved;
        PointerReleased += Released;
        PointerCaptureLost += (_, _) => Cancel();
        PointerExited += (_, _) => { if (grabbed is null) Hovering?.Invoke(null); };
        editor.Head.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(Playhead.Time)) Position(); };
        editor.Dragged += Choose;
        editor.PropertyChanged += Changed;
    }

    // What the bars are stretched from. XAML rounds every size to whole dots, and this one has a whole number of them at
    // any scale. A width of 1 would be 2 dots at 150 %, and everything a third too wide.
    private const double Unit = 100;

    private static Rectangle Bar(string brush)
    {
        var bar = new Rectangle { Width = Unit, HorizontalAlignment = HorizontalAlignment.Left, RenderTransform = new CompositeTransform(), IsHitTestVisible = false };
        Fill(bar, brush);
        return bar;
    }

    // Looked up by name, so the colours follow the theme and high contrast.
    private static void Fill(Microsoft.UI.Xaml.Shapes.Shape shape, string brush) => shape.Style = (Style)Application.Current.Resources[brush.Replace("Brush", "Style")];

    /// <summary>A handle that zooming pushed out of the strip was grabbed: its part of the video should come into view.</summary>
    public event Action<double>? OutOfView;
    /// <summary>The moment under the pointer, or null once it has left.</summary>
    public event Action<double?>? Hovering;

    // MARK: Drawing

    /// <summary>Which part of the video the line covers.</summary>
    public void Cover(double from, double length)
    {
        origin = from;
        span = Math.Max(length, 0.001);
        Arrange();
        Listen();
    }

    private void Changed(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(Editor.Open)) Listen();
        if (e.PropertyName is nameof(Editor.Shots) or nameof(Editor.Moments) or nameof(Editor.ReelStarts)) Mark();
    }

    private double Inset => trimming ? Grip : 0;
    private double Room => Math.Max(1, ActualWidth - 2 * Inset);
    /// <summary>Where a moment is on the line.</summary>
    public double At(double time) => X(time);
    private double X(double time) => Inset + Math.Clamp((time - origin) / span, 0, 1) * Room;
    /// <summary>On a whole pixel, so edges stay sharp. Halves always go the same way, or a line that moves would jitter.</summary>
    private double Sharp(double x) => XamlRoot is { RasterizationScale: var k } ? Math.Round(x * k, MidpointRounding.AwayFromZero) / k : x;

    /// <summary>Lets a bar reach from here to there.</summary>
    private void Place(Rectangle bar, double from, double to)
    {
        var t = (CompositeTransform)bar.RenderTransform;
        t.TranslateX = from = Sharp(from);
        t.ScaleX = Math.Max(0, Sharp(to) - from) / Unit;
    }

    private void Arrange()
    {
        if (ActualWidth <= 0) return;
        Mark();
        Choose();
        Position();
        if (trimming) DrawSound();
    }

    /// <summary>Asks for the sound of what the strip shows. Nobody needs it before there is something to trim.</summary>
    private void Listen()
    {
        if (trimming) editor.Waveform.Show(editor.Selection is null ? null : editor.Open?.File, origin, span);
    }

    private void DrawSound()
    {
        sound.Visibility = Look.When(editor.Waveform.Any);
        if (!editor.Waveform.Any || ActualWidth <= 0) return;
        // The band is as wide as the pictures, so it begins a little before the first moment and ends a little after the last.
        var over = Grip / Room * span;
        var last = Grip + (editor.Duration - origin) / span * Room;
        sound.Paint(editor.Waveform.Bars(origin - over, span + 2 * over, ActualWidth).TakeWhile(b => b.X < last), ActualWidth);
    }

    /// <summary>When the line looks different, if the video goes on from this moment: a whole pixel further.</summary>
    public double Next(double time)
    {
        if (trimming && time >= origin + span) return double.PositiveInfinity;
        var step = span / Room / (XamlRoot?.RasterizationScale ?? 1);
        return origin + Math.Max(0, Math.Floor((time - origin) / step) + 1) * step;
    }

    private double drawn = double.NaN;

    private void Position()
    {
        if (Look.Laying) return;
        var time = editor.Head.Time;
        var x = trimming && (time < origin || time > origin + span) ? -Grip : Sharp(X(time));
        if (x == drawn) return;
        drawn = x;
        if (trimming)
        {
            cursor.Opacity = x < 0 ? 0 : 1;
            Place(cursor, x - 1, x + 1);
        }
        else
        {
            pastClip.Rect = new(0, 0, x, 4);
            ((TranslateTransform)knob.RenderTransform).X = x - 7;
        }
    }

    private void Choose()
    {
        var range = editor.Draft;
        chosen.Opacity = range is null ? 0 : 1;
        if (range is not { } s) return;
        double a = Sharp(X(s.Start)), b = Sharp(X(s.End));
        if (!trimming) { Place(chosen, a, Math.Max(a + 3, b)); return; }
        Place(chosen, a, b);
        Place(chosenBelow, a, b);
        Place(before, 0, a);
        Place(after, b, ActualWidth);
        // The handles sit outside the range, so even a very short one can be grabbed.
        start.X = a - Grip;
        end.X = b;
    }

    /// <summary>Parts of this video that are in the highlights already, joins between clips, and loud moments.</summary>
    private void Mark()
    {
        if (trimming || Look.Laying) return;
        marks.Children.Clear();
        if (editor.Showing is { Screen: Screen.Video, File: { } file })
        {
            foreach (var shot in editor.Shots)
                if (string.Equals(shot.Path, file, StringComparison.OrdinalIgnoreCase)) Add(X(shot.Start), Math.Max(3, X(shot.End) - X(shot.Start)), 6, "RailUsedBrush");
            foreach (var moment in editor.Moments)
            {
                var dot = new Ellipse { Width = 5, Height = 5, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, RenderTransform = new TranslateTransform { X = X(moment) - 2.5, Y = -10 } };
                Fill(dot, "ActionBrush");
                marks.Children.Add(dot);
            }
        }
        else foreach (var join in editor.ReelStarts.Skip(1)) Add(X(join) - 1, 2, 12, "RailFillBrush");

        void Add(double x, double width, double height, string brush)
        {
            var bar = Bar(brush);
            bar.Height = height;
            Place(bar, x, x + width);
            marks.Children.Add(bar);
        }
    }

    // MARK: Dragging

    private static readonly InputCursor arrow = InputSystemCursor.Create(InputSystemCursorShape.Arrow), sideways = InputSystemCursor.Create(InputSystemCursorShape.SizeWestEast);
    private Grid? grabbed;              // a handle, or this for the line itself
    private double down;
    private Selection? initial;
    private long last;

    private void Pressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(this);
        if (editor.Duration <= 0 || point.Properties.IsXButton1Pressed || point.Properties.IsXButton2Pressed || point.Properties.IsRightButtonPressed || !CapturePointer(e.Pointer)) return;
        e.Handled = true;
        down = point.Position.X;
        initial = editor.Selection;
        grabbed = this;
        last = 0;
        if (trimming)
        {
            editor.Pause();
            var reach = e.Pointer.PointerDeviceType == PointerDeviceType.Touch ? 26 : 13;
            double a = Math.Abs(down - start.X - Grip / 2), b = Math.Abs(down - end.X - Grip / 2);
            if (Math.Min(a, b) <= reach && initial is { } s)
            {
                grabbed = a <= b ? start : end;
                // When zooming in left that end outside, its pictures are brought under the handle first.
                if (grabbed == start && s.Start < origin) OutOfView?.Invoke(s.Start);
                else if (grabbed == end && s.End > origin + span) OutOfView?.Invoke(s.End);
            }
        }
        Update(down, final: false);
    }

    private void Moved(object sender, PointerRoutedEventArgs e)
    {
        var x = e.GetCurrentPoint(this).Position.X;
        Hovering?.Invoke(Time(x));
        if (grabbed is null)
        {
            var near = trimming && Math.Min(Math.Abs(x - start.X - Grip / 2), Math.Abs(x - end.X - Grip / 2)) <= 13;
            ProtectedCursor = near ? sideways : arrow;
            return;
        }
        e.Handled = true;
        Update(x, final: false);
    }

    private void Released(object sender, PointerRoutedEventArgs e)
    {
        if (grabbed is null) return;
        e.Handled = true;
        Update(e.GetCurrentPoint(this).Position.X, final: true);
        var handle = grabbed is TrimHandle;
        grabbed = null;
        ReleasePointerCapture(e.Pointer);
        if (handle && editor.Draft is { } s) editor.Select(s.Start, s.End);
    }

    /// <summary>Something else took the pointer: the handles go back where they were.</summary>
    private void Cancel()
    {
        if (grabbed is TrimHandle) editor.CancelPreview();
        grabbed = null;
    }

    private double Time(double x) => origin + Math.Clamp((x - Inset) / Room, 0, 1) * span;

    private void Update(double x, bool final)
    {
        var time = Time(x);
        if (grabbed is TrimHandle && initial is { } s)
        {
            // Moves with the pointer instead of jumping to it.
            var by = (x - down) / Room * span;
            if (grabbed == start) editor.Preview(Math.Min(s.Start + by, s.End - 0.1), s.End);
            else editor.Preview(s.Start, Math.Max(s.End + by, s.Start + 0.1));
            if (editor.Draft is { } draft) time = grabbed == start ? draft.Start : draft.End;
        }
        // The pointer reports faster than a video can follow. Letting go always asks for the exact picture.
        var now = Environment.TickCount64;
        if (!final && now - last < 33) return;
        last = now;
        editor.Scrub(time, final || trimming ? 0 : Math.Min(2, span / Room * 2));
    }

    /// <summary>Moves one end of the range with the keyboard or Narrator, and shows the picture there.</summary>
    internal void Nudge(TrimHandle handle, double seconds, bool exact = false)
    {
        if (editor.Selection is not { } s) return;
        editor.Pause();
        if (handle == start) editor.Select(Math.Min(exact ? seconds : s.Start + seconds, s.End - 0.1), s.End);
        else editor.Select(s.Start, Math.Max(exact ? seconds : s.End + seconds, s.Start + 0.1));
        if (editor.Selection is { } now) editor.Scrub(handle == start ? now.Start : now.End, 0);
    }

    /// <summary>The length of one picture of the open video.</summary>
    internal double Frame => 1 / (editor.Open?.Frames.Rate ?? 30);

    // MARK: For Narrator

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed partial class Peer(Rail owner) : FrameworkElementAutomationPeer(owner), IRangeValueProvider, IValueProvider
    {
        private readonly Editor editor = App.Editor;
        protected override AutomationControlType GetAutomationControlTypeCore() => owner.trimming ? AutomationControlType.Group : AutomationControlType.Slider;
        protected override string GetClassNameCore() => nameof(Rail);
        protected override object GetPatternCore(PatternInterface pattern) =>
            !owner.trimming && pattern is PatternInterface.RangeValue or PatternInterface.Value ? this : base.GetPatternCore(pattern);

        public bool IsReadOnly => false;
        public double Minimum => 0;
        public double Maximum => editor.Duration;
        public double SmallChange => editor.Jump;
        public double LargeChange => 5;
        double IRangeValueProvider.Value => editor.Head.Time;
        string IValueProvider.Value => $"{Clock.Text(editor.Head.Time)} of {Clock.Text(editor.Duration)}";
        public void SetValue(double value) => editor.Scrub(value, 0);
        public void SetValue(string value) { if (double.TryParse(value, out var seconds)) editor.Scrub(seconds, 0); }
    }
}
