using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Principal;
using Windows.Security.Cryptography;
using Windows.Storage.Provider;

namespace SimpleVideoEditor.Media.Tests;

/// <summary>Videos that are only in the cloud. The cloud is a folder of our own, made with the part of Windows that OneDrive uses, too.</summary>
internal static class Clouds
{
    public static async Task All(Engine engine)
    {
        await Check.Run("Facts about videos that are only in the cloud", Facts);
        await Check.Run("Notices when a video was downloaded, or taken off the disk", Watch);
        await Check.Run("Shows the picture that the cloud's own program has", () => Pictures(engine));
        foreach (var policy in Enum.GetValues<CloudFolder.Policy>())
        {
            await Check.Run($"Lists videos in the cloud without a download ({policy})", () => Library(engine, policy));
            await Check.Run($"Downloads a video and says how far it is ({policy})", () => Download(engine, policy));
            await Check.Run($"Stops a download, and goes on with it later ({policy})", () => Stop(engine, policy));
        }
        await Check.Run("Says why a download fails", () => Fail(engine));
        await Check.Run("Reads files that another kind of cloud keeps, and isn't fooled by old marks", () => Marks(engine));
    }

    private const string Film = "x264.mp4";

    private static string Look(string file)
    {
        var info = new FileInfo(file);
        return $"marks {(int)info.Attributes:X}, {Cloud.Stored(file)} of {info.Length} bytes are here, away: {Cloud.Away(info)}";
    }
    private static string Asked(CloudFolder cloud) => cloud.Take() is { Count: > 0 } list ? $"asked for {list.Count}: {string.Join("; ", list.Take(4))}" : "nothing asked for";
    private static string Size(Picture? picture) => picture is null ? "none" : $"{picture.Width}x{picture.Height}, number {Films.Number(picture)}";

    /// <summary>A file that is big enough to take its time.</summary>
    private static string Big(int megabytes)
    {
        var file = Path.Combine(Path.GetTempPath(), $"sve-big-{megabytes}.bin");
        if (!File.Exists(file)) File.WriteAllBytes(file, RandomNumberGenerator.GetBytes(megabytes << 20));
        return file;
    }

    /// <summary>What the engine relies on, and what Windows' own words leave open.</summary>
    private static void Facts()
    {
        using var cloud = new CloudFolder { Wait = 40 };
        Check.Note($"an ordinary file: {Look(Films.At(Film))}");
        // Reading a little of a big one, first with the file still open, and then closed.
        var part = cloud.Add("part.mp4", Big(48));
        Check.Note($"in the cloud: {Look(part)}");
        using (var file = File.OpenRead(part))
        {
            file.ReadExactly(new byte[4096]);
            Thread.Sleep(500);
            Check.Note($"after reading 4096 bytes: {Look(part)}");
        }
        Thread.Sleep(1000);
        Check.Note($"a second after closing it: {Look(part)}; {Asked(cloud)}; stopped: {string.Join("; ", cloud.Stopped)}");

        // How long after a download is the mark still there?
        cloud.Wait = 0;
        foreach (var (name, film) in new[] { ("small.mp4", Films.At(Film)), ("large.mp4", Big(48)) })
        {
            var file = cloud.Add(name, film);
            var watch = Stopwatch.StartNew();
            Cloud.Fetch(file, null, default);
            var took = watch.ElapsedMilliseconds;
            while (Cloud.Away(new(file)) && watch.ElapsedMilliseconds < took + 5000) Thread.Sleep(1);
            Check.Note($"{name}: downloaded in {took} ms, and {watch.ElapsedMilliseconds - took} ms later: {Look(file)}");
        }
    }

