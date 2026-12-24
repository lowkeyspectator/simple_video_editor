using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Graphics.Direct3D11;
using Windows.Win32.Graphics.Dxgi;
using Windows.Win32.Graphics.Dxgi.Common;

namespace SimpleVideoEditor.Media.Tests;

/// <summary>Plays videos the way the app does, and looks at every picture that goes to the screen, and at when it does.</summary>
internal static partial class PlayerTests
{
    public static async Task All(Engine engine)
    {
        await Check.Run("Player: what it costs", () => Costs(engine));
        await Check.Run("Player: the chip tells how long it takes", Measures);
        await Check.Run("Player: how the screen refreshes", Refreshes);
        await Check.Run("Player: opens videos", () => Opens(engine));
        await Check.Run("Player: finds exact pictures", () => Jumps(engine));
        await Check.Run("Player: follows a finger", () => Drags(engine));
        foreach (var (name, rate) in new[] { ("count30.mp4", 1.0), ("count30.mp4", 0.5), ("count30.mp4", 2.0), ("fast60.mp4", 1.0), ("ntsc.mp4", 1.0), ("uneven.mp4", 1.0) })
            await Check.Run($"Player: plays {name} at {rate}x", () => Plays(engine, name, rate));
        await Check.Run("Player: plays from textures", () => Plays(engine, "count30.mp4", 1, software => new(software, share: true)));
        await Check.Run("Player: keeps the rhythm of any screen", () => Evens(engine));
        await Check.Run("Player: keeps the rhythm of this screen", () => Fitting(engine));
        await Check.Run("Player: plays what is too much for this machine", () => Struggles(engine));
        await Check.Run("Player: plays parts as one", () => Parts(engine));
        await Check.Run("Player: pauses on the picture on screen", () => Pauses(engine));
        await Check.Run("Player: stops at the end", () => Ends(engine));
        await Check.Run("Player: keeps the screen on while it plays", () => Stays(engine));
        await Check.Run("Player: jumps while it plays", () => Leaps(engine));
        await Check.Run("Player: keeps its speed and its place", () => Orders(engine));
        await Check.Run("Player: does what was said last while it opens", () => Early(engine));
        await Check.Run("Player: opens and closes quickly", () => Hurries(engine));
        await Check.Run("Player: leaves nothing behind", () => Leaves(engine));
        await Check.Run("Player: fits any size", () => Fits(engine));
        await Check.Run("Player: changes the volume", () => Volumes(engine));
        await Check.Run("Player: leaves it to Windows to enlarge what is too much for the chip", () => Yields(engine));
        await Check.Run("Player: survives losing the graphics chip", () => Loses(engine));
        foreach (var mistake in Mistake.All) await Check.Run($"Player: doesn't go on showing {mistake.Name}", () => Recovers(engine, mistake));
        await Check.Run("Player: goes on when the chip's decoder gives up", () => Continues(engine));
        await Check.Run("Player: says what is wrong", () => Refuses(engine));
        await Check.Run("Player: never holds up the window", () => Window(engine));
        await Finishes(engine);
    }

    // MARK: Watching

    /// <summary>Something that went to the screen. Without a video everything was black.</summary>
    /// <param name="At">When, as the Stopwatch counts.</param>
    /// <param name="Time">When it is due, in the time of what is open.</param>
    /// <param name="Clock">What could be heard at that moment.</param>
    /// <param name="Video">Where two overlap, the one that comes. So are Left and Width.</param>
    /// <param name="On">Which parts are on, and when their pictures appear in their own files.</param>
    /// <param name="Size">Of what was painted.</param>
    /// <param name="Y">Where in there the row is that was kept.</param>
    private sealed record Sight(long At, double Time, double Clock, MediaInfo? Video, Tape Tape, int Row, double Left, double Width, (int Part, double Time)[] On, (int Width, int Height) Size, int Y)
    {
        public int Number
        {
            get
            {
                var row = Tape.Read(Row);
                var n = 0;
                for (var i = 0; i < 16; i++) n = n << 1 | (row[(int)(Left + Width * (i + 0.5) / 16) * 4 + 1] > 128 ? 1 : 0);
                return n;
            }
        }

        public bool Black
        {
            get
            {
                var row = Tape.Read(Row);
                for (var i = 0; i < row.Length; i++) if (i % 4 != 3 && row[i] > 3) return false;
                return true;
            }
        }
    }

    /// <summary>Keeps one row of every picture. That is enough to read its number, and takes next to no time.</summary>
    private sealed unsafe class Tape
    {
        private const int Room = 1500;
        private readonly Gpu gpu;
        private readonly int width;
        private readonly Com<ID3D11Texture2D> rows;
        private readonly Com<ID3D11DeviceContext> context;
        private readonly Com<ID3D11Multithread> gate;
        private int used;
        private byte[] seen = [];

        public Tape(Stage stage)
        {
            (gpu, width) = (stage.Gpu, stage.Drawn.Width);
            rows = gpu.Texture(width, Room, DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM, 0, readable: true);
            // References of its own, for when the player has let go of everything.
            context = gpu.Context.As<ID3D11DeviceContext>()!;
            gate = context.As<ID3D11Multithread>()!;
        }

        public bool Fits(Stage stage) => stage.Gpu == gpu && stage.Drawn.Width == width && used < Room;

        public int Record(Stage stage, int y)
        {
            using var back = stage.Back();
            var row = new D3D11_BOX { top = (uint)y, bottom = (uint)y + 1, right = (uint)width, back = 1 };
            context.Ptr->CopySubresourceRegion((ID3D11Resource*)rows.Ptr, 0, 0, (uint)used, 0, (ID3D11Resource*)back.Ptr, 0, &row);
            return used++;
        }

        /// <summary>One row: blue, green, red and alpha.</summary>
        public ReadOnlySpan<byte> Read(int row)
        {
            var bytes = width * 4;
            if (seen.Length < (row + 1) * bytes)
            {
                gate.Ptr->Enter();
                try
                {
                    seen = new byte[used * bytes];
                    context.Ptr->Map((ID3D11Resource*)rows.Ptr, 0, D3D11_MAP.D3D11_MAP_READ, 0, out var map);
                    fixed (byte* to = seen) Pixels.Copy((byte*)map.pData, (int)map.RowPitch, to, bytes, bytes, seen.Length / bytes);
                    context.Ptr->Unmap((ID3D11Resource*)rows.Ptr, 0);
                }
                finally { gate.Ptr->Leave(); }
            }
            return seen.AsSpan(row * bytes, bytes);
        }
    }

    /// <param name="At">When it went to the screen, as the Stopwatch counts.</param>
    /// <param name="Time">When it is due, in the time of what is open.</param>
    private sealed record Still(long At, double Time, Picture Picture);

    /// <summary>A player, and a note of everything that it puts on the screen.</summary>
    private sealed class Cinema : IDisposable
    {
        private readonly List<Sight> sights = [];
        private readonly List<Tape> tapes = [];
        public Player Player { get; }
        /// <summary>Keep the whole of the last picture, too.</summary>
        public bool Whole { get; set; }
        public Still? Newest { get; private set; }
        public Picture? Picture => Newest?.Picture;

        public Cinema(IMedia media, int width = 640, int height = 360, Func<bool, Gpu>? make = null)
        {
            Player = make is null ? new Player(media) : new Player(media, make);
            Player.Presenting = Note;
            if (width > 0) Player.Fit(width, height, 1);
        }

        private void Note(Stage stage)
        {
            var at = Stopwatch.GetTimestamp();
            var video = stage.Slides.LastOrDefault()?.Video;
            var (x, y, width, height) = video is null ? (0, 0, stage.Drawn.Width, stage.Drawn.Height) : Reel.Place(video, stage.Drawn, fill: false);
            var row = (int)(y + height / 8);
            // Before anybody can hear of it: whoever sees that something new is on may look at its picture at once.
            if (Whole) Newest = new(at, stage.Time, Copy(stage));
            lock (sights)
            {
                if (tapes.LastOrDefault() is not { } tape || !tape.Fits(stage)) tapes.Add(tape = new(stage));
                sights.Add(new(at, stage.Time, Player.Sound.At(at), video, tape, tape.Record(stage, row), x, width, [.. stage.Slides.Select(s => (s.Part, s.Picture.Time))], stage.Drawn, row));
            }
        }

        private static unsafe Picture Copy(Stage stage)
        {
            var (width, height) = stage.Drawn;
            using var back = stage.Back();
            using var copy = stage.Gpu.Texture(width, height, DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM, 0, readable: true);
            var pixels = new byte[width * height * 4];
            stage.Gpu.Context.Ptr->CopyResource((ID3D11Resource*)copy.Ptr, (ID3D11Resource*)back.Ptr);
            stage.Gpu.Context.Ptr->Map((ID3D11Resource*)copy.Ptr, 0, D3D11_MAP.D3D11_MAP_READ, 0, out var map);
            fixed (byte* to = pixels) Pixels.Copy((byte*)map.pData, (int)map.RowPitch, to, width * 4, width * 4, height);
            stage.Gpu.Context.Ptr->Unmap((ID3D11Resource*)copy.Ptr, 0);
            return new(width, height, pixels);
        }

        public IReadOnlyList<Sight> Sights { get { lock (sights) return [.. sights]; } }
        public Sight Last { get { lock (sights) return sights[^1]; } }
        public int Count { get { lock (sights) return sights.Count; } }

        public Task Open(MediaInfo video, double at = 0) => Player.OpenAsync([new(video.File, 0, video.Duration)], at, default);
        public Task Open(Programme show, double at = 0) => Player.OpenAsync(show.Arrangement, at, default);

        /// <summary>Waits until it stops by itself.</summary>
        public async Task Finish(double seconds)
        {
            var watch = Stopwatch.StartNew();
            while (Player.Playing && watch.Elapsed.TotalSeconds < seconds) await Task.Delay(5);
            Check.That(!Player.Playing, $"it still plays after {seconds:0.0} s");
        }

