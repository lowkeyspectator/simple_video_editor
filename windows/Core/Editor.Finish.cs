namespace SimpleVideoEditor;

// Music under the highlights, and fades between their clips.
public sealed partial class Editor
{
    /// <summary>
    /// Whether this version can play and export music and fades. If not, nobody is offered them, and those that a list
    /// from a Mac has are kept in it for later, but do nothing.
    /// </summary>
    public bool Finishes => media.Finishes;

    /// <summary>What is added to the clips as a whole.</summary>
    public Finish Finish => Finishes ? finish : Finish.None;
    private Finish finish = Finish.None;

    /// <summary>When a clip begins in the highlights. In a crossfade that is before the last one is over.</summary>
    /// <param name="clip">Counted from 0.</param>
    public double StartOf(int clip) => Arrangement.Lay([.. Shots.Select(s => s.Duration)], Finish.Fade).Starts[clip];

    /// <summary>A song is being copied.</summary>
    public bool AddingMusic { get; private set => Set(ref field, value); }

    /// <summary>The files that can be chosen as music.</summary>
    public static IReadOnlyList<string> MusicKinds { get; } = [".mp3", ".m4a", ".aac", ".wav", ".flac", ".wma"];

    public void SetFade(Fade fade) => Change(finish with { Fade = fade });

    public void SetMusicLevel(double level)
    {
        if (finish.Music is { } music) Change(finish with { Music = music with { Volume = level == 1 ? null : level } });
    }

    public void RemoveMusic()
    {
        if (Finish.Music is null) return;
        Change(finish with { Music = null });
        Say("Music removed", undoes: true);
    }

    /// <summary>Puts a song under all of the clips, in the place of the one that may be there.</summary>
    public async Task AddMusicAsync(string file)
    {
        if (!Finishes || AddingMusic) return;
        AddingMusic = true;
        var title = Path.GetFileNameWithoutExtension(file);
        try
        {
            await FetchAsync([file]);
            var length = await media.SongAsync(file) ?? throw new EditorException($"“{title}” can't be used. It may be protected, or not a sound file this PC can play.");
            if (length < 1) throw new EditorException($"“{title}” is too short to use as music.");
            // Or the copy could be taken for one that nobody needs any more.
            await tidying.ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.SuppressThrowing);
            var music = await Task.Run(() => store.Keep(file));
            // Half as loud leaves room for the sound of the clips. Another song gets the level that was chosen for the last one.
            Change(finish with { Music = music with { Volume = finish.Music is { } last ? last.Volume : 0.5 } });
        }
        catch (OperationCanceledException) { }      // the person stopped the download
        catch (EditorException e) { Fail(e); }
        catch (Exception e) { Problem = new($"Couldn't add “{title}”. {Why(e)}"); }
        finally { AddingMusic = false; }
    }

    private void Take(Finish next)
    {
        if (next == finish) return;
        finish = next;
        Changed(nameof(Finish));
        Changed(nameof(Total));
    }

    private void Change(Finish next)
    {
        if (!Finishes || next == finish) return;
        Remember();
        Replace(new(Shots, next));
        if (Showing.Screen == Screen.Reel) Replay(undo[^1]);
    }

    // Where the highlights were opened the last time, and whether they were to play.
    private (double Time, bool Play) reelPlace;

    /// <summary>
    /// Everything can be changed while the highlights play. They go on from the same moment of the same clip, wherever it
    /// is now, or from the beginning of the next one if it was removed.
    /// </summary>
    /// <param name="old">What there was before.</param>
    private void Replay(Saved old)
    {
        if (Shots.Count == 0) { Show(Showing.Library); return; }
        // They may still be opening after the last change.
        var (time, play) = Duration > 0 ? (Now, Head.Playing) : reelPlace;
        var clip = PlayingShot;
        // Music doesn't move anything. Neither do copies made meanwhile.
        if (old.Shots.Count > 0 && (old.Finish.Fade != finish.Fade || !old.Shots.Select(Bare).SequenceEqual(Shots.Select(Bare))))
        {
            var starts = Arrangement.Lay([.. old.Shots.Select(s => s.Duration)], Finishes ? old.Finish.Fade : Fade.None).Starts;
            var i = ClipAt(starts, time);
            var was = old.Shots[i];
            var at = IndexOf(was.Id);
            clip = at >= 0 ? at : Math.Min(i, Shots.Count - 1);
            var into = 0.0;
            if (at >= 0)
            {
                var now = Shots[at];
                // What was cut off can't be shown. But the end stays the end, so that playing begins again from the start.
                var most = at == Shots.Count - 1 ? now.Duration : Math.Max(0, now.Duration - 0.1);
                into = Math.Clamp((was.Start + (time - starts[i]) * was.Pace - now.Start) / now.Pace, 0, most);
            }
            time = StartOf(clip.Value) + into;
        }
        Show(Showing.Reel, time, play);
        PlayingShot = clip;

        static Shot Bare(Shot s) => s with { Copy = null };
    }
}
