using System.Diagnostics;
using Microsoft.Windows.Storage.Pickers;
using Windows.System;
using Rectangle = Microsoft.UI.Xaml.Shapes.Rectangle;

namespace SimpleVideoEditor.Views;

/// <summary>From choosing a quality to the finished video.</summary>
public sealed partial class ExportDialog : ContentDialog
{
    private readonly Editor editor = App.Editor;
    private readonly MainWindow window;
    private ExportChoice? choice;
    private bool filling;

    public ExportDialog(MainWindow window)
    {
        this.window = window;
        InitializeComponent();
        Loaded += (_, _) => Fit();
        SizeChanged += (_, _) => Careful.Do(Fit);
        each.Tick += (_, _) => Careful.Do(Tell);
        Read();     // now already, so the advice is there from the first moment of the export
    }

    /// <summary>A narrow window gets a narrower dialog. Where it is low, the words need the room more than the ring does.</summary>
    private void Fit()
    {
        var space = XamlRoot?.Size ?? new(620, 860);
        var ring = space.Height < 260 + 280 * Look.TextScale ? 96 : 136;
        if (Ring.Width != ring)
        {
            Ring.Width = Ring.Height = ring;
            Percent.Style = (Style)Application.Current.Resources[ring < 100 ? "SubtitleTextBlockStyle" : "TitleTextBlockStyle"];
        }
        var room = Math.Clamp(space.Width - 96, 280, 524);
        if (Body.Width == room) return;
        Body.Width = room;
        Arrange();
        Spread();
    }

    public void Show(ExportStage stage)
    {
        Options.Visibility = Look.When(stage is ExportStage.Options);
        Running.Visibility = Look.When(stage is ExportStage.Running);
        Done.Visibility = Look.When(stage is ExportStage.Done);
        PrimaryButtonText = stage is ExportStage.Options ? "Export…" : "";
        CloseButtonText = stage is ExportStage.Done ? "Done" : "Cancel";
        DefaultButton = stage switch { ExportStage.Options => ContentDialogButton.Primary, ExportStage.Done => ContentDialogButton.Close, _ => ContentDialogButton.None };
        switch (stage)
        {
            case ExportStage.Options o:
                Title = "Export highlights";
                choice = o.Choice;
                Offer();
                break;
            case ExportStage.Running r:
                Title = "Exporting highlights";
                Move();
                Follow(r);
                break;
            case ExportStage.Done d:
                Title = "Your highlights are ready";
                Result.Text = $"{Path.GetFileName(d.File)}  ·  {FileSize.Text(d.Bytes)}{(d.Note is null ? "" : $"\n{d.Note}")}";
                Look.Announce(this, d.Note is null ? "Your highlights are ready" : $"Your highlights are ready. {d.Note}");
                Motion.Bounce(Check);
                break;
        }
    }

    // MARK: While it runs

    private readonly DispatcherTimer each = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Stopwatch since = new();
    private readonly Pace pace = new();
    private Usage? usage;
    private bool reading;
    private Advice? advice;
    private string? explained;

    /// <summary>The export got a little further.</summary>
    public void Move()
    {
        Ring.Value = editor.Progress;
        Percent.Text = Look.Percent(editor.Progress);
    }

    private async void Follow(ExportStage.Running work)
    {
        Spread();
        since.Start();
        each.Start();
        Tell();
        // The files stay where they are, so once is enough.
        var remote = await Task.Run(() => work.Footage.Append(work.File).Any(Usage.Remote));
        Put(Network, "Network", remote ? "Network drive" : "Not used");
        if (remote) ToolTipService.SetToolTip(NetworkCell, "Only the network drive with your files is used. This app never goes online.");
    }

    /// <summary>Comes every second. It ends by itself, because nobody calls Show after an export that failed or was cancelled.</summary>
    private void Tell()
    {
        if (editor.Export is not ExportStage.Running work) { each.Stop(); return; }
        var time = since.Elapsed.TotalSeconds;
        pace.Note(time, editor.Progress);
        TimeLeft.Text = Pace.Text(pace.Left);
        Into.Text = $"{Clock.Text(time)} so far  ·  {Path.GetFileName(work.File)}";
        // Nothing in it takes the keyboard, so without this the arrow keys couldn't scroll it.
        Running.IsTabStop = Running.ScrollableHeight > 0;
        Read();
    }

    /// <summary>Not on the window's thread, because Windows can take a moment to answer, and never twice at the same time.</summary>
    private async void Read()
    {
        if (reading) return;
        reading = true;
        try { Say(await Task.Run(() => (usage ??= new()).Read())); }
        finally { reading = false; }
    }

