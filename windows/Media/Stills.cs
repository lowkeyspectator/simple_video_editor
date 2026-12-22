namespace SimpleVideoEditor.Media;

/// <summary>Decodes single pictures, for thumbnails and for dragging through a video. The newest wish comes first.</summary>
internal sealed class Stills(Gpus gpus) : IDisposable
{
    private sealed record Job(MediaInfo Video, PictureRequest Request, TaskCompletionSource<Picture?> Result, CancellationToken Cancel);

    /// <summary>More than two at once only makes each of them slower.</summary>
    private const int Most = 2;
    /// <summary>Files are let go after this long, so that they can be moved or deleted.</summary>
    private static readonly TimeSpan Rest = TimeSpan.FromSeconds(2);

    private readonly List<Job> waiting = [];
    private readonly List<Job> goals = [];      // what each thread is on its way to
    private int workers, idle;
    private bool closed;

    public Task<Picture?> Get(MediaInfo video, PictureRequest request, CancellationToken cancel)
    {
        var job = new Job(video, request, new(TaskCreationOptions.RunContinuationsAsynchronously), cancel);
        lock (waiting)
        {
            if (closed) return Task.FromResult<Picture?>(null);
            waiting.Add(job);
            if (idle > 0) Monitor.Pulse(waiting);
            else if (workers < Most)
            {
                workers++;
                new Thread(Work) { IsBackground = true, Name = "Pictures", Priority = ThreadPriority.BelowNormal }.Start();
            }
        }
        return job.Result.Task;
    }

    /// <summary>Null when there has been nothing to do for a while. The thread has to end then.</summary>
    private Job? Next(ref Job? goal)
    {
        lock (waiting)
        {
            while (true)
            {
                if (goal is not null) goals.Remove(goal);
                goal = null;
                if (closed) break;
                waiting.RemoveAll(GivenUp);
                if (Choose() is var (job, last))
                {
                    waiting.Remove(job);
                    goals.Add(goal = last);
                    if (idle > 0 && waiting.Count > 0) Monitor.Pulse(waiting);
                    return job;
                }
                idle++;
                var woken = Monitor.Wait(waiting, Rest);
                idle--;
                if (!woken && waiting.Count == 0) break;
            }
            workers--;
            return null;
        }
    }

    private static bool GivenUp(Job job)
    {
        if (!job.Cancel.IsCancellationRequested) return false;
        job.Result.TrySetCanceled(job.Cancel);
        return true;
    }

    /// <summary>
    /// The newest wish counts most. But getting to it means decoding everything since the last key picture, so whatever
    /// else is wanted from that stretch is taken along, the earliest first. No two threads work on the same stretch.
    /// </summary>
    private (Job Job, Job Goal)? Choose()
    {
        if (waiting.FindLast(j => !goals.Exists(g => Together(g, j))) is not { } goal) return null;
        return (waiting.Where(j => j.Request.Time <= goal.Request.Time && Together(j, goal)).MinBy(j => j.Request.Time)!, goal);
    }

    /// <summary>Whether two pictures can be decoded in one go, because there is no key picture between them.</summary>
    private static bool Together(Job a, Job b)
    {
        double from = Math.Min(a.Request.Time, b.Request.Time), length = Math.Abs(a.Request.Time - b.Request.Time);
        return a == b || a.Video == b.Video && length < 10 && a.Video.Frames.Key(from + length / 2, length / 2) is null;
    }

    private void Work()
    {
        using var desk = new Desk();
        Job? goal = null;
        while (Next(ref goal) is { } job)
        {
            try { job.Result.TrySetResult(Make(desk, job)); }
            catch (OperationCanceledException) { job.Result.TrySetCanceled(job.Cancel); }
            catch (Exception) { job.Result.TrySetResult(null); }
        }
    }

    private Picture? Make(Desk desk, Job job)
    {
        try { return desk.Make(gpus.Fast, job.Video, job.Request, job.Cancel); }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Either the graphics chip was reset, or it can't manage this video.
            desk.Dispose();
            return desk.Make(gpus.Slow, job.Video, job.Request, job.Cancel);
        }
    }

    public void Dispose()
    {
        lock (waiting)
        {
            closed = true;
            foreach (var job in waiting) job.Result.TrySetCanceled();
            waiting.Clear();
            Monitor.PulseAll(waiting);
        }
    }

    /// <summary>What one thread works with. The last video stays open, because the next picture is often from the same one.</summary>
    private sealed class Desk : IDisposable
    {
        private Gpu? used;
        private Painter? painter;
        private Canvas? canvas;
        private PictureReader? reader;
        private MediaInfo? open;

        public Picture? Make(Gpu gpu, MediaInfo video, PictureRequest request, CancellationToken cancel)
        {
            if (used != gpu) { Dispose(); used = gpu; }
            painter ??= new(gpu);
            if (open != video)
            {
                reader?.Dispose();
                reader = null;
                // These pictures are kept, so a wrong one would stay.
                reader = new(video, gpu, sure: true);
                open = video;
            }
            var time = Math.Clamp(request.Time, 0, video.Duration);
            var found = video.Frames.Key(time, request.Tolerance) is { } key ? reader!.At(key, 0, cancel) : reader!.At(time, request.Tolerance, cancel);
            if (found is null) return null;

            var scale = Math.Min(1, request.Width / (double)Math.Max(video.Width, video.Height));
            int width = Math.Max(1, (int)Math.Round(video.Width * scale)), height = Math.Max(1, (int)Math.Round(video.Height * scale));
            if (canvas is null || canvas.Width != width || canvas.Height != height)
            {
                canvas?.Dispose();
                canvas = new(gpu, width, height, whole: true);
            }
            var pixels = GC.AllocateUninitializedArray<byte>(width * height * 4);
            painter.Paint(found, reader.Turn, (0, 0, width, height), canvas);
            canvas.Read(pixels, width * 4);
            return new(width, height, pixels);
        }

        public void Dispose()
        {
            reader?.Dispose();
            canvas?.Dispose();
            painter?.Dispose();
            (reader, canvas, painter, open, used) = (null, null, null, null, null);
        }
    }
}