        public void Dispose() => Player.Dispose();
    }

    private static double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;

    private static async Task<MediaInfo> Film(Engine engine, string name) => await engine.OpenAsync(Films.At(name));

    private static Task<Programme> Programme(Engine engine, params Part[] parts) => Programme(engine, new Arrangement(parts));

    private static async Task<Programme> Programme(Engine engine, Arrangement all)
    {
        var files = new Dictionary<string, MediaInfo>();
        foreach (var part in all.Parts) files[part.File] = await engine.OpenAsync(part.File);
        return new(all, files);
    }

    /// <summary>Every picture that should be seen from a moment on: when it is due, and the number in it.</summary>
    private static List<(double Time, int Number)> Wanted(Programme show, double from = 0)
    {
        var all = new List<(double Time, int Number)>();
        for (var p = 0; p < show.Parts.Count; p++)
        {
            var (part, video) = (show.Parts[p], show.Video(p));
            for (var i = video.Frames.Index(part.Start); i < video.Frames.Count && video.Frames.At(i) < part.End - 0.003; i++)
                all.Add((show.TimeAt(p, video.Frames.At(i)), Films.NumberAt(video, i)));
        }
        return all[Math.Max(0, all.FindLastIndex(w => w.Time <= from + 0.0005))..];
    }

    /// <summary>
    /// When the screen refreshed. Somebody watches that all the time, because the machines that run this have no real
    /// screen, and Windows leaves out more refreshes at one time than at another. Nobody can show a picture then.
    /// </summary>
    private static readonly List<long> refreshes = [];

    /// <summary>How long it took from one refresh to the next on average, in seconds.</summary>
    private static double Pace(long from, long until)
    {
        lock (refreshes)
        {
            var count = refreshes.Count(t => t > from && t <= until);
            return count < 10 ? 1 / 60.0 : Stopwatch.GetElapsedTime(from, until).TotalSeconds / count;
        }
    }

    /// <summary>How many pictures nobody could have shown, because the screen didn't refresh while it was their turn.</summary>
    private static int Impossible(List<Sight> seen, List<(double Time, int Number)> wanted, double rate)
    {
        List<long> times;
        lock (refreshes) times = [.. refreshes.Where(t => t > seen[0].At && t <= seen[^1].At)];
        int k = 0, last = -1, count = 0;
        foreach (var t in times)
        {
            while (k + 1 < seen.Count && seen[k + 1].At <= t) k++;
            var time = seen[k].Clock + (t - seen[k].At) / (double)Stopwatch.Frequency * rate;
            var i = wanted.FindLastIndex(w => w.Time <= time);
            if (last >= 0 && i > last) count += i - last - 1;
            last = Math.Max(last, i);
        }
        return count;
    }

