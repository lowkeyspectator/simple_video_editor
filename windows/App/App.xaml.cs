using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Microsoft.UI.Windowing;
using Microsoft.Windows.AppLifecycle;
using Windows.ApplicationModel.Activation;
using Windows.Storage;

namespace SimpleVideoEditor.Views;

/// <summary>Puts the parts together: the editor, the engine that reads and writes video, and the window.</summary>
public sealed partial class App : Application
{
    public static Editor Editor { get; private set; } = null!;
    public static Engine Engine { get; private set; } = null!;
    public static Player Player { get; private set; } = null!;
    public static Settings Settings { get; private set; } = null!;
    public static MainWindow Window { get; private set; } = null!;

    // Tests use a folder of their own, so they never touch anyone's highlights.
    private static readonly string? trial = Environment.GetEnvironmentVariable("SIMPLE_VIDEO_EDITOR_HOME");

    /// <summary>Holds the highlights list and the copies of its footage.</summary>
    public static string Home { get; } = trial ?? In(Environment.SpecialFolder.MyVideos);
    private static string Local { get; } = trial ?? In(Environment.SpecialFolder.LocalApplicationData);
    // Without the option it has no answer while the folder is on a drive that isn't there.
    private static string In(Environment.SpecialFolder folder) => Path.Combine(Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify), "simple_video_editor");

    // How Windows' own objects are turned into .NET ones.
    private const DynamicallyAccessedMemberTypes Making = DynamicallyAccessedMemberTypes.NonPublicConstructors | DynamicallyAccessedMemberTypes.PublicFields;

    // Compiled ahead of time, the app keeps only what the compiler sees being used. These classes come from Windows as
    // plain objects, and a cast to what they really are fails unless they are named here.
    [DynamicDependency(Making, typeof(Style)), DynamicDependency(Making, typeof(SolidColorBrush)), DynamicDependency(Making, typeof(MenuFlyout))]
    [DynamicDependency(Making, typeof(TextBox)), DynamicDependency(Making, typeof(ListViewItem)), DynamicDependency(Making, typeof(ComboBoxItem)), DynamicDependency(Making, typeof(MenuFlyoutPresenter))]
    [DynamicDependency(Making, typeof(OverlappedPresenter)), DynamicDependency(Making, typeof(StorageFile)), DynamicDependency(Making, typeof(StorageFolder))]
    public App()
    {
        AppDomain.CurrentDomain.FirstChanceException += (_, e) =>
        {
            if (e.Exception is OperationCanceledException) return;
            lock (behind) { behind.Enqueue(e.Exception); if (behind.Count > 4) behind.Dequeue(); }
        };
#if DRIVE
        AppDomain.CurrentDomain.FirstChanceException += (_, e) =>
        {
            if (Slowly || e.Exception is not OperationCanceledException) Jot("thrown.txt", $"{DateTime.Now:HH:mm:ss.fff} {e.Exception.GetType()}: {e.Exception.Message}\n{Environment.StackTrace}\n\n");
        };
#endif
        InitializeComponent();
        UnhandledException += (_, e) =>
        {
            Note(e.Exception);
            // Everything is saved as it happens, so carrying on is better than losing a running export.
            e.Handled = Window is not null;
        };
    }

    protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        Reached("WinUI");
        Settings = new(Path.Combine(Local, "settings.json"));
        Engine.Noticed += Note;
        Engine = new();
        Player = new(Engine);
        Editor = new(new Store(Home), Settings, Engine, Player);
        GrowIcons();
        Reached("editor");
        Window = new();
        Reached("window");
        Editor.Start();
        Window.Appear();

        Open(Environment.GetCommandLineArgs());
        AppInstance.GetCurrent().Activated += (_, e) =>
        {
            // Read right here, because this belongs to the other copy of the app, which ends once this returns.
            string[] words = e.Data switch
            {
                IFileActivatedEventArgs files => [.. files.Files.Select(f => f.Path)],      // from the Microsoft Store
                ILaunchActivatedEventArgs launch => [.. Words().Matches(launch.Arguments).Select(m => m.Value.Trim('"'))],
                _ => []
            };
            Window.DispatcherQueue.TryEnqueue(() => Open(words));
        };
