namespace SimpleVideoEditor;

/// <summary>A video on its way from the cloud, because somebody wants to see, add or export it.</summary>
/// <param name="Number">Which of them it is, from 1, when several are needed.</param>
/// <param name="Bytes">How big it is.</param>
/// <param name="Progress">From 0 to 1. Stays at 0 when the cloud says nothing until the end.</param>
public sealed record Fetching(string Title, int Number, int Count, long Bytes, double Progress = 0);

// Videos that are only in the cloud. The library shows them without downloading anything.
public sealed partial class Editor
{
    /// <summary>What is being downloaded. Null while nothing is.</summary>
    public Fetching? Fetching { get; private set => Set(ref field, value); }

    private CancellationTokenSource? fetching;
    // One download after another, so that the one on screen is the one that goes on.
    private readonly SemaphoreSlim turn = new(1);

    /// <summary>Stops the download, and with it whatever needed it.</summary>
    public void StopFetching() => fetching?.Cancel();

    /// <summary>
    /// Downloads those of the files that are only in the cloud. Everything that needs whole videos comes through here first.
    /// Ends with an <see cref="OperationCanceledException"/> when the person doesn't want to wait for it.
    /// </summary>
    private async Task FetchAsync(IReadOnlyCollection<string> files, CancellationToken cancel = default)
    {
        if ((await Task.Run(() => Away(files), cancel)).Count == 0) return;
        await turn.WaitAsync(cancel);
        try
        {
            // The one before may have brought some of them.
            var away = await Task.Run(() => Away(files), cancel);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            fetching = stop;
            for (var i = 0; i < away.Count; i++)
            {
                var number = i + 1;
                Fetching = new(new ClipName(away[i].Name).Title, number, away.Count, away[i].Length);
                await media.FetchAsync(away[i].FullName, new Progress<double>(p => { if (Fetching is { } now && now.Number == number && fetching == stop) Fetching = now with { Progress = Math.Max(now.Progress, p) }; }), stop.Token);
            }
        }
        finally
        {
            fetching = null;
            Fetching = null;
            turn.Release();
            if (started && !closed) Refresh();      // the library still shows them as they were
        }
    }

    private List<FileInfo> Away(IEnumerable<string> files) => [.. files.Distinct(StringComparer.OrdinalIgnoreCase).Select(f => new FileInfo(f)).Where(media.Away)];
}