    /// <summary>The library learns from the folder that a video was downloaded, or taken off the disk again.</summary>
    private static void Watch()
    {
        using var cloud = new CloudFolder();
        var file = cloud.Add("watched.mp4", Films.At(Film));
        var changes = 0;
        using var watcher = new FileSystemWatcher(cloud.Folder) { NotifyFilter = NotifyFilters.Attributes };
        watcher.Changed += (_, _) => Interlocked.Increment(ref changes);
        watcher.EnableRaisingEvents = true;
        Cloud.Fetch(file, null, default);
        Check.That(SpinWait.SpinUntil(() => Volatile.Read(ref changes) > 0, 3000), "nothing was said about the download");
        Thread.Sleep(500);
        Interlocked.Exchange(ref changes, 0);
        Check.That(CloudFolder.Empty(file) == 0, "it couldn't be taken off the disk");
        Check.That(SpinWait.SpinUntil(() => Volatile.Read(ref changes) > 0, 3000), "nothing was said when it was taken off the disk");
    }

    /// <summary>OneDrive's own program gives Windows pictures of videos that aren't here. This one does the same.</summary>
    private static async Task Pictures(Engine engine)
    {
        var id = $"SveTests!{WindowsIdentity.GetCurrent().User}!one";
        using var pictures = new CloudPictures();
        try
        {
            using var cloud = new CloudFolder(register: folder =>
            {
                var about = new StorageProviderSyncRootInfo
                {
                    Id = id, Path = Windows.Storage.StorageFolder.GetFolderFromPathAsync(folder).AsTask().GetAwaiter().GetResult(), Version = "1",
                    DisplayNameResource = "simple_video_editor tests", IconResource = @"%SystemRoot%\system32\imageres.dll,-1043",
                    HydrationPolicy = StorageProviderHydrationPolicy.Progressive, PopulationPolicy = StorageProviderPopulationPolicy.AlwaysFull,
                    Context = CryptographicBuffer.ConvertStringToBinary("one", BinaryStringEncoding.Utf8),
                };
                try { StorageProviderSyncRootManager.Register(about); }
                catch (Exception e) { throw new NotHere($"Windows didn't take the folder: 0x{e.HResult:X8} {e.Message}"); }
                Check.Note(CloudPictures.Serve(id));
            });
            var file = cloud.Add("one.mp4", Films.At(Film));
            var watch = Stopwatch.StartNew();
            var picture = await engine.PictureAsync(new(file, 3, 480, 3));
            Check.Note($"{Size(picture)}, {watch.ElapsedMilliseconds} ms, the cloud's program was asked {pictures.Asked} times, length {await engine.LengthAsync(file)}");
            Check.That(picture is not null && Films.Number(picture) == CloudPictures.Number, "it isn't the picture from the cloud's program");
            var asked = Asked(cloud);
            Check.That(asked == "nothing asked for" && Cloud.Stored(file) == 0, asked);
        }
        finally
        {
            try { StorageProviderSyncRootManager.Unregister(id); }
            catch (Exception e) { Check.Note($"unregistering: {e.Message}"); }
        }
    }

    // MARK: What the engine does

    private static async Task Library(Engine engine, CloudFolder.Policy policy)
    {
        using var cloud = new CloudFolder(policy);
        foreach (var name in new[] { "x264.mp4", "x264.mkv", "x264.mov", "vp9.webm" })
        {
            var file = cloud.Add(name, Films.At(name));
            var info = new FileInfo(file);
            Check.That(engine.Away(info), $"{name} isn't said to be in the cloud");
            Check.That(new DirectoryInfo(cloud.Folder).EnumerateFiles(name).All(engine.Away), $"{name} isn't said to be in the cloud when it is listed");
            var watch = Stopwatch.StartNew();
            var length = await engine.LengthAsync(file);
            var first = watch.ElapsedMilliseconds;
            var picture = await engine.PictureAsync(new(file, 3, 480, 3, info.LastWriteTimeUtc));
            Check.Note($"{name}: length {length}, {first} ms, picture {Size(picture)}, {watch.ElapsedMilliseconds - first} ms");
            try { await engine.OpenAsync(file); Check.That(false, $"{name} was opened"); }
            catch (EditorException e) { Check.That(e.Message.Contains("only in the cloud"), e.Message); }
            Check.That(await engine.LengthAsync(file) == length, "another length the second time");
        }
        var asked = Asked(cloud);
        Check.That(asked == "nothing asked for", asked);
        foreach (var file in Directory.EnumerateFiles(cloud.Folder)) Check.That(Cloud.Stored(file) == 0, $"{Path.GetFileName(file)}: {Look(file)}");
    }