    /// <summary>Compares what was seen with what should have been, and tells how punctual it was.</summary>
    /// <param name="missing">How many of the pictures may be left out, from 0 to 1, apart from those that are up for hardly longer than a refresh.</param>
    private static void Judge(IEnumerable<Sight> sights, List<(double Time, int Number)> wanted, double rate, double missing = 0.03, double late = 20)
    {
        // The same one can come again, after another size for example.
        var seen = new List<(Sight Sight, int Number)>();
        foreach (var s in sights.Where(s => s.Video is not null))
            if (s.Number is var n && (seen.Count == 0 || seen[^1].Number != n || Math.Abs(seen[^1].Sight.Time - s.Time) > 0.001)) seen.Add((s, n));
        int next = 0, left = 0;
        var wrong = new List<string>();
        var holes = new List<string>();
        foreach (var (s, n) in seen)
        {
            var i = wanted.FindIndex(next, w => Math.Abs(w.Time - s.Time) < 0.0015);
            if (i < 0 || wanted[i].Number != n) { wrong.Add($"#{n} at {s.Time:0.000}{(i < 0 ? "" : $" instead of #{wanted[i].Number}")}"); continue; }
            if (i > next) holes.Add($"{i - next} before {s.Time:0.000}");
            left += i - next;
            next = i + 1;
        }
        Check.That(wrong.Count == 0, $"{wrong.Count} of {seen.Count} are wrong: {string.Join(", ", wrong.Take(8))}");
        Check.That(seen.Count > 5, $"only {seen.Count} pictures were seen");
        if (seen.Count < 6) return;
        var pace = Pace(seen[0].Sight.At, seen[^1].Sight.At);
        // When pictures come as often as refreshes, some of them come just at the wrong moment.
        var fleeting = wanted.Take(next).Zip(wanted.Skip(1)).Count(w => (w.Second.Time - w.First.Time) / rate / pace < 1.5);
        // The first one was there before the sound.
        var impossible = Impossible([.. seen.Skip(1).Select(s => s.Sight)], wanted, rate);
        var fine = missing * next + 0.1 * fleeting + impossible;
        Check.That(left <= fine, $"{left} of {next} pictures were left out instead of {fine:0}, and {impossible} had to be, because the screen didn't refresh: {string.Join(", ", holes.Take(12))}");

        var off = seen.Skip(1).Select(s => (s.Sight.Clock - s.Sight.Time) / rate * 1000).ToList();
        var rhythm = seen.Skip(1).Zip(seen.Skip(2)).Select(p => Ms(p.Second.Sight.At - p.First.Sight.At) - (p.Second.Sight.Time - p.First.Sight.Time) / rate * 1000).ToList();
        var order = off.Order().ToList();
        Check.Note($"{seen.Count} pictures, {left} left out, and {impossible} had to be, because the screen didn't refresh; handed to Windows {-off.Average():0.0} ms before they are due, 5% less than {-order[(int)(order.Count * 0.95)]:0.0}, 5% more than {-order[order.Count / 20]:0.0}, from {-order[^1]:0.0} to {-order[0]:0.0}; " +
            $"the rhythm is {Math.Sqrt(rhythm.Average(r => r * r)):0.0} ms off, {rhythm.Max(Math.Abs):0.0} at most; the screen refreshed every {pace * 1000:0.0} ms");
        Check.That(order[order.Count / 20] > -60, $"5% come more than {-order[order.Count / 20]:0} ms too early");
        Check.That(order[(int)(order.Count * 0.95)] < late, $"5% come more than {order[(int)(order.Count * 0.95)]:0} ms too late");
    }

    // MARK: Checks

    private static async Task Refreshes()
    {
        var beat = new Beat();
        beat.Look();
        new Thread(() =>
        {
            while (true)
            {
                var time = beat.Wait();
                lock (refreshes) refreshes.Add(time);
            }
        }) { IsBackground = true, Priority = ThreadPriority.AboveNormal }.Start();
        await Task.Delay(3500);
        List<long> times;
        lock (refreshes) times = [.. refreshes.Skip(1)];
        var gaps = times.Zip(times.Skip(1)).Select(p => Ms(p.Second - p.First)).Order().ToList();
        Check.Note($"Windows says {Stopwatch.Frequency / (double)beat.Length:0.00} refreshes a second. Waiting for one takes {gaps.Average():0.00} ms on average, 90% from {gaps[10]:0.00} to {gaps[^10]:0.00}, {gaps[^1]:0.00} at most");
        Check.That(gaps.Average() is > 1.5 and < 40, "that is no refresh");
    }

    /// <summary>
    /// Where the processor's time goes, in milliseconds or in percent of one of its cores. Playing should cost no more
    /// than decoding, painting what is new and waiting for the next refresh.
    /// </summary>
    private static async Task Costs(Engine engine)
    {
        using var gpu = new Gpu();
        var about = gpu.About();
        Check.Note($"{gpu.Name} (maker {about.VendorId:x}, kind {about.DeviceId:x}) counts as {(gpu.Real ? "a" : "no")} graphics chip");
        // Its name is the same in every language. In the app, this decides who enlarges the first pictures.
        Check.That(gpu.Real != (gpu.Name == "Microsoft Basic Render Driver"), "Windows' stand-in isn't recognised");
        // The player does this while nobody is waiting. Otherwise a video would stand still for so long at a clip of another kind.
        var ready = new[] { "EASY", "EASY BIGGER", "" }.Select(only =>
        {
            var start = Stopwatch.GetTimestamp();
            Painter.Compile("Whole", "ps_4_0", only);
            return Ms(Stopwatch.GetTimestamp() - start);
        }).ToList();
        Check.Note($"to get the shaders ready takes {string.Join(", ", ready.Select(r => $"{r:0}"))} ms");
        using (var painter = new Painter(gpu))
        {
            var steps = 0;
            while (steps < 9 && painter.Warm()) steps++;
            Check.That(steps == 3, $"it takes {steps} steps to get ready");
        }
        foreach (var name in new[] { "x264.mp4", "big.mp4" })
        {
            var video = await Film(engine, name);
            using (var reader = new PictureReader(video, gpu))
            {
                var picture = reader.At(2)!;
                var costs = new List<string>();
                foreach (var size in new (int Width, int Height)[] { (640, 360), (1280, 720), (1920, 1080) })
                {
                    using var painter = new Painter(gpu);
                    using var canvas = new Canvas(gpu, size.Width, size.Height, whole: true);
                    var bytes = new byte[size.Width * size.Height * 4];
                    Again(2);
                    var (work, start) = (Worked, Stopwatch.GetTimestamp());
                    Again(10);
                    costs.Add($"{size.Width}x{size.Height} {(Worked - work) * 100:0.0} ({Ms(Stopwatch.GetTimestamp() - start) / 10:0.0})");

                    // Reading it waits until everything is painted.
                    void Again(int times)
                    {
                        for (var i = 0; i < times; i++) painter.Paint(picture, 0, Reel.Place(video, size, fill: false), canvas);
                        canvas.Read(bytes, size.Width * 4);
                    }
                }
                Check.Note($"{name}, {video.Width}x{video.Height}, in ms of processor time (and of waiting) for a picture: to paint it {string.Join(", ", costs)}");
            }
            Check.Note($"to decode it with as many threads as Windows likes {Decode(video.File, 0)}, 1 {Decode(video.File, 1)}, 2 {Decode(video.File, 2)}, 4 {Decode(video.File, 4)}");

            // With a graphics chip the player tries to enlarge the pictures itself. Without one it leaves that to Windows at once.
            if (video.Width < 1920)
            {
                var much = Load(engine, video, "enlarging every picture itself", software => new(software) { Real = true, Patience = 1e9 });
                var little = Load(engine, video, "if Windows' stand-in is taken for a graphics chip", software => new(software) { Real = true });
                Check.That(little < much / 2, "it goes on enlarging pictures although that is too much");
            }
            Load(engine, video, "as in the app", software => new(software));
        }
        // Half of the time, one of these gives way to the next.
        var parts = Enumerable.Range(1, 6).Select(i => new Part(Films.At("x264.mp4"), 2.5 * i, 2.5 * i + 1.5)).ToList();
        foreach (var fade in new[] { Fade.None, Fade.Black, Fade.Crossfade })
            Load(engine, await Film(engine, "x264.mp4"), $"as in the app, six parts with {(fade == Fade.None ? "cuts" : fade == Fade.Black ? "fades through black" : "crossfades")}", software => new(software), new(parts, fade));
    }

    /// <summary>What it takes to show a video on the whole screen: for this program, and for the PC, because Windows has work with it as well.</summary>
    /// <param name="all">Parts of that video, instead of all of it.</param>
    /// <returns>For this program while it plays.</returns>
    private static double Load(Engine engine, MediaInfo video, string how, Func<bool, Gpu> make, Arrangement? all = null)
    {
        const int width = 1920, height = 1080;
        // The first window here makes the screen this large. Doing it first means the player isn't rebuilt while it is paused.
        Display.Enlarge(width, height);
        using var cinema = new Cinema(engine, width, height, make);
        cinema.Player.OpenAsync(all ?? new([new(video.File, 0, video.Duration)]), 2, default).GetAwaiter().GetResult();
        using var window = new Display(cinema.Player.SwapChain, width, height);
        window.Rest(500);
        var paused = Measure(1000);
        cinema.Player.Play(1);
        window.Rest(300);
        var playing = Measure(2500);
        Check.Note($"on a screen of {Display.Size.Width}x{Display.Size.Height}, {how}: playing takes {playing.Own:0} % of a core and {playing.All:0} % with all that Windows does, for {playing.Drawn:0.0} pictures a second; a pause takes {paused.Own:0} % and {paused.All:0} %, for {paused.Drawn:0.0}");
        Check.That(paused.Drawn == 0, "it draws while it is paused");
        // While one part gives way to another, their pictures can come at different times.
        Check.That(playing.Drawn < video.Frames.Rate * (all is { Plain: false } ? 1.6 : 1) + 1, "it draws more often than there are pictures");
        return playing.Own;

        (double Own, double All, double Drawn) Measure(int time)
        {
            var (before, own, all, start) = (cinema.Count, Worked, Display.Busy, Stopwatch.GetTimestamp());
            window.Rest(time);
            var seconds = Stopwatch.GetElapsedTime(start).TotalSeconds;
            return ((Worked - own) / seconds * 100, (Display.Busy - all) / seconds * 100, (cinema.Count - before) / seconds);
        }
    }

    /// <summary>A window for the player's pictures, so that Windows has the same work with them as in the app. For one thread.</summary>
    private sealed unsafe class Display : IDisposable
    {
        [DllImport("user32", CharSet = CharSet.Unicode)] private static extern nint CreateWindowExW(uint more, string kind, string? name, uint style, int x, int y, int width, int height, nint parent, nint menu, nint program, nint extra);
        [DllImport("user32")] private static extern int DestroyWindow(nint window);
        [DllImport("user32")] private static extern int PeekMessageW(void* message, nint window, uint first, uint last, uint remove);
        [DllImport("user32")] private static extern nint DispatchMessageW(void* message);
        [DllImport("user32")] private static extern int GetSystemMetrics(int what);
        [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int EnumDisplaySettingsW(string? screen, int index, void* mode);
        [DllImport("user32")] private static extern int ChangeDisplaySettingsW(void* mode, uint how);
        [DllImport("kernel32")] private static extern int GetSystemTimes(long* idle, long* kernel, long* user);
        [DllImport("dcomp")] private static extern int DCompositionCreateDevice2(void* gpu, Guid* kind, void** made);

        private readonly nint window;
        private readonly void* device, target, visual;

        public static (int Width, int Height) Size => (GetSystemMetrics(0), GetSystemMetrics(1));

        /// <summary>What all processors of the PC have done so far, in seconds of one core.</summary>
        public static double Busy
        {
            get
            {
                long idle, kernel, user;
                GetSystemTimes(&idle, &kernel, &user);
                return (kernel + user - idle) / 1e7;    // idling counts as the kernel's work
            }
        }

        public Display(nint chain, int width, int height)
        {
            Enlarge(width, height);
            // In front of everything else, without a frame, and without a surface of its own.
            window = CreateWindowExW(0x08200088, "STATIC", null, 0x90000000, 0, 0, width, height, 0, 0, 0, 0);
            Guid kind = new("c37ea93a-e7aa-450d-b16f-9746cb0407f3");
            void* made;
            Marshal.ThrowExceptionForHR(DCompositionCreateDevice2(null, &kind, &made));
            device = made;
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<void*, nint, int, void**, int>)(*(void***)device)[6])(device, window, 1, &made));
            target = made;
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<void*, void**, int>)(*(void***)device)[7])(device, &made));
            visual = made;
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<void*, nint, int>)(*(void***)visual)[15])(visual, chain));
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<void*, void*, int>)(*(void***)target)[3])(target, visual));
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<void*, int>)(*(void***)device)[3])(device));
        }

        /// <summary>GitHub's machines begin with a small screen. Windows goes back to that when this program ends.</summary>
        public static void Enlarge(int width, int height)
        {
            if (Size.Width >= width && Size.Height >= height) return;
            // A DEVMODEW, of which only the size matters.
            var mode = stackalloc byte[220];
            new Span<byte>(mode, 220).Clear();
            *(ushort*)(mode + 68) = 220;
            if (EnumDisplaySettingsW(null, -1, mode) == 0) return;
            *(uint*)(mode + 72) = 0x180000;
            *(int*)(mode + 172) = width;
            *(int*)(mode + 176) = height;
            ChangeDisplaySettingsW(mode, 4);
            Thread.Sleep(1500);
        }

        /// <summary>Lets time pass. Windows expects an answer from every window now and then.</summary>
        public void Rest(int time)
        {
            var watch = Stopwatch.StartNew();
            var message = stackalloc byte[48];
            while (watch.ElapsedMilliseconds < time)
            {
                while (PeekMessageW(message, 0, 0, 0, 1) != 0) DispatchMessageW(message);
                Thread.Sleep(10);
            }
        }

        public void Dispose()
        {
            foreach (var thing in new[] { (nint)visual, (nint)target, (nint)device }) if (thing != 0) Marshal.Release(thing);
            DestroyWindow(window);
        }
    }

    /// <summary>In seconds of one core, for all of this program.</summary>
    private static double Worked => Environment.CpuUsage.TotalTime.TotalSeconds;

    /// <summary>What decoding takes when nothing else happens.</summary>
    private static unsafe string Decode(string file, uint threads)
    {
        using var reader = Mf.Open(file);
        Mf.Only(reader, Mf.Video);
        using var type = Mf.Type(PInvoke.MFMediaType_Video, PInvoke.MFVideoFormat_NV12);
        reader.Ptr->SetCurrentMediaType(Mf.Video, type);
        if (threads > 0)
        {
            Guid codec = new("901db4c7-31ce-41a2-85dc-8fa0bf41b8da"), workers = new("9561c3e8-ea9e-4435-9b1e-a93e691894d8"), none = default;
            void* decoder;
            reader.Ptr->GetServiceForStream(Mf.Video, &none, &codec, &decoder);
            var value = stackalloc long[3];
            (value[0], value[1]) = (3, threads);
            var result = ((delegate* unmanaged[Stdcall]<void*, Guid*, void*, int>)(*(void***)decoder)[9])(decoder, &workers, value);
            ((delegate* unmanaged[Stdcall]<void*, uint>)(*(void***)decoder)[2])(decoder);
            if (result < 0) return $"0x{result:X8}";
        }
        Mf.Read(reader, Mf.Video, out _, out _)?.Dispose();
        var (work, start) = (Worked, Stopwatch.GetTimestamp());
        var count = 0;
        for (; count < 200 && Mf.Read(reader, Mf.Video, out _, out _) is { } picture; count++) picture.Dispose();
        return $"{(Worked - work) * 1000 / count:0.0} ({Ms(Stopwatch.GetTimestamp() - start) / count:0.0})";
    }

    private static async Task Opens(Engine engine)
    {
        using var cinema = new Cinema(engine);
        var chains = new ConcurrentQueue<nint>();
        cinema.Player.Screen += chains.Enqueue;
        foreach (var name in new[] { "x264.mp4", "count30.mp4", "rotated.mp4", "tall.mp4", "big.mp4", "trimmed.mp4", "late.mp4", "uneven.mp4", "silent.mp4", "opengop.mp4", "x264.mkv", "hevc.mp4", "hdr.mp4", "x264.mp4" })
        {
            MediaInfo video;
            try { video = await Film(engine, name); }
            catch (MissingCodecException) { Check.Note($"{name}: no decoder here"); continue; }
            var i = video.Frames.Count / 3;
            var start = Stopwatch.GetTimestamp();
            await cinema.Open(video, video.Frames.At(i));
            var took = Ms(Stopwatch.GetTimestamp() - start);
            var last = cinema.Last;
            Check.Note($"{name}: {took:0} ms");
            Check.That(last.Number == Films.NumberAt(video, i), $"{name}: #{last.Number} instead of #{Films.NumberAt(video, i)}");
            Check.Near(cinema.Player.Time, video.Frames.At(i), 1e-6, $"{name}: time");
            Check.That(!cinema.Player.Playing, "it plays by itself");
        }
        Check.That(chains.Count == 1 && chains.First() == cinema.Player.SwapChain && chains.First() != 0, $"{chains.Count} swap chains were announced");
    }

    private static async Task Jumps(Engine engine)
    {
        foreach (var name in new[] { "x264.mp4", "big.mp4", "rotated.mp4" })
        {
            var video = await Film(engine, name);
            using var cinema = new Cinema(engine, 960, 540);
            await cinema.Open(video);
            var chance = new Random(3);
            var jumps = new List<double>();
            var signs = new List<double>();
            for (var i = 0; i < 40; i++)
            {
                var n = chance.Next(video.Frames.Count);
                double from = video.Frames.At(n), to = n + 1 < video.Frames.Count ? video.Frames.At(n + 1) : video.Duration;
                var time = (i % 3) switch { 0 => from, 1 => from + (to - from) / 2, _ => from + (to - from) * 0.8 };
                jumps.Add(await Go(n, time));
                Check.Near(cinema.Player.Time, time, 1e-6, "time");
            }
            var first = signs.ToList();
            // Then picture by picture.
            var at = video.Frames.Count / 2;
            await Go(at, video.Frames.At(at));
            var ahead = new List<double>();
            for (var i = 1; i <= 30; i++) ahead.Add(await Go(at + i, video.Frames.At(at + i)));
            var back = new List<double>();
            for (var i = 29; i >= 0; i--) back.Add(await Go(at + i, video.Frames.At(at + i)));
            // The further the last key picture is away, the longer it takes to go back. In these videos that is at the end.
            var late = new List<double>();
            for (var i = video.Frames.Count - 1; late.Count < 9; i--) late.Add(await Go(i, video.Frames.At(i)));
            Check.Note($"{name}: 40 jumps take {jumps.Average():0} ms on average, {jumps.Max():0} at most, and something nearer is there after {first.Average():0} ms, {first.Max():0} at most; a step ahead {ahead.Average():0.0} ms, back {back.Average():0} ms, {back.Max():0} at most, and {late.Skip(1).Average():0} ms at the end of the video");

            async Task<double> Go(int n, double time)
            {
                var before = cinema.Count - 1;
                var start = Stopwatch.GetTimestamp();
                await cinema.Player.SeekAsync(time);
                var took = Ms(Stopwatch.GetTimestamp() - start);
                // When it takes long, some pictures on the way are shown. Each has to be nearer than the one before, and none comes twice.
                var way = cinema.Sights.Skip(before).ToList();
                signs.Add(Ms(way[1].At - start));
                var far = way.Select(s => Math.Abs(s.Time - video.Frames.At(n))).ToList();
                Check.That(far[1] <= far[0] + 1e-6 && far.Skip(1).Zip(far.Skip(2)).All(f => f.Second < f.First - 1e-6), $"{name}: on the way to {time:0.000} it was {string.Join(" ", far.Select(f => $"{f:0.000}"))} away");
                var number = cinema.Last.Number;
                Check.That(number == Films.NumberAt(video, n), $"{name}: #{number} instead of #{Films.NumberAt(video, n)} at {time:0.0000}");
                return took;
            }
        }
    }

    private static async Task Drags(Engine engine)
    {
        foreach (var name in new[] { "x264.mp4", "big.mp4" })
        {
            var video = await Film(engine, name);
            using var cinema = new Cinema(engine, 960, 540);
            await cinema.Open(video);
            // The editor asks for one picture at a time, and then for the newest place.
            foreach (var slack in new[] { 1.0, 0.0 })
            {
                var (before, found) = (cinema.Count, 0);
                var watch = Stopwatch.StartNew();
                for (; watch.Elapsed.TotalSeconds < 1.5; found++)
                {
                    var time = watch.Elapsed.TotalSeconds / 1.5 * (video.Duration - 0.1);
                    await cinema.Player.SeekAsync(slack > 0 && video.Frames.Key(time, slack) is { } key ? key : time);
                }
                Check.Note($"{name}: {(cinema.Count - before) / 1.5:0} pictures a second, {found / 1.5:0} of them {(slack > 0 ? "near ones that appear at once" : "exact ones")}");
            }
            // Even without waiting for any of them, the last one counts.
            var all = Enumerable.Range(1, 300).Select(i => cinema.Player.SeekAsync(i * 0.03)).ToList();
            await Task.WhenAll(all);
            Check.That(cinema.Last.Number == Films.NumberAt(video, video.Frames.Index(9)), $"{name}: #{cinema.Last.Number} instead of the picture at 9 s");
        }
    }

    private static async Task Plays(Engine engine, string name, double rate, Func<bool, Gpu>? make = null)
    {
        var video = await Film(engine, name);
        using var cinema = new Cinema(engine, make: make);
        await cinema.Open(video, 1);
        cinema.Player.Play(rate);
        await Task.Delay(4000);
        var time = cinema.Player.Time;
        cinema.Player.Pause();
        await Task.Delay(60);
        Check.That(time > 1 + 3.4 * rate && time < 1 + 4.3 * rate, $"after four seconds it is at {time:0.00}");
        Judge(cinema.Sights, Wanted(await Programme(engine, new Part(video.File, 0, video.Duration)), 1), rate);
    }

    /// <summary>
    /// Trembling clocks must not make a picture come with one refresh too few or too many when it is due right at one of
    /// them. That can happen on screens that refresh a whole number of times for every picture. The machines that run this
    /// have no such screen, so the refreshes are made up here.
    /// </summary>
    private static async Task Evens(Engine engine)
    {
        using var gpu = new Gpu(software: true);
        foreach (var (name, pace, rate, screen) in new (string, double, double, double)[]
        {
            ("count30.mp4", 1, 1, 60), ("count30.mp4", 1, 2, 60), ("count30.mp4", 1, 0.5, 60), ("count30.mp4", 0.5, 1, 60), ("count30.mp4", 1, 1, 120), ("fast60.mp4", 1, 1, 60), ("fast60.mp4", 1, 1, 120),
            ("uneven.mp4", 1, 1, 60), ("ntsc.mp4", 1, 1, 60), ("count30.mp4", 1, 1, 75), ("count30.mp4", 1, 1, 144),
        })
        {
            var video = await Film(engine, name);
            var show = await Programme(engine, new Part(video.File, 0, video.Duration, pace));
            double step = rate / screen, each = Up(0);
            var fits = Math.Abs(each - Math.Round(each)) < 0.05;
            var uneven = new List<int>();
            foreach (var keeps in new[] { false, true })
            {
                using var projector = new Projector(gpu, show, plain: true);
                projector.Find(0, default);
                projector.Prepare(0, rate, default);
                var chance = new Random(6);
                var shown = projector.Slides;
                // The first refresh comes exactly when the second picture is due.
                var first = show.TimeAt(0, video.Frames.At(1) - 0.002);
                int came = -(int)Math.Round(each), count = 0, wrong = 0;
                double most = 0;
                for (var k = 0; first + k * step < 8; k++)
                {
                    var time = first + (k + 0.2 * chance.NextDouble() - 0.1) * step;
                    var place = keeps ? projector.Even(time, step, k - came) : time;
                    most = Math.Max(most, Math.Abs(place - time) / step);
                    projector.Follow(place, default);
                    projector.Prepare(place, rate, default);
                    while (projector.Behind(place)) { projector.Follow(place, default); projector.Prepare(place, rate, default); }
                    if (projector.Slides == shown) continue;
                    int before = video.Frames.Index(shown[0].Picture.Time), after = video.Frames.Index(projector.Slides[0].Picture.Time);
                    if (after != before + 1 || fits && k - came != (int)Math.Round(Up(before))) wrong++;
                    (shown, came) = (projector.Slides, k);
                    count++;
                }
                uneven.Add(wrong);
                Check.That(count > 100, $"{name} at {rate}x on {screen} Hz: only {count} pictures");
                Check.That(fits ? most < 0.22 : most == 0, $"{name} at {rate}x on {screen} Hz: a picture is {most:0.00} refreshes off");
            }
            var what = $"{name}{(pace == 1 ? "" : " in slow motion")} at {rate}x on {screen} Hz";
            Check.Note(fits ? $"{what}: {uneven[0]} pictures are up too long or too short without the rule, and {uneven[1]} with it" : $"{what}: doesn't fit");
            // 29.97 pictures a second need one refresh more every 17 seconds. Where one refresh is one picture, it can only go wrong once.
            Check.That(uneven[1] <= (name == "ntsc.mp4" ? 1 : 0), $"{what}: {uneven[1]} pictures are up too long or too short");
            if (fits && each > 1.5) Check.That(uneven[0] > 3, $"{what}: this doesn't show anything, because it goes well anyway");

            double Up(int picture) => (video.Frames.At(picture + 1) - video.Frames.At(picture)) / pace / step;
        }
    }

    /// <summary>The same with the real screen and the real sound. Played a little faster, 30 pictures a second become half as many as it has refreshes.</summary>
    private static async Task Fitting(Engine engine)
    {
        var video = await Film(engine, "count30.mp4");
        var beat = new Beat();
        beat.Look();
        double length = beat.Length, rate = Stopwatch.Frequency / length / 60;
        using var cinema = new Cinema(engine);
        await cinema.Open(video);
        var counts = new List<string>();
        int all = 0, wrong = 0, shown = 0;
        // Each time the pictures are due at another moment between two refreshes.
        for (var i = 0; i < 6; i++)
        {
            await cinema.Player.SeekAsync(1 + 2.2 * i);
            var before = cinema.Count;
            cinema.Player.Play(rate);
            await Task.Delay(2000);
            cinema.Player.Pause();
            await Task.Delay(60);
            var seen = cinema.Sights.Skip(before).ToList();
            List<long> times;
            lock (refreshes) times = [.. refreshes];
            int count = 0, uneven = 0;
            foreach (var (a, b) in seen.Skip(5).Zip(seen.Skip(6)))
            {
                shown++;
                // Nobody can keep a rhythm where the screen loses it.
                var near = times.Where(t => t > a.At - 1.5 * length && t < b.At + 0.5 * length).ToList();
                if (near.Zip(near.Skip(1)).Any(p => p.Second - p.First > 1.4 * length)) continue;
                count++;
                if (Math.Abs((b.At - a.At) / length - 2) > 0.5) uneven++;
            }
            counts.Add($"{uneven} of {count}");
            (all, wrong) = (all + count, wrong + uneven);
        }
        Check.Note($"at {rate:0.000}x a picture is up for two refreshes, but not {string.Join(", ", counts)}");
        if (all * 3 < shown * 2) throw new NotHere("This screen doesn't keep its own rhythm.");
        Check.That(all > 60, $"only {all} pictures could be judged");
        Check.That(wrong <= 0.25 * all, $"{wrong} of {all} pictures are up too long or too short");
    }

    private static async Task Struggles(Engine engine)
    {
        var video = await Film(engine, "big.mp4");
        using var cinema = new Cinema(engine, 1920, 1080);
        await cinema.Open(video, 1);
        cinema.Player.Play(1);
        await Task.Delay(5000);
        cinema.Player.Pause();
        await Task.Delay(100);
        var sights = cinema.Sights;
        var gaps = sights.Skip(1).Zip(sights.Skip(2)).Select(p => Ms(p.Second.At - p.First.At)).ToList();
        Check.Note($"full HD at 60 a second: {sights.Count / 5} pictures a second, {gaps.Max():0} ms between two of them at most");
        Check.That(gaps.Max() < 500, "it stood still for a while");
        Judge(sights, Wanted(await Programme(engine, new Part(video.File, 0, video.Duration)), 1), 1, missing: 1, late: 400);
    }

    private static async Task Parts(Engine engine)
    {
        string x264 = Films.At("x264.mp4"), count = Films.At("count30.mp4"), fast = Films.At("fast60.mp4"), rotated = Films.At("rotated.mp4"), tall = Films.At("tall.mp4");
        Part[] parts = [new(x264, 2, 3.5), new(count, 6, 8, 2), new(fast, 1, 2, 1, 0.5), new(x264, 10, 10.5, 0.5), new(rotated, 3, 4), new(tall, 0, 0.7), new(x264, 3.5, 4.2), new(x264, 4.2, 5), new(x264, 5, 5.3), new(x264, 5.31, 5.6)];
        var show = await Programme(engine, parts);
        using var cinema = new Cinema(engine);
        await cinema.Player.OpenAsync(parts, 0, default);
        cinema.Player.Play(1);
        await cinema.Finish(show.Length + 2);
        Check.Near(cinema.Player.Time, show.Length, 1e-6, "time at the end");
        var sights = cinema.Sights;
        Judge(sights, Wanted(show), 1);
        var changes = Enumerable.Range(1, parts.Length - 1).Select(p => sights.FirstOrDefault(s => s.Video is not null && s.Time > show.Start(p) - 0.0005)).OfType<Sight>().Select(s => (s.Clock - s.Time) * 1000).ToList();
        Check.Note("the first picture of each part is handed over so many ms before it is due: " + string.Join(" ", changes.Select(c => $"{-c:0}")));
        Check.That(changes.All(c => c < 30), "a part begins too late");

        // Anywhere in it, and faster.
        foreach (var time in new[] { 7.1, 0.2, 3.4, 1.5, 2.5, 5.5, 4.0 })
        {
            await cinema.Player.SeekAsync(time);
            var wanted = Wanted(show, time)[0];
            Check.That(cinema.Last.Number == wanted.Number, $"#{cinema.Last.Number} instead of #{wanted.Number} at {time}");
        }
        await cinema.Player.SeekAsync(1);
        var before = cinema.Count - 1;
        cinema.Player.Play(1.5);
        await cinema.Finish(show.Length / 1.5 + 2);
        Judge(cinema.Sights.Skip(before), Wanted(show, 1), 1.5);
    }

    private static async Task Pauses(Engine engine)
    {
        var video = await Film(engine, "count30.mp4");
        using var cinema = new Cinema(engine);
        var changes = 0;
        cinema.Player.Changed += () => Interlocked.Increment(ref changes);
        await cinema.Open(video, 2);
        var chance = new Random(8);
        for (var i = 0; i < 12; i++)
        {
            cinema.Player.Play(1);
            Check.That(cinema.Player.Playing, "it doesn't play");
            await Task.Delay(chance.Next(20, 400));
            cinema.Player.Pause();
            var time = cinema.Player.Time;
            Check.That(!cinema.Player.Playing, "it still plays");
            await Task.Delay(60);
            var last = cinema.Last;
            Check.Near(time, last.Time, 1e-6, "the time after pausing, and that of the picture on screen");
            Check.Near(cinema.Player.Time, time, 1e-9, "the time a little later");
            await Task.Delay(60);
            Check.That(cinema.Last == last, "another picture came after pausing");
        }
        Check.That(changes == 24, $"{changes} changes were announced instead of 24");
        // Nothing may be left out or come twice, however often it was stopped.
        Judge(cinema.Sights, Wanted(await Programme(engine, new Part(video.File, 0, video.Duration)), 2), 1);
    }

    private static async Task Ends(Engine engine)
    {
        var video = await Film(engine, "x264.mp4");
        using var cinema = new Cinema(engine);
        var stopped = new TaskCompletionSource<(long, double)>(TaskCreationOptions.RunContinuationsAsynchronously);
        cinema.Player.Changed += () => { if (!cinema.Player.Playing) stopped.TrySetResult((Stopwatch.GetTimestamp(), cinema.Player.Time)); };
        await cinema.Player.OpenAsync([new(video.File, 18, video.Duration)], 1, default);
        var start = Stopwatch.GetTimestamp();
        cinema.Player.Play(1);
        var (at, time) = await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Check.Note($"it stopped {Ms(at - start):0} ms after it began");
        Check.That(Ms(at - start) is > 980 and < 1700, "that isn't the second that was left");
        Check.Near(time, video.Duration - 18, 1e-6, "time at the end");
        await Task.Delay(50);
        Check.That(cinema.Last.Number == 599, $"the last picture is #{cinema.Last.Number}");
        // Like the play button does it.
        var before = cinema.Count;
        _ = cinema.Player.SeekAsync(0);
        cinema.Player.Play(1);
        Check.That(cinema.Player.Playing, "it doesn't start over");
        await Task.Delay(1000);
        cinema.Player.Pause();
        await Task.Delay(60);
        Judge(cinema.Sights.Skip(before), Wanted(await Programme(engine, new Part(video.File, 18, video.Duration))), 1);
    }

    private static async Task Stays(Engine engine)
    {
        var video = await Film(engine, "count30.mp4");
        using var cinema = new Cinema(engine);
        await cinema.Open(video, 1);
        var early = Asked() ?? throw new NotHere("Windows only tells administrators what keeps the screen on.");
        Check.That(!early, "the screen is kept on before anything plays");
        cinema.Player.Play(1);
        await Task.Delay(300);
        Check.That(Asked() == true, "the screen may go dark while it plays");
        cinema.Player.Pause();
        await Task.Delay(300);
        Check.That(Asked() == false, "the screen is kept on during a pause");
        _ = cinema.Player.SeekAsync(video.Duration - 0.5);
        cinema.Player.Play(1);
        await cinema.Finish(5);
        await Task.Delay(300);
        Check.That(Asked() == false, "the screen is kept on after the end");

        // First comes everything that keeps the screen on, and after an empty line what keeps the PC itself awake.
        static bool? Asked()
        {
            using var ask = Process.Start(new ProcessStartInfo("powercfg", "/requests") { RedirectStandardOutput = true })!;
            var said = ask.StandardOutput.ReadToEnd().ReplaceLineEndings("\n").Trim();
            ask.WaitForExit();
            if (ask.ExitCode != 0) return null;
            var screen = said.Split("\n\n")[0];
            Check.Note(screen.Replace("\n", " | "));
            return screen.Contains("Playing a video");
        }
    }

    private static async Task Leaps(Engine engine)
    {
        var video = await Film(engine, "count30.mp4");
        using var cinema = new Cinema(engine);
        await cinema.Open(video);
        cinema.Player.Play(2);
        var chance = new Random(4);
        var took = new List<double>();
        for (var i = 0; i < 12; i++)
        {
            await Task.Delay(200);
            var n = chance.Next(500);
            var before = cinema.Count;
            var start = Stopwatch.GetTimestamp();
            await cinema.Player.SeekAsync(video.Frames.At(n) + 0.01);
            took.Add(Ms(Stopwatch.GetTimestamp() - start));
            Check.That(cinema.Player.Playing, "it stopped");
            await Task.Delay(100);
            // The wanted picture comes first, and those after it follow. Two of them can come within one refresh.
            var after = cinema.Sights.Skip(before).SkipWhile(s => Math.Abs(s.Time - video.Frames.At(n)) > 0.011).Select(s => s.Number).ToList();
            Check.That(after.Count > 0 && after[0] == n && after.Zip(after.Skip(1)).All(p => p.Second > p.First && p.Second <= p.First + 5), $"after a jump to #{n} came {string.Join(" ", after)}");
        }
        Check.Note($"12 jumps while playing take {took.Average():0} ms on average, {took.Max():0} at most");
    }

    /// <summary>Whatever is said, in any order and however quickly, the last speed and the last place count.</summary>
    private static async Task Orders(Engine engine)
    {
        var video = await Film(engine, "count30.mp4");
        using var cinema = new Cinema(engine);
        var player = cinema.Player;
        await cinema.Open(video);
        var chance = new Random(9);
        double rate = 1, place = 0, most = 0;
        for (var i = 0; i < 50; i++)
        {
            var said = new List<string>();
            var moved = 0L;
            Task? jump = null;
            for (var left = i % 5; left >= 0; left--)
            {
                switch (left == 0 ? 2 : chance.Next(3))
                {
                    case 0:
                        player.Pause();
                        said.Add("pause");
                        break;
                    case 1:
                        place = chance.Next(1200) / 100.0;
                        moved = Stopwatch.GetTimestamp();
                        jump = player.SeekAsync(place);
                        said.Add($"to {place:0.00}");
                        break;
                    default:
                        rate = chance.Next(1, 5) / 2.0;
                        player.Play(rate);
                        said.Add($"at {rate}x");
                        break;
                }
                if (chance.Next(2) == 0) await Task.Delay(chance.Next(1, 30));
            }
            if (jump is not null) await jump;
            // It stands until the picture is there, and with a sound device until the sound is there, too.
            var (stood, patience) = (player.Time, Stopwatch.StartNew());
            while (player.Time == stood && patience.ElapsedMilliseconds < 1000) await Task.Delay(1);
            var (time, at) = Now();
            await Task.Delay(60);
            var (later, then) = Now();
            var seen = cinema.Last.Time;
            var speed = (later - time) / (then - at) * Stopwatch.Frequency;
            most = Math.Max(most, Math.Abs(speed / rate - 1));
            Check.That(player.Playing && Math.Abs(speed / rate - 1) < 0.05, $"it runs at {speed:0.00}x after {string.Join(", ", said)}");
            var passed = (then - moved) / (double)Stopwatch.Frequency;
            if (jump is not null) Check.That(later > place && later < place + passed * 2 + 0.3, $"it is at {later:0.000} {passed:0.000} s after {string.Join(", ", said)}");
            Check.That(Math.Abs(seen - later) < 0.3, $"the picture for {seen:0.000} is up at {later:0.000} after {string.Join(", ", said)}");
            if (later > 15) await player.SeekAsync(1);
        }
        Check.Note($"after 50 times up to five orders in a hurry, the speed is {most * 100:0.0} % off at most");

        // Something else could take the processor away between the two.
        (double Time, long At) Now()
        {
            while (true)
            {
                var at = Stopwatch.GetTimestamp();
                var time = player.Time;
                if (Ms(Stopwatch.GetTimestamp() - at) < 0.5) return (time, at);
            }
        }
    }

    private static async Task Early(Engine engine)
    {
        var video = await Film(engine, "x264.mp4");
        using var cinema = new Cinema(engine);
        var opening = cinema.Open(video, 3);
        cinema.Player.Play(1);
        Check.That(cinema.Player.Playing, "Play has to count at once");
        Check.Near(cinema.Player.Time, 3, 1e-9, "time while it opens");
        await opening;
        await Task.Delay(500);
        Check.That(cinema.Player.Playing && cinema.Player.Time is > 3.1 and < 3.7, $"half a second later it is at {cinema.Player.Time:0.000}");

        opening = cinema.Open(video, 5);
        cinema.Player.Play(1);
        cinema.Player.Pause();
        await opening;
        await Task.Delay(100);
        Check.That(!cinema.Player.Playing && cinema.Player.Time == 5 && cinema.Last.Number == 150, $"paused before it was open, but at {cinema.Player.Time:0.000} with #{cinema.Last.Number}");

        opening = cinema.Open(video, 6);
        var seeking = cinema.Player.SeekAsync(7);
        await opening;
        await seeking;
        Check.That(cinema.Last.Number == 210 && cinema.Player.Time == 7, $"another place while it opens: #{cinema.Last.Number} at {cinema.Player.Time:0.000}");

        // As in the app, where the element only gets its size once it can be seen.
        using var blind = new Cinema(engine, 0);
        await blind.Open(video, 4);
        Check.That(blind.Player.SwapChain == 0, "a swap chain without a size");
        blind.Player.Fit(0, 0, 1);
        blind.Player.Fit(640, 360, 1);
        await Task.Delay(200);
        Check.That(blind.Player.SwapChain != 0 && blind.Last.Number == 120, "no picture after the size was known");
        // Nothing of this may do anything while nothing is open.
        blind.Player.Close();
        blind.Player.Close();
        blind.Player.Play(1);
        blind.Player.Pause();
        blind.Player.SetVolume(0.5);
        await blind.Player.SeekAsync(3);
        Check.That(blind.Player is { Playing: false, Time: 0 }, "something is left after closing");
    }

    private static async Task Hurries(Engine engine)
    {
        var films = new List<MediaInfo>();
        foreach (var name in new[] { "x264.mp4", "big.mp4", "count30.mp4", "rotated.mp4", "fast60.mp4" }) films.Add(await Film(engine, name));
        using var cinema = new Cinema(engine);
        var chance = new Random(2);
        var all = new List<Task>();
        for (var i = 0; i < 40; i++)
        {
            all.Add(cinema.Open(films[i % films.Count], 2 + i / 10.0));
            if (i % 3 == 1) cinema.Player.Play(1);
            if (i % 7 == 0) cinema.Player.Close();
            await Task.Delay(chance.Next(0, 40));
        }
        await all[^1];
        var ended = all.Count(t => t.IsCompletedSuccessfully);
        foreach (var t in all) try { await t; } catch (OperationCanceledException) { }
        var video = films[39 % films.Count];
        await Task.Delay(50);
        Check.Note($"of 40 videos in a hurry {ended} could be seen");
        Check.That(!cinema.Player.Playing && cinema.Last.Number == Films.NumberAt(video, video.Frames.Index(5.9)), $"the last one shows #{cinema.Last.Number}");

        // The last picture stays for a moment, and then goes.
        cinema.Player.Close();
        await Task.Delay(120);
        Check.That(cinema.Last.Video is not null, "it went black at once");
        await Task.Delay(500);
        Check.That(cinema.Last.Video is null && cinema.Last.Black, "it never went black");
        await cinema.Open(films[0]);
        var before = cinema.Count;
        cinema.Player.Close();
        await cinema.Open(films[2], 3);
        await Task.Delay(400);
        Check.That(cinema.Sights.Skip(before).All(s => s.Video is not null), "black between two videos");
        // Whoever gives up on opening gets nothing.
        using var cancel = new CancellationTokenSource();
        var given = cinema.Player.OpenAsync([new(films[1].File, 0, 10)], 9, cancel.Token);
        cancel.Cancel();
        try { await given; Check.That(false, "it opened all the same"); } catch (OperationCanceledException) { }
        Check.That(cinema.Player is { Playing: false, Time: 0 }, "something is left after giving up");
    }

    private static async Task Leaves(Engine engine)
    {
        var folder = Directory.CreateTempSubdirectory("sve-player-").FullName;
        var file = Path.Combine(folder, "a.mp4");
        using var cinema = new Cinema(engine);
        var longest = 0.0;
        for (var i = 0; i < 5; i++)
        {
            File.Copy(Films.At("x264.mp4"), file);
            await cinema.Player.OpenAsync([new(file, 0, 5), new(file, 7, 9)], 4, default);
            cinema.Player.Play(1);
            await Task.Delay(300);
            cinema.Player.Close();
            var start = Stopwatch.GetTimestamp();
            while (true)
            {
                try { File.Delete(file); break; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException && Ms(Stopwatch.GetTimestamp() - start) < 5000) { await Task.Delay(5); }
            }
            longest = Math.Max(longest, Ms(Stopwatch.GetTimestamp() - start));
        }
        Directory.Delete(folder, true);
        Check.Note($"a file can be deleted {longest:0} ms after closing it");
        Check.That(longest < 1000, "files are kept open for too long");

        var video = await Film(engine, "x264.mp4");
        await Round(5);
        var (handles, memory) = Now();
        await Round(30);
        var (after, more) = Now();
        Check.Note($"30 times open, play and close: {after - handles:+0;-0;0} handles, {(more - memory) / 1e6:+0.0;-0.0;0} MB");
        Check.That(after - handles < 100, "handles are left behind");
        Check.That(more - memory < 80e6, "memory is left behind");

        async Task Round(int times)
        {
            for (var i = 0; i < times; i++)
            {
                await cinema.Open(video, i % 15);
                cinema.Player.Play(1);
                await Task.Delay(60);
                cinema.Player.Close();
            }
            await Task.Delay(300);
        }

        static (int, long) Now()
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            using var self = Process.GetCurrentProcess();
            return (self.HandleCount, self.PrivateMemorySize64);
        }
    }

    private static async Task Fits(Engine engine)
    {
        var video = await Film(engine, "count30.mp4");
        // The way it is with a graphics chip that is quick enough, and without one.
        foreach (var real in new[] { true, false })
        {
            using var cinema = new Cinema(engine, make: software => new(software) { Real = real, Patience = 1e9 });
            await cinema.Open(video, 1);
            cinema.Player.Play(1);
            // Somebody drags the window's corner.
            for (var i = 0; i < 60; i++)
            {
                await Task.Delay(16);
                cinema.Player.Fit(640 + i * 7, 360 + i * 5, 1);
            }
            cinema.Player.Pause();
            await Task.Delay(60);
            Judge(cinema.Sights, Wanted(await Programme(engine, new Part(video.File, 0, video.Duration)), 1), 1, 0.3, late: 60);

            cinema.Whole = true;
            var number = cinema.Last.Number;
            foreach (var (width, height, scale) in new[] { (800, 800, 1.0), (1000, 300, 1.5), (333, 777, 2.25), (640, 360, 1.0), (640, 360, 2.0), (1, 1, 1.0), (1281, 721, 1.0) })
            {
                cinema.Player.Fit(width, height, scale);
                await Task.Delay(100);
                var picture = cinema.Picture!;
                var size = (picture.Width, picture.Height);
                var (x, y, w, h) = Reel.Place(video, size, fill: false);
                if (real) Check.That(size == (width, height), $"{size} instead of {(width, height)}");
                else Check.That(w < video.Width + 1 && (w > video.Width - 1 || size == (width, height)), $"{size} for {(width, height)}");
                var (across, down) = Stretch(cinema.Player.SwapChain);
                Check.Near(across * size.Width, width / scale, 0.01, "the width that Windows makes of it");
                Check.Near(down * size.Height, height / scale, 0.01, "the height that Windows makes of it");
                if (width == 1) continue;
                Check.That(cinema.Last.Number == number, $"#{cinema.Last.Number} instead of #{number} in {width}x{height}");
                // Black all around it, and nowhere else.
                var bad = 0;
                for (var row = 0; row < size.Height; row++)
                    for (var column = 0; column < size.Width; column++)
                    {
                        if (column > x - 1 && column < x + w + 1 && row > y - 1 && row < y + h + 1) continue;
                        var p = (row * size.Width + column) * 4;
                        if (picture.Pixels[p] > 2 || picture.Pixels[p + 1] > 2 || picture.Pixels[p + 2] > 2) bad++;
                    }
                Check.That(bad == 0, $"{bad} points around the picture aren't black in {width}x{height}");
            }
            // Too small to be seen isn't a size.
            var before = cinema.Count;
            cinema.Player.Fit(0, 0, 1);
            cinema.Player.Fit(100, 0, 1);
            cinema.Player.Fit(100, 100, 0);
            await Task.Delay(50);
            Check.That(cinema.Count == before, "it painted for no size");
        }
    }

    /// <summary>How Windows stretches what is painted.</summary>
    private static unsafe (float Across, float Down) Stretch(nint chain)
    {
        var raw = (IDXGISwapChain1*)chain;
        raw->AddRef();
        using var one = new Com<IDXGISwapChain1>(raw);
        using var three = one.As<IDXGISwapChain3>();
        if (three is null) return default;
        DXGI_MATRIX_3X2_F matrix;
        three.Ptr->GetMatrixTransform(&matrix);
        return (matrix._11, matrix._22);
    }

    private static async Task Volumes(Engine engine)
    {
        var video = await Film(engine, "x264.mp4");
        using var cinema = new Cinema(engine);
        var player = cinema.Player;
        await player.OpenAsync([new(video.File, 0, 5, 1, 0.5)], 0, default);
        player.Play(1);
        await Task.Delay(150);
        Check.Near(player.Sound.Volume, 0.5, 1e-9, "volume of the one part");
        player.SetVolume(0.25);
        Check.Near(player.Sound.Volume, 0.25, 1e-9, "volume changed while it plays");
        player.Pause();
        player.SetVolume(2);
        player.Play(1);
        await Task.Delay(100);
        Check.Near(player.Sound.Volume, 2, 1e-9, "volume changed while it is paused");
        await player.OpenAsync([new(video.File, 0, 2, 1, 0.5), new(video.File, 4, 5, 1, 0.1)], 0, default);
        player.SetVolume(0.3);
        player.Play(1);
        await Task.Delay(100);
        Check.Near(player.Sound.Volume, 1, 1e-9, "volume of several parts");
    }

    /// <summary>What the chip says has to fit what can be seen from outside.</summary>
    private static void Measures()
    {
        using var gpu = new Gpu();
        using var painter = new Painter(gpu);
        using var meter = new Meter(gpu);
        using var reader = new PictureReader(Films.Open(Films.At("x264.mp4")), gpu);
        var picture = reader.At(2)!;
        foreach (var (width, height) in new[] { (640, 360), (1280, 720), (1920, 1080), (2560, 1440) })
        {
            using var canvas = new Canvas(gpu, width, height, whole: true);
            var bytes = new byte[width * height * 4];
            var times = new List<(double Said, double Seen)>();
            var silent = 0;
            for (var i = 0; i < 8; i++)
            {
                var start = Stopwatch.GetTimestamp();
                Check.That(meter.Begin(), "it still waits for the last answer");
                painter.Paint(picture, 0, (0, 0, width, height), canvas);
                meter.End();
                Check.That(!meter.Begin(), "it doesn't wait for the answer");
                // Reading it waits until everything is painted.
                canvas.Read(bytes, width * 4);
                var seen = Ms(Stopwatch.GetTimestamp() - start);
                double? said = null;
                for (var tries = 0; tries < 100 && (said = meter.Read()) is null; tries++) Thread.Sleep(1);
                if (said is { } time) times.Add((time * 1000, seen)); else silent++;
            }
            Check.Note($"{width}x{height}: {string.Join(", ", times.Select(t => $"{t.Said:0.00} of {t.Seen:0.0}"))} ms{(silent > 0 ? $", and {silent} without an answer" : "")}");
            Check.That(times.Count > 5, "it hardly ever tells");
            Check.That(times.All(t => t.Said > 0 && t.Said < t.Seen * 1.05), "it says more than there was");
        }

        // The player asks this with every refresh.
        var before = Stopwatch.GetTimestamp();
        for (var i = 0; i < 1000; i++) Check.That(!gpu.Lost, "it is lost");
        var each = Ms(Stopwatch.GetTimestamp() - before);
        Check.Note($"to find out that it isn't lost takes {each:0.0} µs");
        Check.That(each < 200, "that is too long");
    }

    /// <summary>
    /// A chip that is too slow to enlarge pictures leaves that to Windows after a few of them. Windows' stand-in is that
    /// slow if it is taken for a chip.
    /// </summary>
    private static async Task Yields(Engine engine)
    {
        // At 30 pictures a second and 1280x720, some of GitHub's machines are quick enough, and it is right to let them.
        foreach (var (name, width, height) in new[] { ("x264.mp4", 1920, 1080), ("x264.mp4", 2560, 1440), ("fast60.mp4", 1280, 720) })
        {
            var video = await Film(engine, name);
            using var cinema = new Cinema(engine, width, height, software => new(software) { Real = true });
            await cinema.Open(video, 2);
            cinema.Player.Play(1);
            await Task.Delay(2500);
            cinema.Player.Pause();
            await Task.Delay(100);
            // Until the first one is there, everything is black.
            var sights = cinema.Sights.Where(s => s.Video is not null).ToList();
            var last = sights.FindLastIndex(Large);
            Check.Note($"{name} on {width}x{height}: Windows takes over after {last + 1} of {sights.Count} pictures, {(last < 0 ? 0 : Ms(sights[last].At - sights[0].At)):0} ms after the first one");
            Check.That(last is >= 0 and < 20 && last < sights.Count / 2 && sights.Take(last + 1).All(Large), "it doesn't leave it to Windows, or not once and for all");
            Judge(sights, Wanted(await Programme(engine, new Part(video.File, 0, video.Duration)), 2), 1, 0.4, late: 100);
            // It remembers that for the next one.
            var before = cinema.Count;
            await cinema.Open(video, 5);
            Check.That(!cinema.Sights.Skip(before).Any(Large), "it starts all over again");
            // For a small window it is quick enough all the same.
            if (video.Frames.Rate < 40)
            {
                cinema.Player.Fit(700, 394, 1);
                for (var tries = 0; tries < 40 && !Large(cinema.Last); tries++) await Task.Delay(50);
                Check.That(Large(cinema.Last), "it never enlarges a picture again");
            }

            bool Large(Sight s) => s.Video is not null && s.Width > video.Width * 1.01;
        }
    }

    /// <summary>A graphics chip that shows wrong pictures without a word. They have to be right a moment later, and the sound must go on.</summary>
    private static async Task Recovers(Engine engine, Mistake mistake)
    {
        Chips.Need();
        var video = await Film(engine, mistake.Film);
        using var truth = new Truth(video);
        foreach (var plays in new[] { false, true })
        {
            using var notes = new Notes();
            var judge = Chips.Watch(mistake);
            using var cinema = new Cinema(engine, make: software => Chips.Make(software, judge, mistake)) { Whole = true };
            await cinema.Open(video, 3);
            var start = Stopwatch.GetTimestamp();
            var seen = new List<Still> { cinema.Newest! };
            if (plays) cinema.Player.Play(1);
            while (Ms(Stopwatch.GetTimestamp() - start) < 2500)
            {
                if (cinema.Newest! != seen[^1]) seen.Add(cinema.Newest!);
                await Task.Delay(5);
            }
            var time = cinema.Player.Time;
            cinema.Player.Close();
            var off = seen.Select(s => Glance.Difference(s.Picture.Pixels, truth.At(s.Time, s.Picture.Width, s.Picture.Height))).ToList();
            var last = off.FindLastIndex(o => o > 1.5);
            var took = last + 1 < seen.Count ? Ms(seen[last + 1].At - seen[0].At) : double.PositiveInfinity;
            Check.Note($"{(plays ? "while it plays" : "paused")}: {last + 1} of {seen.Count} pictures were wrong, for {took:0} ms; {string.Join(" / ", notes.All)}");
            Check.That(last >= 0, "the mistake can't be seen, so this proves nothing");
            Check.That(took < 1500, "it goes on showing wrong pictures");
            Check.That(notes.All.Count == 1, $"{notes.All.Count} notes");
            Check.Near(time, plays ? 5.5 : 3, plays ? 0.4 : 1e-6, "time");
            if (plays) Check.That(seen.Count > (video.Frames.Rate > 20 ? 30 : 12), $"only {seen.Count} pictures were seen");
        }
    }

    private static async Task Continues(Engine engine)
    {
        Chips.Need();
        using var notes = new Notes();
        var video = await Film(engine, Mistake.Stopping.Film);
        var judge = Chips.Watch(Mistake.Stopping);
        using var cinema = new Cinema(engine, make: software => Chips.Make(software, judge, Mistake.Stopping));
        var failures = 0;
        cinema.Player.Failed += _ => Interlocked.Increment(ref failures);
        await cinema.Open(video, 2);
        cinema.Player.Play(1);
        await Task.Delay(1500);
        Check.That(cinema.Player.Playing && failures == 0 && notes.All.Count == 0, $"it stopped, with {failures} failures and {notes.All.Count} notes");
        cinema.Player.Pause();
        await Task.Delay(100);
        var sights = cinema.Sights;
        Check.Note($"the pictures stood still for {sights.Zip(sights.Skip(1)).Max(p => Ms(p.Second.At - p.First.At)):0} ms");
        Judge(sights, Wanted(await Programme(engine, new Part(video.File, 0, video.Duration)), 2), 1, 0.4, late: 200);
    }

    private static async Task Loses(Engine engine)
    {
        var video = await Film(engine, "count30.mp4");
        using var cinema = new Cinema(engine);
        var chains = 0;
        cinema.Player.Screen += _ => Interlocked.Increment(ref chains);
        await cinema.Open(video, 1);
        cinema.Player.Play(1);
        await Task.Delay(700);
        cinema.Player.Reset = true;
        await Task.Delay(1000);
        cinema.Player.Pause();
        await Task.Delay(100);
        var sights = cinema.Sights;
        var gaps = sights.Zip(sights.Skip(1)).Select(p => Ms(p.Second.At - p.First.At)).ToList();
        Check.Note($"the pictures stood still for {gaps.Max():0} ms");
        Check.That(chains == 2, $"{chains} swap chains");
        Judge(sights, Wanted(await Programme(engine, new Part(video.File, 0, video.Duration)), 1), 1, 0.4, late: 200);
        // While it is paused, it notices within two seconds, and shows the same picture again.
        var (number, time) = (cinema.Last.Number, cinema.Player.Time);
        cinema.Player.Reset = true;
        await Task.Delay(2600);
        Check.That(chains == 3, $"{chains} swap chains after the second time");
        Check.That(cinema.Last.Number == number && cinema.Player.Time == time && !cinema.Player.Playing, $"#{cinema.Last.Number} instead of #{number}");
        // A chip that never works: everything goes on without it.
        var made = new ConcurrentQueue<bool>();
        using var poor = new Cinema(engine, make: software => { made.Enqueue(software); return software ? new Gpu(true) : throw new InvalidOperationException("no chip"); });
        await poor.Open(video, 2);
        Check.That(poor.Last.Number == 60 && made.Last(), $"without any chip: #{poor.Last.Number}, tried {string.Join(" ", made)}");
    }

    /// <summary>Says something about files that aren't there any more.</summary>
    private sealed class Memory(IReadOnlyDictionary<string, MediaInfo> files) : IMedia
    {
        public Task<MediaInfo> OpenAsync(string file, CancellationToken cancel) => Task.FromResult(files[file]);
        public Task<IReadOnlyList<double>> MomentsAsync(string file, CancellationToken cancel) => throw new NotSupportedException();
        public Task<string> ExportAsync(Reel reel, ExportSettings settings, string destination, IProgress<double>? progress, CancellationToken cancel) => throw new NotSupportedException();
        public bool MakesSmaller => false;
    }

    private static async Task Refuses(Engine engine)
    {
        var folder = Directory.CreateTempSubdirectory("sve-player-").FullName;
        var gone = Path.Combine(folder, "Gone with the wind.mp4");
        File.Copy(Films.At("x264.mp4"), gone);
        var video = await Film(engine, "x264.mp4");
        var memory = new Memory(new Dictionary<string, MediaInfo> { [video.File] = video, [gone] = await engine.OpenAsync(gone) });
        File.Delete(gone);
        using var cinema = new Cinema(memory);
        var player = cinema.Player;
        var failures = new ConcurrentQueue<string>();
        player.Failed += e => failures.Enqueue(e.Message);

        // Whoever opens it hears about it, and nobody else.
        var start = Stopwatch.GetTimestamp();
        try { await player.OpenAsync([new(gone, 0, 5)], 1, default); Check.That(false, "opened a file that isn't there"); }
        catch (EditorException e) { Check.Note($"{e.Message} ({Ms(Stopwatch.GetTimestamp() - start):0} ms)"); }
        Check.That(failures.IsEmpty, "a failure was announced as well");

        // In the middle of playing.
        await player.OpenAsync([new(video.File, 1, 2), new(gone, 0, 5)], 0.5, default);
        player.Play(1);
        await cinema.Finish(5);
        await Task.Delay(50);
        Check.Note($"at {player.Time:0.000}: {string.Join(" / ", failures)}");
        Check.That(failures.Count == 1 && failures.First().Contains("Gone with the wind"), $"{failures.Count} failures were announced");
        Check.Near(player.Time, 1, 0.05, "time after the failure");
        await player.SeekAsync(0.2);
        Check.That(cinema.Last.Number == 36, $"another place doesn't work any more: #{cinema.Last.Number}");
        try { await player.SeekAsync(3); Check.That(false, "jumped into a file that isn't there"); }
        catch (EditorException) { }
        await Task.Delay(50);
        Check.That(failures.Count == 2, $"{failures.Count} failures were announced after the jump");
        await player.OpenAsync([new(video.File, 0, 20)], 10, default);
        Check.That(cinema.Last.Number == 300, "nothing works any more");

        var text = Path.Combine(folder, "text.mp4");
        File.WriteAllText(text, "This isn't a video.");
        using var other = new Cinema(engine);
        try { await other.Player.OpenAsync([new(text, 0, 5)], 1, default); Check.That(false, "opened a text"); }
        catch (EditorException e) { Check.Note(e.Message); }
        Directory.Delete(folder, true);
    }

    /// <summary>A thread that does one thing after another, like the one of a window.</summary>
    private sealed class Pump : SynchronizationContext, IDisposable
    {
        private readonly BlockingCollection<Action> work = [];
        private readonly Thread thread;
        public int Id => thread.ManagedThreadId;

        public Pump()
        {
            thread = new(() => { SetSynchronizationContext(this); foreach (var what in work.GetConsumingEnumerable()) what(); }) { IsBackground = true };
            thread.Start();
        }

        public override void Post(SendOrPostCallback what, object? state) => work.Add(() => what(state));

        public Task<T> Do<T>(Func<T> what)
        {
            var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            work.Add(() => { try { done.SetResult(what()); } catch (Exception e) { done.SetException(e); } });
            return done.Task;
        }

        public void Dispose() => work.CompleteAdding();
    }

    private static async Task Window(Engine engine)
    {
        var video = await Film(engine, "big.mp4");
        using var pump = new Pump();
        var elsewhere = 0;
        var heard = new ConcurrentDictionary<string, int>();
        var cinema = await pump.Do(() => new Cinema(engine, 1920, 1080));
        var player = cinema.Player;
        player.Changed += () => Hear("Changed");
        player.Screen += _ => Hear("Screen");
        player.Failed += _ => Hear("Failed");
        var waits = new Dictionary<string, List<double>>();
        await await pump.Do(() => cinema.Open(video, 2));
        await Say("Play", () => player.Play(1));
        var chance = new Random(6);
        for (var i = 0; i < 150; i++)
        {
            await Say("Time", () => _ = player.Time);
            if (i % 10 == 3) await Say("SeekAsync", () => _ = player.SeekAsync(chance.NextDouble() * 9));
            if (i % 10 == 5) await Say("Fit", () => player.Fit(1920 - i, 1080, 1));
            if (i % 20 == 7) await Say("Pause", player.Pause);
            if (i % 20 == 9) await Say("Play", () => player.Play(1 + i / 100.0));
            if (i % 10 == 8) await Say("SetVolume", () => player.SetVolume(0.5));
            if (i % 50 == 40) await Say("OpenAsync", () => _ = cinema.Open(video, 5));
            await Task.Delay(8);
        }
        await Say("Close", player.Close);
        await Say("Dispose", player.Dispose);
        await pump.Do(() => 0);
        Check.Note("how long each kept the window waiting, in ms: " + string.Join(", ", waits.Select(w => $"{w.Key} {w.Value.Average():0.00}{(w.Value.Count > 1 ? $" (at most {w.Value.Max():0.0})" : "")}")));
        // Once in a while another program takes the processor away for a moment, so the usual one of them counts.
        Check.That(waits.Where(w => w.Key != "Dispose").All(w => w.Value.Order().ElementAt(w.Value.Count / 2) < 3 && w.Value.Max() < 60), "something kept the window waiting");
        Check.That(waits["Dispose"][0] < 1000, "closing the app took too long");
        Check.That(elsewhere == 0, $"{elsewhere} events came on another thread");
        Check.That(heard.ContainsKey("Changed") && heard.ContainsKey("Screen") && !heard.ContainsKey("Failed"), $"heard {string.Join(", ", heard)}");

        void Hear(string what)
        {
            heard.AddOrUpdate(what, 1, (_, n) => n + 1);
            if (Environment.CurrentManagedThreadId != pump.Id) Interlocked.Increment(ref elsewhere);
        }

        async Task Say(string what, Action how)
        {
            var took = await pump.Do(() =>
            {
                var start = Stopwatch.GetTimestamp();
                how();
                return Ms(Stopwatch.GetTimestamp() - start);
            });
            if (!waits.TryGetValue(what, out var all)) waits[what] = all = [];
            all.Add(took);
        }
    }
}
