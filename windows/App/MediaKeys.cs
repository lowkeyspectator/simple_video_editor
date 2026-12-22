using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Windows.Media;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Windows.Storage.Streams;
using Key = Windows.Media.SystemMediaTransportControlsButton;

namespace SimpleVideoEditor.Views;

/// <summary>
/// The media keys of a keyboard or a headset, and the panel in which Windows shows what is playing. Both work while
/// another window is in front, too.
/// </summary>
internal sealed class MediaKeys
{
    private readonly Editor editor = App.Editor;
    private readonly SystemMediaTransportControls controls;
    private readonly DispatcherQueueTimer soon = App.Window.DispatcherQueue.CreateTimer();
    private readonly Func<bool> asking;
    private (string Title, string Subtitle, string? File)? shown;
    // Where Windows believes playing to be, and since when.
    private double told = double.NaN;
    private long toldAt;

    /// <param name="asking">Whether the app has a question or something else open that comes first.</param>
    public MediaKeys(nint window, Func<bool> asking)
    {
        this.asking = asking;
        controls = SystemMediaTransportControlsInterop.GetForWindow(window);
        // Both come on a thread of Windows' own.
        controls.ButtonPressed += (_, e) => { var key = e.Button; Careful.Later(() => Press(key)); };
        controls.PlaybackPositionChangeRequested += (_, e) => { var to = e.RequestedPlaybackPosition.TotalSeconds; Careful.Later(() => editor.Seek(to)); };
        (soon.Interval, soon.IsRepeating) = (TimeSpan.FromSeconds(0.3), false);
        soon.Tick += (_, _) => Careful.Do(Place);
        editor.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(Editor.Showing) or nameof(Editor.Open) or nameof(Editor.Duration) or nameof(Editor.Rate)
                or nameof(Editor.Shots) or nameof(Editor.PlayingShot) or nameof(Editor.Moments)) Show();
        };
        editor.Head.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(Playhead.Time)) Moved(); else Show(); };
        Show();
    }

    // MARK: Keys

    private void Press(Key key)
    {
        switch (key)
        {
            case Key.Pause or Key.Stop: editor.Pause(); break;
            case var _ when asking(): break;
            case Key.Play: if (!editor.Head.Playing) editor.TogglePlay(); break;
            case Key.FastForward: editor.Skip(5); break;
            case Key.Rewind: editor.Skip(-5); break;
            case Key.Next: Step(1); break;
            case Key.Previous: Step(-1); break;
        }
    }

    /// <summary>To another loud moment of a video, or to another clip of the highlights.</summary>
    private void Step(int direction)
    {
        if (editor.Showing.Screen != Screen.Reel)
        {
            if (editor.Moments.Count > 0) editor.Moment(direction);
            return;
        }
        if (editor.PlayingShot is not { } clip) return;
        // As with music, the way back leads to the beginning of this one first.
        if (direction < 0 && editor.Head.Time - editor.StartOf(clip) > 3) direction = 0;
        var next = Math.Max(0, clip + direction);
        if (next < editor.Shots.Count) editor.Seek(editor.StartOf(next));
    }

    // MARK: What Windows shows

    private void Show()
    {
        (string Title, string Subtitle, string? File)? now = editor.Showing switch
        {
            { Screen: Screen.Video, File: { } file } => (new ClipName(file).Title, "", editor.Open?.File),
            { Screen: Screen.Clip } when editor.Editing is { } shot => (shot.Title, "", editor.Open?.File),
            { Screen: Screen.Reel } => ("Highlights", $"Clip {(editor.PlayingShot ?? 0) + 1} of {editor.Shots.Count}", null),
            _ => null,
        };
        if (now is null && shown is null) return;
        controls.IsEnabled = controls.IsPlayEnabled = controls.IsPauseEnabled = controls.IsStopEnabled = controls.IsFastForwardEnabled = controls.IsRewindEnabled = now is not null;
        controls.IsNextEnabled = controls.IsPreviousEnabled = editor.Showing.Screen == Screen.Reel || editor.Moments.Count > 0;
        controls.PlaybackStatus = now is null ? MediaPlaybackStatus.Closed : editor.Head.Playing ? MediaPlaybackStatus.Playing : MediaPlaybackStatus.Paused;
        controls.PlaybackRate = editor.Speed;
        if (now != shown)
        {
            var display = controls.DisplayUpdater;
            var other = now?.File != shown?.File;
            if (now is null || other) display.ClearAll();       // the picture, above all
            shown = now;
            if (now is { } words)
            {
                display.Type = MediaPlaybackType.Video;
                (display.VideoProperties.Title, display.VideoProperties.Subtitle) = (words.Title, words.Subtitle);
            }
            display.Update();
            if (other && now?.File is { } file) _ = PictureAsync(file);
        }
        Place();
    }

    /// <summary>Windows' own picture of the video. That can take a while, and the panel is just as good without one.</summary>
    private async Task PictureAsync(string file)
    {
        try
        {
            var picture = await (await StorageFile.GetFileFromPathAsync(file)).GetThumbnailAsync(ThumbnailMode.VideosView, 400);
            // Where Windows can't make one, it gives the icon of videos.
            if (picture is not { Type: ThumbnailType.Image } || shown?.File != file) return;
            controls.DisplayUpdater.Thumbnail = RandomAccessStreamReference.CreateFromStream(picture);
            controls.DisplayUpdater.Update();
        }
        catch (Exception) { }
    }

    /// <summary>Comes with every picture of the video. Windows moves its bar on by itself, so it only has to hear of jumps, and of the rest now and then.</summary>
    private void Moved()
    {
        var since = Stopwatch.GetElapsedTime(toldAt).TotalSeconds;
        if (since < 5 && Math.Abs(editor.Head.Time - told - (editor.Head.Playing ? since * editor.Speed : 0)) < 0.2) return;
        // Not each of the many places on the way while somebody drags.
        if (!soon.IsRunning) soon.Start();
    }

    private void Place()
    {
        if (shown is null || editor.Duration <= 0) return;
        (told, toldAt) = (editor.Head.Time, Stopwatch.GetTimestamp());
        var end = TimeSpan.FromSeconds(editor.Duration);
        controls.UpdateTimelineProperties(new() { EndTime = end, MaxSeekTime = end, Position = TimeSpan.FromSeconds(Math.Clamp(told, 0, editor.Duration)) });
    }
}
