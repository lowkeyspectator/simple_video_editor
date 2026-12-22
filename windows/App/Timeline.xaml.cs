using System.ComponentModel;

namespace SimpleVideoEditor.Views;

/// <summary>Where the video is, and while choosing a clip, a strip of its pictures with yellow handles.</summary>
public sealed partial class Timeline : UserControl
{
    private readonly Editor editor = App.Editor;
    private readonly Rail line = new(trimming: false), handles = new(trimming: true);
    // The moment the strip is about. Without it, zooming would lose the place that is being looked at.
    private double? focus;
    private int samples;

    public Timeline()
    {
        InitializeComponent();
        Place.Children.Add(line);
        Strip.Children.Add(handles);
        AutomationProperties.SetName(handles, "Trim strip");
        Motion.Appear(Strip, y: 14);
        handles.OutOfView += time => { focus = time; Arrange(); };
        line.Hovering += time => Hovering?.Invoke(time);
        editor.PropertyChanged += Changed;
        editor.Head.PropertyChanged += (_, _) => Tell();
        Samples = 10;
        Measure();
    }

    /// <summary>The moment of the video under the pointer, or null once it has left the line.</summary>
    public event Action<double?>? Hovering;

    /// <summary>Where a moment is on the line, seen from another element.</summary>
    public double X(double time, UIElement from) => line.TransformToVisual(from).TransformPoint(new(line.At(time), 0)).X;

    /// <summary>How many pictures the strip has.</summary>
    public int Samples
    {
        set
        {
            if (samples == value) return;
            samples = value;
            Pictures.Children.Clear();
            Pictures.ColumnDefinitions.Clear();
            for (var i = 0; i < value; i++)
            {
                var picture = new Thumbnail();
                Grid.SetColumn(picture, i);
                Pictures.ColumnDefinitions.Add(new());
                Pictures.Children.Add(picture);
            }
            Arrange();
        }
    }

    private void Changed(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(Editor.Duration): Measure(); break;
            case nameof(Editor.Span): focus = editor.Head.Time; Arrange(); break;
            case nameof(Editor.Selection): Arrange(); break;
        }
    }

    private void Measure()
    {
        if (Look.Laying) return;
        line.Cover(0, editor.Duration);
        Whole.Text = Clock.Text(editor.Duration);
        // Room for the longest time it will show, so nothing around it moves while it counts.
        Elapsed.MinWidth = Whole.MinWidth = 0;
        Elapsed.MinWidth = (editor.Duration >= 3600 ? 78 : editor.Duration >= 600 ? 62 : 56) * Look.TextScale;
        Tell();
    }

    private int told = int.MinValue;

    /// <summary>Whole seconds while it plays, and hundredths for finding an exact picture.</summary>
    private void Tell()
    {
        if (Look.Laying) return;
        var time = editor.Head.Time;
        var number = editor.Head.Playing ? -(int)time - 1 : (int)Math.Round(time * 100);
        if (number == told) return;
        told = number;
        Elapsed.Text = number < 0 ? Clock.Text(-number - 1) : Clock.Exact(time);
    }

    /// <summary>When something here looks different, if the video goes on from this moment: another second in the text, or a step along the line.</summary>
    public double Next(double time) => Math.Min(Math.Min(Math.Floor(time) + 1, line.Next(time)), Strip.Visibility == Visibility.Visible ? handles.Next(time) : double.PositiveInfinity);

    private void Arrange()
    {
        var choosing = editor.Selection is not null && editor.Duration > 0;
        Zooms.Visibility = Look.When(choosing);
        if (choosing != (Strip.Visibility == Visibility.Visible))
        {
            Strip.Visibility = Look.When(choosing);
            focus = null;
        }
        if (editor.Selection is not { } s || editor.Open is not { } video || !choosing) return;

        var span = Math.Max(0.001, Math.Min(editor.Duration, editor.Span));
        var from = (focus ??= (s.Start + s.End) / 2) - span / 2;
        // As much of the clip as fits stays in view.
        from = s.Length <= span ? Math.Min(s.Start, Math.Max(from, s.End - span)) : Math.Min(s.End - span, Math.Max(from, s.Start));
        from = Math.Clamp(from, 0, Math.Max(0, editor.Duration - span));
        handles.Cover(from, span);
        var step = span / samples;
        for (var i = 0; i < samples; i++)
            ((Thumbnail)Pictures.Children[i]).Show(new(video.File, from + (i + 0.5) * step, 208, span < 12 ? 0 : Math.Min(step * 0.35, 1)), settle: true);
        In.IsEnabled = span > 1.01;
        Out.IsEnabled = span < Math.Min(120, editor.Duration) - 0.01;
    }

    private void Wider(object sender, RoutedEventArgs e) => editor.ZoomOut();
    private void Closer(object sender, RoutedEventArgs e) => editor.ZoomIn();
}
