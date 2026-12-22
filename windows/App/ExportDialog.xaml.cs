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
    }

    /// <summary>A narrow window gets a narrower dialog.</summary>
    private void Fit()
    {
        var room = Math.Clamp((XamlRoot?.Size.Width ?? 620) - 96, 280, 524);
        if (Body.Width == room) return;
        Body.Width = room;
        Arrange();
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
                Into.Text = Path.GetFileName(r.File);
                Move();
                break;
            case ExportStage.Done d:
                Title = "Your highlights are ready";
                Result.Text = $"{Path.GetFileName(d.File)}  ·  {FileSize.Text(d.Bytes)}{(d.Note is null ? "" : $"\n{d.Note}")}";
                Look.Announce(this, d.Note is null ? "Your highlights are ready" : $"Your highlights are ready. {d.Note}");
                Motion.Bounce(Check);
                break;
        }
    }

    /// <summary>The export got a little further.</summary>
    public void Move()
    {
        Ring.Value = editor.Progress;
        Percent.Text = Look.Percent(editor.Progress);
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