    private void Say(Usage.Reading now)
    {
        var power = now.Power;
#if DRIVE
        if (Enum.TryParse<PowerSource>(Environment.GetEnvironmentVariable("SVE_POWER"), out var said)) power = said;
#endif
        Advise(Advice.For(power));
        if (since.Elapsed.TotalSeconds < 0.5) return;       // the rest is still about the time before the export
        Put(Memory, "Memory", FileSize.Text(now.Memory));
        Put(Processor, "Processor", now.Processor is { } cores ? Look.Percent(cores) : "–");
        var chip = App.Engine.Chip;
        Put(Graphics, "Graphics chip", (chip, now.Graphics) switch
        {
            (Chip.Unused, _) => editor.Progress > 0 ? "Not used" : "–",     // as long as there is no progress, nobody has decided yet
            (_, { } share) => Look.Percent(share),
            _ => "In use",
        });
        Explain(chip);
    }

    /// <summary>What people may do meanwhile. It changes when somebody plugs the PC in, or pulls the plug.</summary>
    private void Advise(Advice next)
    {
        if (next == advice) return;
        if (advice is not null) Look.Announce(this, next.Title);
        advice = next;
        AdviceIcon.Style = (Style)Resources[next.Fine ? "FineStyle" : "CautionStyle"];
        AdviceTitle.Text = next.Title;
        AdviceText.Text = next.Text;
    }

    /// <summary>What the graphics chip does for this export. That can change, because the processor takes over when a driver lets us down.</summary>
    private void Explain(Chip chip)
    {
        const string share = "This app's share of the graphics chip (GPU), as in Task Manager.";
        var tip = choice is { Converts: false } ? $"{share} This export copies almost all of your footage as it is, so the chip has little to do."
            : chip == Chip.Compresses ? $"{share} It reads, draws and compresses the video."
            : chip == Chip.Draws ? $"{share} It reads and draws the video. The processor compresses it."
            : editor.Progress > 0 ? "This export can't use a graphics chip, so the processor does all the work." : share;
        if (tip == explained) return;       // setting it again would close it
        ToolTipService.SetToolTip(GraphicsCell, explained = tip);
    }

    /// <summary>Narrator reads a figure together with what it is.</summary>
    private static void Put(TextBlock figure, string what, string value)
    {
        figure.Text = value;
        AutomationProperties.SetName(figure, $"{what}, {value}");
    }

    /// <summary>The four figures next to each other, or two by two where that is too narrow.</summary>
    private void Spread()
    {
        var narrow = Body.Width < 440 * Look.TextScale;
        var cells = (FrameworkElement[])[MemoryCell, ProcessorCell, GraphicsCell, NetworkCell];
        for (var i = 0; i < cells.Length; i++)
        {
            Grid.SetColumn(cells[i], narrow ? i % 2 * 2 : i);
            Grid.SetColumnSpan(cells[i], narrow ? 2 : 1);
            Grid.SetRow(cells[i], narrow ? i / 2 : 0);
        }
        Figures.RowSpacing = narrow ? 12 : 0;
    }

    // MARK: Choosing

