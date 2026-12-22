using System.ComponentModel;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace SimpleVideoEditor.Views;

/// <summary>The controls below the picture: moving through the video, and choosing what to keep.</summary>
public sealed partial class Dock : UserControl
{
    private readonly Editor editor = App.Editor;

    public Dock()
    {
        InitializeComponent();
        Motion.Appear(Peek, seconds: 0.12);
        // There the colour changes with the button's.
        if (Look.HighContrast) Length.ClearValue(TextBlock.ForegroundProperty);
        Line.Hovering += Show;
        editor.PropertyChanged += Changed;
        editor.Dragged += Measure;
        editor.Head.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(Playhead.Playing)) Update(); else Count(); };
        Update();
    }

    public FlyoutBase[] Flyouts => [Speed.Flyout, AddLength.Flyout];

    /// <summary>The list of clips is open. It has its own export button, so this one stays away.</summary>
    public bool Listed
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            Update();
        }
    }

    private void Changed(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(Editor.Selection) or nameof(Editor.Showing) or nameof(Editor.Rate) or nameof(Editor.Quick)
            or nameof(Editor.Moments) or nameof(Editor.FindingMoments) or nameof(Editor.Duration) or nameof(Editor.Shots)) Update();
    }

    private void Update()
    {
        // Doesn't wait for the highlights to be laid out, or there would be two of it for a moment.
        Export.Visibility = Look.When(editor.Showing.Screen == Screen.Reel && !Listed);
        if (Look.Laying) return;
        var playing = editor.Head.Playing;
        PlayIcon.Glyph = Look.PlayIcon(playing);
        AutomationProperties.SetName(Play, Look.PlayName(playing));
        ToolTipService.SetToolTip(Play, Look.PlayTip(playing));

        var choosing = editor.Selection is not null;
        var reel = editor.Showing.Screen == Screen.Reel;
        Watching.Visibility = Look.Unless(choosing);
        Trimming.Visibility = Look.When(choosing);

        SpeedWords.Text = Look.Rate(editor.Rate);
        AutomationProperties.SetName(Speed, $"Playback speed, {Clock.Number(editor.Rate)} times");
        Find.Visibility = Start.Visibility = Adding.Visibility = Look.Unless(reel);
        var finding = editor.FindingMoments;
        Find.IsEnabled = !finding;
        FindIcon.Visibility = Look.Unless(finding);
        Look.Spin(Finding, finding);
        FindWords.Text = finding ? "Listening…" : editor.Moments.Count == 0 ? "Find moments" : "Next";
        FindWords.Visibility = Look.Unless(brief);
        AutomationProperties.SetName(Find, finding ? "Listening for loud moments" : "Next loud moment");

        Next.Visibility = Look.When(editor.IsLibraryVideo && editor.Moments.Count > 0);
        NextWords.Visibility = Look.Unless(brief);
        Finish.Content = editor.Editing is null ? "Add clip" : "Done";
        ToolTipService.SetToolTip(Finish, editor.Editing is null ? "Add to highlights (Enter)" : "Finish editing (Esc)");
        counted = -1;
        Count();
        Measure();
    }

    private int counted = -1, measured = -1;

    /// <summary>Near the beginning there are not that many seconds to add yet.</summary>
    private void Count()
    {
        var seconds = (int)Math.Min(editor.Quick, editor.Head.Time);
        if (seconds == counted) return;
        counted = seconds;
        Add.IsEnabled = AddLength.IsEnabled = seconds > 0;
        var last = seconds == 0 ? Clock.Number(editor.Quick) : seconds.ToString();
        var words = last == "1" ? "Add last second" : $"Add last {last} seconds";
        AddWords.Text = tight ? $"Last {last} s" : words;
        AutomationProperties.SetName(Add, words);
    }

    private void Measure()
    {
        if (editor.Draft is not { } range) return;
        // How long it takes to watch: at half the speed, four seconds of the video are eight.
        var tenths = (int)Math.Round(range.Length / (editor.Editing?.Pace ?? 1) * 10);
        if (tenths == measured) return;
        measured = tenths;
        Length.Text = $"{tenths / 10.0:0.0} s";
        AutomationProperties.SetName(Preview, $"Preview, {Length.Text}");
    }

    /// <summary>When something here looks different, if the video goes on from this moment.</summary>
    public double NextChange(double time) => Line.Next(time);

    // MARK: Size

    private bool brief, tight;

    /// <summary>With little room, the line moves above the buttons. With even less, some buttons get by with fewer words.</summary>
    public void Fit(double width)
    {
        bool narrow = width < 1000, compact = width < 640, tiny = width < 480;
        Grid.SetRow(Line, narrow ? 0 : 1);
        Grid.SetColumn(Line, narrow ? 0 : 1);
        Grid.SetColumnSpan(Line, narrow ? 3 : 1);
        Panel.RowSpacing = narrow ? 6 : 0;
        Panel.Padding = narrow ? new(14, 10, 12, 10) : new(12);
        Line.Samples = compact ? 7 : 10;
        if ((brief, tight) == (compact, tiny)) return;
        (brief, tight) = (compact, tiny);
        StartWords.Text = tight ? "Start" : "Start here";
        Update();
    }

    // MARK: Looking ahead

    private void Show(double? time)
    {
        Peek.Visibility = Look.When(time is not null && editor.Duration > 0);
        if (time is not { } t || editor.Duration <= 0) return;
        PeekWords.Text = Clock.Text(t);
        if (editor.Open is { } video)
        {
            Peek.Height = 104;
            Peek.Margin = new(0, -116, 0, 0);
            Peek.Width = Math.Clamp(102.0 * video.Width / Math.Max(1, video.Height), 58, 240) + 2;
            PeekArt.Visibility = Visibility.Visible;
            // Any picture from about this moment will do, as long as it is quick.
            var step = Math.Max(1, editor.Duration / 200);
            PeekArt.Show(new(video.File, Math.Floor(t / step) * step, 240, step));
        }
        else
        {
            // The highlights come from many files, so there is only the time.
            PeekArt.Visibility = Visibility.Collapsed;
            Peek.Height = 34;
            Peek.Margin = new(0, -46, 0, 0);
            Peek.Width = 72;
        }
        PeekPlace.X = Math.Clamp(Line.X(t, this) - Peek.Width / 2, 0, Math.Max(0, ActualWidth - Peek.Width));
    }

    // MARK: Buttons

    private void Plays(object sender, RoutedEventArgs e) => editor.TogglePlay();
    private void Finds(object sender, RoutedEventArgs e) => editor.Moment(1);
    private void Starts(object sender, RoutedEventArgs e) => editor.MarkStart();
    private void Adds(object sender, RoutedEventArgs e) => editor.Grab();
    private void Exports(object sender, RoutedEventArgs e) => _ = editor.StartExportAsync();
    private void Previews(object sender, RoutedEventArgs e) => editor.PlaySelection();

    private void Finishes(object sender, RoutedEventArgs e)
    {
        if (editor.Editing is null) editor.AddSelection(); else editor.Close();
    }

    private void Speeds(object sender, object e) => Menus.AddSpeeds(Menus.Opening(sender, "Speed"));

    private void Lengths(object sender, object e)
    {
        var items = Menus.Opening(sender, "Quick add length");
        foreach (var item in Menus.Choices("Quick add length", Editor.QuickLengths, editor.Quick, v => $"Last {Look.Seconds(v)}", v => editor.Quick = v)) items.Add(item);
    }
}
