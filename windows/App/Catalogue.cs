using SimpleVideoEditor.Mp4;

namespace SimpleVideoEditor.Views;

/// <summary>Remembers how long each video is, so moving through the library doesn't open the same file twice.</summary>
public static class Catalogue
{
    private static readonly Dictionary<Video, double?> known = [], said = [];
    // Files are often on one slow disk, so only a few are read at a time.
    private static readonly SemaphoreSlim turns = new(3);

    /// <summary>Null when the video can't be read, or is only in the cloud and Windows doesn't know.</summary>
    public static async Task<double?> LengthAsync(Video video, CancellationToken cancel)
    {
        if (known.TryGetValue(video, out var length)) return length;
        // The engine asks for these on its own, because the cloud can take its time to answer. The others shouldn't wait for that.
        if (video.Away) return known[video] = await Ask();
        await turns.WaitAsync(cancel);
        try { return known.TryGetValue(video, out length) ? length : (known[video] = await Ask()); }
        finally { turns.Release(); }

        async Task<double?> Ask()
        {
            try { return await App.Engine.LengthAsync(video.File, cancel); }
            catch (Exception e) when (e is not OperationCanceledException) { return null; }
        }
    }

    /// <summary>As far as it is known right now.</summary>
    public static double? Length(Video video) => known.TryGetValue(video, out var length) ? length : said.GetValueOrDefault(video);

    /// <summary>
    /// A full-length video, rather than a recent short clip. Only the newest few are looked at, and none that is only in
    /// the cloud: that would download it, and until then there is no picture that is good enough.
    /// </summary>
    public static async Task<Video?> FeaturedAsync(IReadOnlyList<Video> videos, CancellationToken cancel)
    {
        foreach (var video in videos.Where(v => !v.Away).Take(12))
        {
            // Most files say how long they are. Opening one also makes sure that it plays, and the library shouldn't wait for that.
            if (!said.ContainsKey(video)) said[video] = await Task.Run(() => Read(video.File), cancel);
            if ((said[video] ?? await LengthAsync(video, cancel)) > 60) return video;
        }
        return videos.FirstOrDefault(v => !v.Away) ?? videos.FirstOrDefault();
    }

    private static double? Read(string file)
    {
        try { return Movie.Knows(file) && Movie.TryRead(file) is { Duration: > 0 } movie ? movie.Duration : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}