    private void Offer()
    {
        filling = true;
        Rate.Items.Clear();
        foreach (var fps in (int[])[0, .. ExportSettings.Rates])
        {
            Rate.Items.Add(new ComboBoxItem { Content = fps == 0 ? choice!.UsualName : $"{fps} fps", Tag = fps });
            if (fps == choice!.Fps) Rate.SelectedIndex = Rate.Items.Count - 1;
        }
        foreach (var shape in Enum.GetValues<Shape>())
        {
            var outline = Outline(shape);
            Draw(outline, shape == choice!.Shape);
            var tile = Tile("shape", shape == choice.Shape, () => choice.Shape = shape, new StackPanel
            {
                Spacing = 6,
                Children = { new Grid { Height = 28, Children = { outline } }, new TextBlock { Text = shape.Name(), HorizontalAlignment = HorizontalAlignment.Center, FontSize = 12 } },
            });
            tile.Padding = new(4, 10, 4, 8);
            tile.Checked += (_, _) => Draw(outline, true);
            tile.Unchecked += (_, _) => Draw(outline, false);
            AutomationProperties.SetName(tile, shape == Shape.Automatic ? "Shape of the footage" : $"Shape {shape.Name()}");
            Grid.SetColumn(tile, (int)shape);
            Shapes.Children.Add(tile);
        }
        foreach (var height in (int[])[.. choice!.AllowsOriginal ? [0] : Array.Empty<int>(), .. choice.Heights])
        {
            Sizes.Children.Add(Tile("size", height == choice.Height, () => choice.Height = height, new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = ExportChoice.Name(height), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold },
                    new TextBlock { Text = ExportChoice.Detail(height), FontSize = 12, Opacity = Look.HighContrast ? 1 : 0.8, TextWrapping = TextWrapping.Wrap },
                },
            }));
            AutomationProperties.SetName(Sizes.Children[^1], $"{ExportChoice.Name(height)}, {ExportChoice.Detail(height)}");
        }
        Fill.IsOn = choice.Fill;
        Smaller.IsOn = choice.Smaller;
        filling = false;
        Arrange();
        Update();
    }

    private RadioButton Tile(string group, bool on, Action choose, UIElement content)
    {
        var tile = new RadioButton { GroupName = group, Content = content, IsChecked = on, Style = (Style)Application.Current.Resources["TileStyle"] };
        tile.Checked += (_, _) => { choose(); Update(); };
        return tile;
    }

    /// <summary>The shape, drawn small.</summary>
    private static Rectangle Outline(Shape shape)
    {
        var ratio = shape.Ratio() ?? 1.4;
        return new()
        {
            Width = ratio >= 1 ? 28 : 28 * ratio, Height = ratio >= 1 ? 28 / ratio : 28, RadiusX = 3, RadiusY = 3, StrokeThickness = 2,
            StrokeDashArray = shape == Shape.Automatic ? [2, 1.5] : null,
        };
    }

    private static void Draw(Rectangle outline, bool chosen) => outline.Style = (Style)Application.Current.Resources[chosen ? "OutlineChosenStyle" : "OutlineStyle"];

    /// <summary>As many tiles in a row as fit, but never a single one alone in the last row.</summary>
    private void Arrange()
    {
        var count = Sizes.Children.Count;
        if (count == 0) return;
        var fit = Math.Max(2, (int)(Body.Width / (124 * Look.TextScale)));
        var columns = count <= fit ? count : count % fit == 1 ? fit - 1 : fit;
        Sizes.ColumnDefinitions.Clear();
        Sizes.RowDefinitions.Clear();
        for (var i = 0; i < columns; i++) Sizes.ColumnDefinitions.Add(new());
        for (var i = 0; i < (count + columns - 1) / columns; i++) Sizes.RowDefinitions.Add(new() { Height = GridLength.Auto });
        for (var i = 0; i < count; i++)
        {
            Grid.SetColumn((FrameworkElement)Sizes.Children[i], i % columns);
            Grid.SetRow((FrameworkElement)Sizes.Children[i], i / columns);
        }
    }

    private void Chosen(object sender, object e)
    {
        if (filling || choice is null) return;
        choice.Fill = Fill.IsOn;
        choice.Smaller = Smaller.IsOn;
        if (Rate.SelectedItem is ComboBoxItem { Tag: int fps }) choice.Fps = fps;
        Update();
    }

    private void Update()
    {
        if (choice is null || filling) return;
        Summary.Text = choice.Summary;
        Note.Text = choice.Note;
        Converting.Visibility = Look.When(choice.Converts);
        Crop.Visibility = Look.When(choice.HasShape);
        Small.Visibility = Look.When(choice.CanBeSmaller);
    }

    // MARK: Buttons

    private async void Goes(ContentDialog sender, ContentDialogButtonClickEventArgs e)
    {
        e.Cancel = true;        // the same window shows the progress
        var picker = new FileSavePicker(window.AppWindow.Id)
        {
            SuggestedFileName = Path.GetFileNameWithoutExtension(Editor.SuggestedName), DefaultFileExtension = ".mp4", CommitButtonText = "Export",
            SuggestedStartLocation = PickerLocationId.VideosLibrary, SettingsIdentifier = "export",
        };
        picker.FileTypeChoices.Add("MP4 video", [".mp4"]);
        IsPrimaryButtonEnabled = false;
        try { if (await picker.PickSaveFileAsync() is { } file) _ = editor.ExportAsync(choice!, file.Path); }
        finally { IsPrimaryButtonEnabled = true; }
    }

    /// <summary>Someone changed their mind, before it began or while it ran.</summary>
    public bool Cancelled { get; private set; }

    private void Stops(ContentDialog sender, ContentDialogButtonClickEventArgs e)
    {
        Cancelled = editor.Export is not ExportStage.Done;
        if (!editor.Exporting) return;
        e.Cancel = true;        // it closes once the export has really stopped
        editor.CancelExport();
    }

    /// <summary>Esc shouldn't throw away a running export by accident.</summary>
    private void KeyPressed(object sender, KeyRoutedEventArgs e) { if (e.Key == VirtualKey.Escape && editor.Exporting) e.Handled = true; }

    private string Finished => ((ExportStage.Done)editor.Export!).File;
    private void Plays(object sender, RoutedEventArgs e) => Native.OpenFile(Finished);
    private void Shares(object sender, RoutedEventArgs e) => Native.Share(window.Handle, Finished);
    private void Finds(object sender, RoutedEventArgs e) => Native.ShowInExplorer(Finished);
}
