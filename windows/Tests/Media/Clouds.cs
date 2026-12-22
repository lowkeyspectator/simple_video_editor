using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Principal;
using Windows.Security.Cryptography;
using Windows.Storage.Provider;
using Windows.Win32.UI.Shell;
using Windows.Win32.UI.Shell.PropertiesSystem;

namespace SimpleVideoEditor.Media.Tests;

/// <summary>Videos that are only in the cloud. The cloud is a folder of our own, made with the part of Windows that OneDrive uses, too.</summary>
internal static class Clouds
{
    public static async Task All(Engine engine)
    {
        await Check.Run("Facts about videos that are only in the cloud", Facts);
        await Check.Run("Facts about a cloud that Windows shows in its own windows", Shown);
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

    private static void Facts()
    {
        using var cloud = new CloudFolder();
        var film = Films.At(Film);
        Check.Note($"an ordinary file: {Look(film)}, length {Shell.Length(film)}, picture {Size(Shell.Picture(film, 320))}");
        Check.Note($"in the cloud: {Look(cloud.Add("one.mp4", film))}");
        foreach (var f in new DirectoryInfo(cloud.Folder).EnumerateFiles()) Check.Note($"in a list: marks {(int)f.Attributes:X}, {f.Length} bytes, changed {f.LastWriteTimeUtc:s} instead of {File.GetLastWriteTimeUtc(film):s}; {Asked(cloud)}");
        Questions(cloud, film);

        // Reading a little of a big one, first with the file still open, and then closed.
        cloud.Wait = 40;
        var part = cloud.Add("part.mp4", Big(48));
        using (var file = File.OpenRead(part))
        {
            file.ReadExactly(new byte[4096]);
            Thread.Sleep(500);
            Check.Note($"after reading 4096 bytes: {Look(part)}");
        }
        Thread.Sleep(1000);
        Check.Note($"a second after closing it: {Look(part)}; {Asked(cloud)}; stopped: {string.Join("; ", cloud.Stopped)}; trouble: {string.Join("; ", cloud.Trouble)}");

        // What tells about a change in the folder?
        var seen = new List<string>();
        using var marks = Watch(NotifyFilters.Attributes);
        using var rest = Watch(NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size);
        FileSystemWatcher Watch(NotifyFilters what)
        {
            var watcher = new FileSystemWatcher(cloud.Folder) { NotifyFilter = what };
            watcher.Created += (_, e) => { lock (seen) seen.Add($"{what}: {e.Name} is new"); };
            watcher.Changed += (_, e) => { lock (seen) seen.Add($"{what}: {e.Name} changed"); };
            watcher.EnableRaisingEvents = true;
            return watcher;
        }
        string Seen(string file) { Thread.Sleep(500); lock (seen) { var said = string.Join(", ", seen.Where(s => s.Contains(file)).GroupBy(s => s).Select(g => $"{g.Count()} times {g.Key}")); seen.Clear(); return said; } }
        cloud.Wait = 0;
        var watched = cloud.Add("watched.mp4", film);
        Check.Note($"when it was added: {Seen("watched")}");
        File.ReadAllBytes(watched);
        Check.Note($"when it was downloaded: {Seen("watched")}");
        CloudFolder.Empty(watched);
        Check.Note($"when it was emptied: {Seen("watched")}");
    }

    private static void Questions(CloudFolder cloud, string film)
    {
        foreach (var how in new[] { GETPROPERTYSTOREFLAGS.GPS_DEFAULT, GETPROPERTYSTOREFLAGS.GPS_FASTPROPERTIESONLY, GETPROPERTYSTOREFLAGS.GPS_BESTEFFORT, GETPROPERTYSTOREFLAGS.GPS_EXTRINSICPROPERTIES, GETPROPERTYSTOREFLAGS.GPS_EXTRINSICPROPERTIESONLY })
        {
            var file = cloud.Add($"length {how}.mp4", film);
            Check.Note($"length with {how}: {Shell.Length(file, how)}; {Asked(cloud)}");
        }
        foreach (var how in new[] { SIIGBF.SIIGBF_THUMBNAILONLY | SIIGBF.SIIGBF_INCACHEONLY, SIIGBF.SIIGBF_THUMBNAILONLY, SIIGBF.SIIGBF_THUMBNAILONLY | SIIGBF.SIIGBF_BIGGERSIZEOK })
        {
            var file = cloud.Add($"picture {(int)how}.mp4", film);
            Check.Note($"picture with {how}: {Size(Shell.Picture(file, 320, how))}; {Asked(cloud)}");
        }
        var learned = cloud.Add("learned.mp4", film);
        File.ReadAllBytes(learned);
        Check.Note($"once all of it was read: {Look(learned)}; {Asked(cloud)}");
        Check.Note($"length {Shell.Length(learned)}, picture {Size(Shell.Picture(learned, 320))}");
        Check.Note($"taken off the disk again: 0x{CloudFolder.Empty(learned):X}, {Look(learned)}");
        Check.Note($"length {Shell.Length(learned)}, picture {Size(Shell.Picture(learned, 320))}, a bigger one {Size(Shell.Picture(learned, 640))}; {Asked(cloud)}");
        foreach (var trouble in cloud.Trouble) Check.Note(trouble);
    }

    private static void Shown()
    {
        var id = $"SveTests!{WindowsIdentity.GetCurrent().User}!one";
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
            });
            Check.Note($"in the cloud: {Look(cloud.Add("one.mp4", Films.At(Film)))}");
            Questions(cloud, Films.At(Film));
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
        File.Delete(file);
        try { await engine.FetchAsync(file); Check.That(false, "a file that is gone was downloaded"); }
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
