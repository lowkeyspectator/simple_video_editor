using Microsoft.UI.Dispatching;

namespace SimpleVideoEditor.Views;

/// <summary>A video that was only in the cloud is on its way here, because somebody wants to use it. That can take long, so there is a way to stop it.</summary>
public sealed partial class DownloadCard : UserControl
{
    private readonly Editor editor = App.Editor;
    private readonly DispatcherQueueTimer pause = DispatcherQueue.GetForCurrentThread().CreateTimer();
    private int told;

    public DownloadCard()
    {
        InitializeComponent();
        MaxWidth = 440 * Look.TextScale;
        Visibility = Visibility.Collapsed;
        Motion.Appear(this, y: -20);
        // A small one is here before anybody could read about it.
        pause.Interval = TimeSpan.FromSeconds(0.3);
        pause.IsRepeating = false;
        pause.Tick += (_, _) => Careful.Do(Update);
        editor.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(Editor.Fetching)) Changed(); };
        Changed();
    }

    private void Changed()
    {
        if (editor.Fetching is null)
        {
            pause.Stop();
            told = 0;
            Visibility = Visibility.Collapsed;
        }
        else if (Visibility == Visibility.Visible) Update();
        else if (!pause.IsRunning) pause.Start();
    }

    private void Update()
    {
        if (editor.Fetching is not { } video) return;
        var size = FileSize.Text(video.Bytes);
        var place = video.Count > 1 ? $"{video.Number} of {video.Count}" : null;
        Heading.Text = $"Downloading “{video.Title}”";
        // Some clouds don't say how far they are.
        Bar.IsIndeterminate = video.Progress <= 0;
        Bar.Value = video.Progress;
        Details.Text = string.Join("  ·  ", new[] { place, video.Progress <= 0 ? size : $"{FileSize.Text((long)(video.Bytes * video.Progress))} of {size}" }.OfType<string>());
        Visibility = Visibility.Visible;
        if (told == video.Number) return;
        told = video.Number;
        Look.Announce(Heading, string.Join(", ", new[] { $"Downloading {video.Title}", place, size }.OfType<string>()));
    }

    private void Stops(object sender, RoutedEventArgs e) => editor.StopFetching();
}
