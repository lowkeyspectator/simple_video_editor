namespace SimpleVideoEditor.Views;

/// <summary>One video of the library, as a picture to click. The hero is the big one at the top.</summary>
public sealed partial class VideoCard : Button
{
    private readonly Editor editor = App.Editor;
    private CancellationTokenSource? loading;
    private Video? video;
    private double? length;

    public bool Hero { get; }
    private Thickness Inset => new(Hero ? 32 : 14);
    private double Gap => Hero ? 8 : 2;
    // Short videos are usually clips already, so they open ready to trim.
    private bool Short => (length ?? 61) <= 60;
    private string Action => Short ? "Trim video" : "Watch video";

    public VideoCard() : this(false) { }

    public VideoCard(bool hero)
    {
        Hero = hero;
        InitializeComponent();
        Heading.Style = (Style)Application.Current.Resources[hero ? "TitleLargeTextBlockStyle" : "BodyStrongTextBlockStyle"];
        Details.Style = (Style)Application.Current.Resources[hero ? "BodyTextBlockStyle" : "CaptionTextBlockStyle"];
        if (hero) CornerRadius = new(12);
        Art.Big = hero;
        Heading.IsTextTrimmedChanged += (_, _) => Explain();
    }

    /// <summary>The picture, so it can fly to its new place when the video opens.</summary>
    public Thumbnail Picture => Art;
    public Video? Video => video;

    public async void Show(Video? next)
    {
        loading?.Cancel();
        if (next is null) { video = null; Art.Show(null); return; }
        if (next.File != video?.File) length = Catalogue.Length(next);
        video = next;
        Describe();
        var cancel = (loading = new()).Token;
        // Windows has just one picture of a video in the cloud, so it doesn't matter how long that is.
        if (next.Away) Draw();
        try
        {
            length = await Catalogue.LengthAsync(next, cancel);
            if (cancel.IsCancellationRequested) return;
            Describe();
            if (!next.Away) Draw();
        }
        catch (OperationCanceledException) { }

        void Draw()
        {
            var scale = XamlRoot?.RasterizationScale ?? 1;
            Art.Show(Look.Cover(next, next.Away ? 0 : length ?? 0, Hero ? (int)Math.Min(2560, 1600 * scale) : (int)(480 * scale)), away: next.Away);
        }
    }

    /// <summary>Also called when clips were added, because it shows how many come from this video.</summary>
    public void Describe()
    {
        if (video is null) return;
        Heading.Text = video.Name.Title;
        Details.Text = Look.About(video, length, editor.Used(video.File));
        PillIcon.Glyph = Short ? "\uE8C6" : Look.PlayGlyph;
        PillWords.Text = Action;
        Away.Visibility = Look.When(video.Away);
        AutomationProperties.SetName(this, $"{Action}, {Heading.Text}, {Details.Text.Replace("  ·", ",")}{(video.Away ? ", only in the cloud" : "")}");
        Explain();
    }

    /// <summary>A name that is there in full needs no second one floating over it.</summary>
    private void Explain()
    {
        var words = new[] { Heading.IsTextTrimmed ? Heading.Text : null, video?.Away == true ? "Only in the cloud. It is downloaded once you open it." : null }.OfType<string>();
        ToolTipService.SetToolTip(this, words.Any() ? string.Join('\n', words) : null);
    }

    private void Open(object sender, RoutedEventArgs e) => Open();

    private void Open()
    {
        if (video is null) return;
        App.Window.View.FlyFrom(this);
        editor.Show(Showing.Video(video.File), play: !Short);
    }

    private void Entered(object sender, PointerRoutedEventArgs e) => Hovered(true);
    private void Exited(object sender, PointerRoutedEventArgs e) => Hovered(false);

    private void Hovered(bool on)
    {
        if (!Hero) Art.Near = on;
        else Pill.Opacity = on ? 0.9 : 1;
    }

    private void Menu(object sender, object e)
    {
        var menu = (MenuFlyout)sender;
        menu.Items.Clear();
        if (video is not { } v) return;
        menu.Items.Add(Menus.Item(Action, Short ? "\uE8C6" : "\uE768", Open));
        menu.Items.Add(Menus.Item("Add whole video to highlights", "\uE710", () => _ = editor.AddWholeAsync(new[] { v.File })));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Menus.Item("Show in File Explorer", "\uE838", () => Native.ShowInExplorer(v.File)));
    }
}
