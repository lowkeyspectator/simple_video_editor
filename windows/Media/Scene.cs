namespace SimpleVideoEditor.Media;

/// <summary>One of the pictures that a frame is made of, ready to be drawn.</summary>
/// <param name="Shown">How much of it there is, over what is below it.</param>
/// <param name="Side">Tells two clips that overlap apart: 0 or 1.</param>
internal readonly record struct Sight(Decoded Picture, int Turn, (double X, double Y, double Width, double Height) Place, double Shown, int Side);

/// <summary>Reads and draws the frames of the finished video.</summary>
/// <param name="size">The finished video's, or a smaller one for a quick look.</param>
/// <param name="fill">Crop recordings of another shape, instead of leaving black bars beside them.</param>
internal sealed class Scene(Reel reel, Gpu gpu, (int Width, int Height) size, bool fill) : IDisposable
{
    // Clips that overlap are read and drawn side by side, even when both come from the same video. Otherwise every
    // picture would have to be looked for and loaded again.
    private readonly Readers readers = new(gpu);
    private readonly Painter?[] painters = new Painter?[2];

    /// <summary>What the frame at a moment is made of, the lowest first. The pictures stay valid until the next call.</summary>
    public List<Sight> Read(double time, CancellationToken cancel) => Read(reel.Arrangement.Layers(time, size, Place), cancel);

    public List<Sight> Read(IReadOnlyList<Layer> layers, CancellationToken cancel)
    {
        var sights = new List<Sight>(layers.Count);
        foreach (var (part, time, shown) in layers)
        {
            var piece = reel.Pieces[part];
            var side = reel.Arrangement.Fade == Fade.Crossfade ? part % 2 : 0;
            var reader = readers.For(piece.Source, side);
            Decoded? picture;
            try { picture = reader.At(time, 0, cancel); }
            catch (Exception e) when (e is not OperationCanceledException) { throw new Unreadable(piece, time, e); }
            if (picture is null) throw EditorException.NoVideo(piece.Shot.Title);
            sights.Add(new(picture, reader.Turn, Place(part), shown, side));
        }
        return sights;
    }

    public void Paint(List<Sight> sights, Canvas canvas)
    {
        for (var i = 0; i < sights.Count; i++)
        {
            var s = sights[i];
            (painters[s.Side] ??= new(gpu)).Paint(s.Picture, s.Turn, s.Place, canvas, s.Shown, over: i > 0);
        }
    }

    private (double X, double Y, double Width, double Height) Place(int part) => Reel.Place(reel.Pieces[part].Source, size, fill);

    public void Dispose()
    {
        foreach (var painter in painters) painter?.Dispose();
        readers.Dispose();
    }
}

/// <summary>A recording is damaged.</summary>
internal sealed class Unreadable(Piece piece, double time, Exception problem) : EditorException($"“{piece.Shot.Title}” can't be read at {Clock.Text(time)}. The file seems to be damaged.", problem);

/// <summary>Keeps the videos that were read last open, because the next clip often comes from one of them.</summary>
internal sealed class Readers(Gpu gpu) : IDisposable
{
    private readonly List<(MediaInfo Video, int Side, PictureReader Reader)> open = [];

    /// <param name="side">Two clips that overlap each get a reader of their own.</param>
    public PictureReader For(MediaInfo video, int side = 0)
    {
        var i = open.FindIndex(o => ReferenceEquals(o.Video, video) && o.Side == side);
        // Nobody looks at every picture of an export, so the chip has to be known to get this kind right.
        (MediaInfo Video, int Side, PictureReader Reader) found = i >= 0 ? open[i] : (video, side, new(video, gpu, sure: true));
        if (i >= 0) open.RemoveAt(i);
        open.Add(found);
        if (open.Count > 3) { open[0].Reader.Dispose(); open.RemoveAt(0); }
        return found.Reader;
    }

    public void Dispose() { foreach (var (_, _, reader) in open) reader.Dispose(); }
}
