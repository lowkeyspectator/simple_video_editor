namespace SimpleVideoEditor.Mp4;

/// <summary>A range of a video file, in seconds of that file.</summary>
public readonly record struct Cut(string File, double Start, double End);

/// <summary>
/// Joins ranges of MP4 and MOV files without decoding them, so nothing is lost. Decoding can only begin at certain
/// pictures, so a range that starts between two of them is copied from the one before it. The pictures nobody should
/// see stay in the file but last a millionth of a second each. An edit list is the usual way to hide them, but
/// Windows ignores some edit lists and shows the wrong pictures with others.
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
    public static void Join(IReadOnlyList<Cut> cuts, string output, IProgress<double>? progress = null, CancellationToken cancel = default)
    {
        if (cuts.Count == 0) throw EditorException.Empty();
        var movies = cuts.Select(c => c.File).Distinct().ToDictionary(f => f, Movie.Read);
        var heard = cuts.Select(c => movies[c.File]).FirstOrDefault(m => m.Sound is not null);
        foreach (var m in movies.Values)
            if (Obstacle(movies[cuts[0].File], m, heard) is { } why) throw new EditorException($"“{new ClipName(m.Path).Title}” has {why}, so it can't be joined untouched.");

        // Clips that follow on from each other in the same video need no cut between them.
        var joined = new List<Cut>();
        foreach (var cut in cuts)
            if (joined.Count > 0 && joined[^1] is var last && last.File == cut.File && Math.Abs(last.End - cut.Start) < 0.0005) joined[^1] = last with { End = cut.End };
            else joined.Add(cut);

        var plan = new Plan(joined, movies, heard?.Sound);
        cancel.ThrowIfCancellationRequested();
        new Output(plan).Write(output, progress, cancel);
    }
}
