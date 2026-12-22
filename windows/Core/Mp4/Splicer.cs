namespace SimpleVideoEditor.Mp4;

/// <summary>A range of a video file, in seconds of that file.</summary>
public readonly record struct Cut(string File, double Start, double End);

/// <summary>Pictures to make again, in the order they are shown: each is what the file shows at that second.</summary>
public sealed record Patch(IReadOnlyList<(string File, double Time)> Pictures)
{
    /// <summary>What encoders are asked for that can aim for a quality, from 1 to 100. Nobody can tell their pictures from the recording's own then.</summary>
    public const int Quality = 90;

    /// <summary>
    /// Roughly how many bits a picture takes at that quality, measured on Windows' own encoders. A lean recording has only
    /// a small part of that. In HEVC it is smaller still, because that saves bits only where the quality is lower. But
    /// even the richest pictures don't take more than two or three bits for each of their dots.
    /// </summary>
    public static double Bits(Track like)
    {
        double lean = like.Weight * (like.Codec.StartsWith('h') ? 15 : 7.5), most = 2.5 * like.Stored.Width * like.Stored.Height;
        return Math.Max(like.Weight, lean * most / (lean + most));
    }
}

/// <summary>
/// Makes a video for each patch, with exactly its pictures and nothing else, in the codec, size and colours of the
/// recording it goes with. Null when that isn't possible here.
/// </summary>
public delegate IReadOnlyList<string>? Remake(Movie like, IReadOnlyList<Patch> patches, IProgress<double>? progress, CancellationToken cancel);

/// <summary>
/// Joins ranges of MP4 and MOV files by copying them, so nothing is lost. Decoding can only begin at certain pictures,
/// so where a range starts between two of them, the pictures up to the next one are made again. Without the means to do
/// that they are copied too, from the one before the range. The pictures nobody should see then stay in the file but
/// last a millionth of a second each. An edit list is the usual way to hide them, but Windows ignores some edit lists
/// and shows the wrong pictures with others.
/// </summary>
public static class Splicer
{
    /// <summary>Why a clip can't be joined untouched to the others, in words that follow "it has"; null when it can.</summary>
    /// <param name="first">The first clip, which sets the picture format.</param>
    /// <param name="heard">The first clip that has sound, which sets the sound format.</param>
    public static string? Obstacle(Movie first, Movie other, Movie? heard)
    {
        if (first.Video is not { } a || other.Video is not { } b) return "no picture";
        if (!Picture.FitsMp4(b.Codec) || !b.Cuts) return "a video format that can't be copied as it is";
        if (!Audio.CanCut(other)) return "a sound format that can't be copied as it is";
        if (a.Rotation != b.Rotation) return "a different rotation";
        if (Math.Abs(Ratio(a) - Ratio(b)) > 0.01) return "a different shape";
        if (a.Stored != b.Stored) return "a different size";
        if (a.Codec != b.Codec) return "a different video format";
        if (!Picture.LooksLike(a.Entries[0], b.Entries[0])) return "different colours";
        if (heard?.Sound is { } sound)
        {
            if (other.Sound is { } own) { if (!Audio.SoundsLike(sound.Entries[0], own.Entries[0])) return "a different sound format"; }
            else if (Audio.Silence(sound.Entries[0]) is null) return "no sound";
        }
        return null;

        static double Ratio(Track t) => t.Shown.Height == 0 ? 0 : (double)t.Shown.Width / t.Shown.Height;
    }

    /// <summary>The nearest earlier moment a copy can start without hidden pictures.</summary>
    public static double CleanStart(Movie movie, double time)
    {
        double best = 0;
        foreach (var key in movie.Video!.KeyTimes())
            if (key <= time + 0.0005) best = Math.Max(best, key);
        return best;
    }

    /// <summary>Writes the ranges one after another into a new MP4 file. Throws if they can't be joined untouched.</summary>
    /// <param name="remake">Makes the few pictures next to each cut again. Without it, players may flicker there.</param>
    /// <param name="read">Gives the index of a file, for those who have it already.</param>
    public static void Join(IReadOnlyList<Cut> cuts, string output, IProgress<double>? progress = null, CancellationToken cancel = default, Remake? remake = null, Func<string, Movie>? read = null)
    {
        if (cuts.Count == 0) throw EditorException.Empty();
        var movies = cuts.Select(c => c.File).Distinct().ToDictionary(f => f, f => read?.Invoke(f) is { Whole: true } known ? known : Movie.Read(f));
        var heard = cuts.Select(c => movies[c.File]).FirstOrDefault(m => m.Sound is not null);
        foreach (var m in movies.Values)
            if (Obstacle(movies[cuts[0].File], m, heard) is { } why) throw new EditorException($"“{new ClipName(m.Path).Title}” has {why}, so it can't be joined untouched.");

        using var plan = new Plan(Runs(cuts), movies, heard?.Sound);
        var made = 0.0;
        if (remake is not null && plan.Patches() is { Count: > 0 } patches)
        {
            // Making pictures takes much longer than copying them.
            made = 0.85;
            plan.Fill(remake(movies[cuts[0].File], patches, Portion.Of(progress, 0, made), cancel));
        }
        plan.Finish(cancel);
        cancel.ThrowIfCancellationRequested();
        new Output(plan).Write(output, Portion.Of(progress, made, 1 - made), cancel);
    }

    /// <summary>Clips that follow on from each other in the same video need no cut between them.</summary>
    private static List<Cut> Runs(IReadOnlyList<Cut> cuts)
    {
        var runs = new List<Cut>();
        foreach (var cut in cuts)
            if (runs.Count > 0 && runs[^1] is var last && last.File == cut.File && Math.Abs(last.End - cut.Start) < 0.0005) runs[^1] = last with { End = cut.End };
            else runs.Add(cut);
        return runs;
    }

    /// <summary>Whether pictures can be made again that fit in with the recording's own.</summary>
    internal static bool Remakes(Track like) => Picture.Packing(like.Entries[0]) is not null && like.PixelAspect == 1;

    /// <summary>
    /// Roughly how big the file will be that Join makes. Ranges take more than their share of a recording: the pictures
    /// from a cut to the next one that decoding can begin with are made again, or those before the cut come along.
    /// </summary>
    /// <param name="read">Gives the index of a file. It may be without most of its samples.</param>
    public static long Size(IReadOnlyList<Cut> cuts, Func<string, Movie?> read)
    {
        double bytes = 0;
        foreach (var (file, start, end) in Runs(cuts))
        {
            if (read(file) is not { Duration: > 0, Video: { } video } movie) continue;
            var flow = movie.Bytes / movie.Duration;
            if (!Remakes(video)) { bytes += flow * (end - CleanStart(movie, start)); continue; }
            var next = Math.Clamp(video.KeyTimes().FirstOrDefault(k => k > start - 0.0005, end), start, end);
            bytes += flow * (end - start) + (next - start) * video.Rate * (Patch.Bits(video) - video.Weight) / 8;
        }
        return (long)bytes;
    }
}

/// <summary>Reports the progress of one part of a longer job.</summary>
public sealed class Portion : IProgress<double>
{
    private readonly IProgress<double> whole;
    private readonly double from, size;
    private Portion(IProgress<double> whole, double from, double size) => (this.whole, this.from, this.size) = (whole, from, size);
    public static IProgress<double>? Of(IProgress<double>? whole, double from, double size) => whole is null ? null : new Portion(whole, from, size);
    public void Report(double value) => whole.Report(from + size * value);
}