#if DRIVE
        // Only once: does the app live on after a mistake in one of these?
        var queue = Window.DispatcherQueue;
        switch (Environment.GetEnvironmentVariable("SIMPLE_VIDEO_EDITOR_TRY"))
        {
            case "a timer":
                held = queue.CreateTimer();
                held.Interval = TimeSpan.FromSeconds(1);
                held.IsRepeating = false;
                held.Tick += (_, _) => throw new InvalidOperationException("On purpose, in a timer.");
                held.Start();
                break;
            case "the queue": Task.Delay(1000).ContinueWith(_ => queue.TryEnqueue(() => throw new InvalidOperationException("On purpose, in the queue."))); break;
            case "a method that waits": Later(); break;
            case "an event of XAML": Window.View.SizeChanged += (_, _) => throw new InvalidOperationException("On purpose, in an event of XAML."); break;
            case "an event of the window": Window.AppWindow.Changed += (_, _) => throw new InvalidOperationException("On purpose, in an event of the window."); break;
        }

        static async void Later()
        {
            await Task.Delay(1000);
            throw new InvalidOperationException("On purpose, after waiting.");
        }
#endif
    }

#if DRIVE
    private static Microsoft.UI.Dispatching.DispatcherQueueTimer? held;
    // Only once: what crashes the app when its window closes in the usual way?
    public static readonly bool Slowly = Environment.GetEnvironmentVariable("SIMPLE_VIDEO_EDITOR_SLOWLY") is not null;
#endif

    /// <summary>Icons grow with the text size that is chosen in Windows, but half as much, so the words keep their room.</summary>
    private void GrowIcons()
    {
        var by = 1 + (Look.TextScale - 1) / 2;
        if (by > 1) foreach (var name in (string[])["IconTiny", "IconSmall", "IconNormal", "IconLarge"]) Resources[name] = (double)Resources[name] * by;
    }

    [GeneratedRegex("\"[^\"]*\"|[^\\s\"]+")] private static partial Regex Words();

    /// <summary>"Open with" in File Explorer passes the video's path along.</summary>
    private static void Open(IEnumerable<string> words)
    {
        if (words.FirstOrDefault(w => Editor.IsVideo(w) && File.Exists(w)) is { } file) Editor.Show(Showing.Video(Path.GetFullPath(file)), play: true);
    }

    // XAML says that something went wrong inside it, but not what. The last few exceptions before it do.
    private static readonly Queue<Exception> behind = new();

    private static readonly System.Text.StringBuilder reached = new();

    /// <summary>Notes how long after its start the app got here. It only counts in a build for the tour.</summary>
    [System.Diagnostics.Conditional("DRIVE")]
    public static void Reached(string what, bool last = false)
    {
        reached.Append($"{what} {(DateTime.Now - System.Diagnostics.Process.GetCurrentProcess().StartTime).TotalMilliseconds:0}, ");
        if (last) Jot("start.txt", $"{reached}\n");
    }

    [ThreadStatic] private static bool jotting;

    /// <summary>Writes something down for the tour, which may be reading it right now. It only counts in a build for that.</summary>
    [System.Diagnostics.Conditional("DRIVE")]
    public static void Jot(string file, string words)
    {
        if (jotting) return;
        jotting = true;
        try { File.AppendAllText(Path.Combine(Home, file), words); }
        catch (IOException) { }
        jotting = false;
    }

    /// <summary>Keeps the details of something unexpected, for a bug report.</summary>
    public static void Note(Exception e)
    {
        try
        {
            string causes;
            lock (behind) causes = string.Concat(behind.Where(x => x != e).Select(x => $"Before it: {x}\n"));
            Directory.CreateDirectory(Local);
            File.AppendAllText(Path.Combine(Local, "problems.txt"), $"{DateTime.Now:s}\n{e}\n{causes}\n");
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
    }
}