    private static async Task Download(Engine engine, CloudFolder.Policy policy)
    {
        using var cloud = new CloudFolder(policy) { Wait = 40 };
        var big = Big(48);
        var file = cloud.Add("big.mp4", big);
        var steps = new Steps();
        var watch = Stopwatch.StartNew();
        await engine.FetchAsync(file, steps);
        Check.Note($"{watch.ElapsedMilliseconds} ms, progress {steps}; {Asked(cloud)}");
        Check.That(steps.List.Count(p => p is > 0 and < 1) >= 3, "it hardly said how far it was");
        Check.That(steps.List.SequenceEqual(steps.List.Order()), "it went backwards");
        Check.That(!engine.Away(new(file)), $"still away: {Look(file)}");
        Check.That(SHA256.HashData(File.ReadAllBytes(file)).SequenceEqual(SHA256.HashData(File.ReadAllBytes(big))), "it isn't the same file");
        Check.That(cloud.Trouble.IsEmpty, string.Join("; ", cloud.Trouble));

        // A real video, after which everything is as usual.
        cloud.Wait = 0;
        var film = cloud.Add(Film, Films.At(Film));
        await engine.FetchAsync(film);
        cloud.Disconnect();         // whatever is missing now, nobody can deliver
        var video = await engine.OpenAsync(film);
        Check.Near(video.Duration, 20, 0.01, "length");
        Check.Near(await engine.LengthAsync(film) ?? 0, 20, 0.01, "length in the library");
        var picture = await engine.PictureAsync(new(film, 3, 640, 0));
        Check.That(picture is not null && Films.Number(picture) == 90, $"picture {Size(picture)}");

        // Later Windows needs the space for something else. The small pictures keep their last video open for two seconds.
        cloud.Connect();
        Check.That(!engine.Away(new(film)), "it is said to be away");
        watch.Restart();
        int? refused = null;
        while (refused is null)
        {
            try { refused = CloudFolder.Empty(film); }
            catch (IOException) when (watch.ElapsedMilliseconds < 5000) { await Task.Delay(50); }
        }
        Check.Note($"free after {watch.ElapsedMilliseconds} ms");
        Check.That(refused == 0, $"it couldn't be taken off the disk: 0x{refused:X}");
        Check.That(engine.Away(new(film)), $"nobody noticed that it is gone: {Look(film)}");
        cloud.Take();
        try { await engine.OpenAsync(film); Check.That(false, "it was opened"); }
        catch (EditorException e) { Check.That(e.Message.Contains("only in the cloud"), e.Message); }
        var again = Asked(cloud);
        Check.That(again == "nothing asked for", again);
    }

    private static async Task Stop(Engine engine, CloudFolder.Policy policy)
    {
        using var cloud = new CloudFolder(policy) { Wait = 100 };
        var big = Big(48);
        var file = cloud.Add("big.mp4", big);
        using var cancel = new CancellationTokenSource();
        var fetching = engine.FetchAsync(file, null, cancel.Token);
        await Task.Delay(1000);
        Check.That(cloud.Sent > 0 && cloud.Sent < new FileInfo(big).Length, $"{cloud.Sent} bytes after a second");
        var watch = Stopwatch.StartNew();
        cancel.Cancel();
        try { await fetching; Check.That(false, "it wasn't stopped"); }
        catch (OperationCanceledException) { }
        var ended = watch.ElapsedMilliseconds;
        Check.That(ended < 300, $"it took {ended} ms to stop");
        await Task.Delay(700);
        var sent = cloud.Sent;
        await Task.Delay(700);
        Check.That(cloud.Sent == sent, $"the cloud went on: {cloud.Sent - sent} bytes");
        Check.Note($"stopped after {ended} ms; the cloud was told: {string.Join("; ", cloud.Stopped)}; {Look(file)}; {Asked(cloud)}");
        Check.That(engine.Away(new(file)), "half a file was taken for a whole one");

        cloud.Wait = 40;
        var steps = new Steps();
        await engine.FetchAsync(file, steps);
        Check.Note($"later: progress {steps}; {Asked(cloud)}; sent {cloud.Sent} of {new FileInfo(big).Length} bytes in all");
        Check.That(!engine.Away(new(file)), $"still away: {Look(file)}");
        Check.That(SHA256.HashData(File.ReadAllBytes(file)).SequenceEqual(SHA256.HashData(File.ReadAllBytes(big))), "it isn't the same file");
        Check.That(cloud.Trouble.IsEmpty, string.Join("; ", cloud.Trouble));
    }

