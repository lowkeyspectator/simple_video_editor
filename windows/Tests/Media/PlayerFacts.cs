using Windows.Media.Core;
using Windows.Media.Playback;

namespace SimpleVideoEditor.Media.Tests;

/// <summary>Prints how Windows' media player counts time, jumps and goes from one part to the next.</summary>
internal static class PlayerFacts
{
    public static async Task All()
    {
        await Check.Run("Facts about playing one file", () => One("count30.mp4"));
        await Check.Run("Facts about playing a file made by ffmpeg", () => One("x264.mp4"));
        await Check.Run("Facts about playing a part of a file", Part);
        await Check.Run("Facts about playing several parts", Several);
    }

    private static MediaSource Source(string name) => MediaSource.CreateFromUri(new Uri(Films.At(name)));
    private static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);

    private static MediaPlayer Player(Screen? screen = null)
    {
        _ = screen;
        var player = new MediaPlayer { AutoPlay = false };
        player.CommandManager.IsEnabled = false;
        return player;
    }

    /// <summary>Writes down everything the player says, and when.</summary>
    private static void Listen(MediaPlayer player, Screen screen, List<string> log)
    {
        void Add(string text) { lock (log) log.Add($"{screen.Now:0.000} {text}"); }
        player.MediaOpened += (_, _) => Add("opened");
        player.MediaEnded += (_, _) => Add("ended");
        player.MediaFailed += (_, e) => Add($"failed {e.Error} {e.ErrorMessage} {e.ExtendedErrorCode?.Message}");
        player.PlaybackSession.SeekCompleted += (s, _) => Add($"seek completed at {s.Position.TotalSeconds:0.0000}");
        player.PlaybackSession.PlaybackStateChanged += (s, _) => Add($"{s.PlaybackState} at {s.Position.TotalSeconds:0.0000}");
    }

    private static string Text(IEnumerable<(double When, double Position, int Number)> shown) => string.Join("  ", shown.Select(s => $"{s.When:0.000} {s.Position:0.0000} #{s.Number}"));

    private static async Task Until(Func<bool> done, double seconds)
    {
        for (var i = 0; i < seconds * 100 && !done(); i++) await Task.Delay(10);
    }

    private static async Task Jump(MediaPlayer player, Screen screen, double to)
    {
        screen.Clear();
        var from = screen.Now;
        var done = new TaskCompletionSource();
        void Finished(MediaPlaybackSession s, object _) => done.TrySetResult();
        player.PlaybackSession.SeekCompleted += Finished;
        player.PlaybackSession.Position = S(to);
        await Task.WhenAny(done.Task, Task.Delay(3000));
        var took = screen.Now - from;
        await Task.Delay(120);
        player.PlaybackSession.SeekCompleted -= Finished;
        Check.Note($"jump to {to:0.0000}: {(done.Task.IsCompleted ? $"completed after {took * 1000:0} ms" : "never completed")}, position {player.PlaybackSession.Position.TotalSeconds:0.0000}, pictures {Text(screen.Shown.Select(s => (s.When - from, s.Position, s.Number)))}");
    }

    private static async Task One(string name)
    {
        using var player = Player();
        using var screen = new Screen(player);
        var log = new List<string>();
        Listen(player, screen, log);
        player.Source = Source(name);
        await Until(() => screen.Shown.Count > 0, 5);
        await Task.Delay(200);
        Check.Note($"length {player.PlaybackSession.NaturalDuration.TotalSeconds:0.0000}, position {player.PlaybackSession.Position.TotalSeconds:0.0000}, pictures {Text(screen.Shown)}");
        foreach (var to in new[] { 5, 5.0333, 5.0667, 5.1, 12.3333, 3.4667, 3.5, 0, 19.95, 25 }) await Jump(player, screen, to);
        player.PlaybackSession.Position = S(4);
        await Task.Delay(400);
        screen.Clear();
        var began = screen.Now;
        player.Play();
        await Task.Delay(1500);
        player.Pause();
        await Task.Delay(300);
        var shown = screen.Shown;
        Check.Note($"played 1.5 s from 4: {shown.Count} pictures, position now {player.PlaybackSession.Position.TotalSeconds:0.0000}; {Text(shown.Take(12).Concat(shown.TakeLast(6)).Select(s => (s.When - began, s.Position, s.Number)))}");
        Check.Note($"position minus the picture's own time, on average {shown.Skip(5).Select(s => s.Position - s.Number / 30.0).DefaultIfEmpty().Average():0.0000}");
        foreach (var rate in new[] { 0.5, 2.0 })
        {
            screen.Clear();
            player.PlaybackSession.PlaybackRate = rate;
            var before = player.PlaybackSession.Position.TotalSeconds;
            player.Play();
            await Task.Delay(1000);
            player.Pause();
            Check.Note($"at {rate}: {screen.Shown.Count} pictures in a second, moved {player.PlaybackSession.Position.TotalSeconds - before:0.000}");
        }
        lock (log) Check.Note(string.Join("; ", log));
    }

    private static async Task Part()
    {
        using var player = Player();
        using var screen = new Screen(player);
        var log = new List<string>();
        Listen(player, screen, log);
        player.Source = new MediaPlaybackItem(Source("x264.mp4"), S(3.5), S(1.5));
        await Until(() => screen.Shown.Count > 0, 5);
        await Task.Delay(200);
        Check.Note($"3.5 to 5: length {player.PlaybackSession.NaturalDuration.TotalSeconds:0.0000}, position {player.PlaybackSession.Position.TotalSeconds:0.0000}, pictures {Text(screen.Shown)}");
        foreach (var to in new[] { 0.5, 0, 1.4, 4 }) await Jump(player, screen, to);
        await Jump(player, screen, 0);
        screen.Clear();
        player.Play();
        await Task.Delay(2200);
        Check.Note($"played: {Text(screen.Shown.Take(6).Concat(screen.Shown.TakeLast(6)))}");
        lock (log) Check.Note(string.Join("; ", log));
    }

    private static async Task Several()
    {
        using var player = Player();
        using var screen = new Screen(player);
        var log = new List<string>();
        Listen(player, screen, log);
        var list = new MediaPlaybackList();
        foreach (var (from, to) in new[] { (3.5, 5.0), (10.2, 12.2), (7.1, 8.0) }) list.Items.Add(new MediaPlaybackItem(Source("x264.mp4"), S(from), S(to - from)));
        list.CurrentItemChanged += (_, e) => { lock (log) log.Add($"{screen.Now:0.000} item {list.CurrentItemIndex} because {e.Reason}, position {player.PlaybackSession.Position.TotalSeconds:0.0000}"); };
        list.ItemOpened += (_, e) => { lock (log) log.Add($"{screen.Now:0.000} opened item {list.Items.IndexOf(e.Item)}"); };
        player.Source = list;
        await Until(() => screen.Shown.Count > 0, 5);
        await Task.Delay(200);
        Check.Note($"length {player.PlaybackSession.NaturalDuration.TotalSeconds:0.0000}, position {player.PlaybackSession.Position.TotalSeconds:0.0000}, pictures {Text(screen.Shown)}");
        screen.Clear();
        player.Play();
        await Task.Delay(5500);
        var shown = screen.Shown;
        Check.Note($"played {shown.Count} pictures: " + Text(shown.Take(4)));
        for (var i = 1; i < shown.Count; i++)
            if (shown[i].Number != shown[i - 1].Number + 1 || shown[i].When - shown[i - 1].When > 0.08) Check.Note($"   break: {Text(shown[Math.Max(0, i - 2)..Math.Min(shown.Count, i + 3)])}");
        Check.Note("last: " + Text(shown.TakeLast(4)));
        player.Pause();
        lock (log) { Check.Note(string.Join("; ", log)); log.Clear(); }
        foreach (var (item, to) in new[] { (1u, 0.5), (2u, 0.4), (0u, 1.0), (1u, 0.0) })
        {
            screen.Clear();
            var from = screen.Now;
            list.MoveTo(item);
            player.PlaybackSession.Position = S(to);
            await Task.Delay(700);
            Check.Note($"moved to item {item} and {to} at {from:0.000}: now item {list.CurrentItemIndex}, position {player.PlaybackSession.Position.TotalSeconds:0.0000}, pictures {Text(screen.Shown)}");
            lock (log) { Check.Note("   " + string.Join("; ", log)); log.Clear(); }
        }
    }
}
