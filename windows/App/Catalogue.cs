namespace SimpleVideoEditor.Views;

/// <summary>Remembers how long each video is, so moving through the library doesn't open the same file twice.</summary>
public static class Catalogue
{
    private static readonly Dictionary<Video, double?> known = [];
    // Files are often on one slow disk, so only a few are read at a time.
    private static readonly SemaphoreSlim turns = new(3);

    /// <summary>Null when the video can't be read.</summary>
    public static async Task<double?> LengthAsync(Video video, CancellationToken cancel)
    {
        if (known.TryGetValue(video, out var length)) return length;
        await turns.WaitAsync(cancel);
        try
        {
            if (known.TryGetValue(video, out length)) return length;
            try { length = (await App.Engine.OpenAsync(video.File, cancel)).Duration; }
            catch (Exception e) when (e is not OperationCanceledException) { length = null; }
            return known[video] = length;
        }
        finally { turns.Release(); }
    }

    /// <summary>A full-length video, rather than a recent short clip. Only the newest few are looked at.</summary>
    public static async Task<Video?> FeaturedAsync(IReadOnlyList<Video> videos, CancellationToken cancel)
    {
        foreach (var video in videos.Take(12))
            if (await LengthAsync(video, cancel) > 60) return video;
        return videos.FirstOrDefault();
    }
}