    private static async Task Fail(Engine engine)
    {
        using var cloud = new CloudFolder { Offline = true };
        var file = cloud.Add("My holidays.mp4", Films.At(Film));
        async Task Refused(string when)
        {
            var watch = Stopwatch.StartNew();
            try { await engine.FetchAsync(file); Check.That(false, $"{when}: downloaded"); }
            catch (EditorException e)
            {
                Check.Note($"{when}: {e.Message} ({watch.ElapsedMilliseconds} ms)");
                Check.That(e.Message.StartsWith("“My holidays” is only in the cloud, and can't be downloaded right now."), e.Message);
            }
        }
        await Refused("without a connection");
        cloud.Disconnect();
        await Refused("without the cloud's program");
        cloud.Offline = false;
        cloud.Connect();
        await engine.FetchAsync(file);
        Check.That(!engine.Away(new(file)), $"still away: {Look(file)}");
        // Whoever opens a file that is gone says so.
        File.Delete(file);
        await engine.FetchAsync(file);
        try { await engine.OpenAsync(file); Check.That(false, "a file that is gone was opened"); }
        catch (EditorException e) { Check.Note($"gone: {e.Message}"); }
    }

    private static async Task Marks(Engine engine)
    {
        var folder = Directory.CreateTempSubdirectory("sve-marks-").FullName;
        // An ordinary file whose mark is left over from another system.
        var old = Path.Combine(folder, "old.mp4");
        File.Copy(Films.At(Film), old);
        File.SetAttributes(old, FileAttributes.Offline);
        Check.Note($"an old mark: {Look(old)}");
        Check.That(!engine.Away(new(old)), "an ordinary file with an old mark is said to be in the cloud");
        Check.Near((await engine.OpenAsync(old)).Duration, 20, 0.01, "length");

        // Nothing of this one is stored, but Windows' own clouds know nothing about it.
        var other = Path.Combine(folder, "other.mp4");
        using (var file = File.Create(other)) file.SetLength(5 << 20);
        foreach (var how in new[] { $"sparse setflag \"{other}\"", $"sparse setrange \"{other}\" 0 {5 << 20}" })
        {
            using var tool = Process.Start(new ProcessStartInfo("fsutil", how) { RedirectStandardOutput = true, UseShellExecute = false })!;
            var said = await tool.StandardOutput.ReadToEndAsync();
            await tool.WaitForExitAsync();
            Check.That(tool.ExitCode == 0, said);
        }
        File.SetAttributes(other, FileAttributes.Offline);
        Check.Note($"nothing of it stored: {Look(other)}");
        Check.That(engine.Away(new(other)), "a file that isn't stored here is said to be here");
        await engine.FetchAsync(other);
        Check.That(!engine.Away(new(other)), "it would be downloaded again and again");
        Directory.Delete(folder, recursive: true);
    }

    /// <summary>Remembers what was reported, in order.</summary>
    private sealed class Steps : IProgress<double>
    {
        public List<double> List { get; } = [];
        public void Report(double value) { lock (List) List.Add(value); }
        public override string ToString() => string.Join(" ", List.Select(p => $"{p:P0}"));
    }
}
