using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Windows.Graphics;

namespace SimpleVideoEditor.Views;

/// <summary>The window itself: its place on the screen, its title bar, full screen, and closing.</summary>
public sealed partial class MainWindow : Window
{
    public MainView View { get; }
    public nint Handle { get; }
    private readonly InputNonClientPointerSource edge;
    private double Scale => Native.GetDpiForWindow(Handle) / 96.0;

    public MainWindow()
    {
        Handle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        Native.Cloak(Handle, true);
        edge = InputNonClientPointerSource.GetForWindowId(AppWindow.Id);
        Title = "simple_video_editor";
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "icon.ico"));
        ExtendsContentIntoTitleBar = true;
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        View = new(this);
        Content = View;
        SetTitleBar(View.DragArea);
        if (MicaController.IsSupported()) SystemBackdrop = new MicaBackdrop();
        else View.Solid();

        Place();
        View.LayoutUpdated += KeepButtonsClickable;
        // Movement along the title bar doesn't reach the view by itself.
        edge.PointerMoved += (_, e) => View.TitleBarMoved(e.Point);
        View.ActualThemeChanged += (_, _) => ColourButtons();
        AppWindow.Changed += (_, e) => Moved(e);
        AppWindow.Closing += async (_, e) =>
        {
            Remember();
            if (!App.Editor.Unfinished && !App.Editor.Exporting) { Leave(); return; }
            e.Cancel = true;
            if (asking) return;
            asking = true;
            if (await View.MayCloseAsync()) { Leave(); Close(); }
            asking = false;
        };
#if DRIVE
        // Once a second: how often the layout was worked out, how many frames were drawn, and how long the slowest took.
        var (layouts, frames, slowest) = (0, 0, 0.0);
        View.LayoutUpdated += (_, _) => layouts++;
        CompositionTarget.Rendered += (_, e) => { frames++; slowest = Math.Max(slowest, e.FrameDuration.TotalMilliseconds); };
        var each = DispatcherQueue.CreateTimer();
        each.Interval = TimeSpan.FromSeconds(1);
        each.Tick += (_, _) =>
        {
            File.AppendAllText(Path.Combine(App.Home, "work.txt"), $"{layouts}/{frames}/{slowest:0} ");
            (layouts, frames, slowest) = (0, 0, 0);
        };
        each.Start();
#endif
        Closed += (_, _) =>
        {
            App.Editor.Dispose();
            App.Player.Dispose();
            App.Engine.Dispose();
        };
    }

    private bool asking;

    /// <summary>
    /// Opens the window, but lets it be seen only with everything in it. Otherwise it is an empty white sheet first,
    /// even for people who like it dark. A slow disk can't hold it back for long.
    /// </summary>
    public async void Appear()
    {
        Activate();
        await Task.WhenAny(View.Filled, Task.Delay(500));
        var painted = new TaskCompletionSource();
        var frames = 2;
        CompositionTarget.Rendered += Count;
        await Task.WhenAny(painted.Task, Task.Delay(120));
        CompositionTarget.Rendered -= Count;
        Native.Cloak(Handle, false);

        void Count(object? sender, RenderedEventArgs e) { if (--frames == 0) painted.TrySetResult(); }
    }

    /// <summary>The layout still changes while the window closes, but its title bar is gone by then.</summary>
    private void Leave() => View.LayoutUpdated -= KeepButtonsClickable;

    // MARK: Where it is

    private RectInt32 normal;       // where it was before it filled the screen

    private void Place()
    {
        var saved = App.Settings.Current.Window;
        if (saved is [var x, var y, var w, var h, ..] && w > 200 && h > 200
            && DisplayArea.GetFromRect(new(x, y, w, h), DisplayAreaFallback.None) is not null) AppWindow.MoveAndResize(new(x, y, w, h));
        else
        {
            var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
            var k = Scale;
            int width = (int)Math.Min(1280 * k, area.Width * 0.94), height = (int)Math.Min(860 * k, area.Height * 0.94);
            AppWindow.MoveAndResize(new(area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 2, width, height));
        }
        normal = new(AppWindow.Position.X, AppWindow.Position.Y, AppWindow.Size.Width, AppWindow.Size.Height);
        LimitSize();
        if (saved is [_, _, _, _, 1] && AppWindow.Presenter is OverlappedPresenter p) p.Maximize();
    }

    /// <summary>Small enough for a third of the screen, but no button is ever cut off.</summary>
    private void LimitSize()
    {
        if (AppWindow.Presenter is not OverlappedPresenter p) return;
        p.PreferredMinimumWidth = (int)(560 * Scale);
        p.PreferredMinimumHeight = (int)(440 * Scale);
    }

    private void Moved(AppWindowChangedEventArgs e)
    {
        if (e.DidPresenterChange)
        {
            SetTitleBar(Full ? null : View.DragArea);
            View.FullChanged(Full);
        }
        if ((e.DidSizeChange || e.DidPositionChange) && AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Restored })
            normal = new(AppWindow.Position.X, AppWindow.Position.Y, AppWindow.Size.Width, AppWindow.Size.Height);
        if (e.DidSizeChange) LimitSize();       // also when it moved to a screen with another scale
    }

    private void Remember()
    {
        var wide = AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Maximized };
        App.Settings.Change(p => p with { Window = [normal.X, normal.Y, normal.Width, normal.Height, wide ? 1 : 0] });
    }

    public bool Full => AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen;
    public void ToggleFull() => AppWindow.SetPresenter(Full ? AppWindowPresenterKind.Overlapped : AppWindowPresenterKind.FullScreen);

    // MARK: The title bar

    private double buttons = 138;

    /// <summary>Room for the minimise, maximise and close buttons, also while they are hidden, so nothing moves when they come back.</summary>
    public double ButtonsWidth
    {
        get
        {
            if (AppWindow.TitleBar.RightInset is > 0 and var inset) buttons = inset / Scale;
            return Full ? 0 : buttons;
        }
    }

    private RectInt32[] holes = [];

    /// <summary>The top of the window drags it around, except where our own buttons are.</summary>
    private void KeepButtonsClickable(object? sender, object e)
    {
        var k = View.XamlRoot?.RasterizationScale ?? 1;
        var next = View.InTitleBar.Where(b => b.ActualWidth > 0 && b.IsLoaded && Shown(b)).Select(b =>
        {
            var r = b.TransformToVisual(null).TransformBounds(new(0, 0, b.ActualWidth, b.ActualHeight));
            return new RectInt32((int)(r.X * k), (int)(r.Y * k), (int)Math.Ceiling(r.Width * k), (int)Math.Ceiling(r.Height * k));
        }).ToArray();
        if (next.SequenceEqual(holes)) return;
        holes = next;
        edge.SetRegionRects(NonClientRegionKind.Passthrough, next);
    }

    private static bool Shown(DependencyObject e)
    {
        for (; e is not null; e = VisualTreeHelper.GetParent(e)) if (e is UIElement { Visibility: Visibility.Collapsed }) return false;
        return true;
    }

    private bool overVideo, faded;

    /// <summary>White buttons on a video, and none while it plays undisturbed.</summary>
    public void DressButtons(bool overVideo, bool faded)
    {
        // Windows ignores see-through colours for these buttons. The documentation leaves out that there is a third height,
        // for no buttons at all.
        if (faded != this.faded) AppWindow.TitleBar.PreferredHeightOption = faded ? (TitleBarHeightOption)2 : TitleBarHeightOption.Tall;
        this.faded = faded;
        if (overVideo == this.overVideo) return;
        this.overVideo = overVideo;
        ColourButtons();
    }

    private void ColourButtons()
    {
        var bar = AppWindow.TitleBar;
        bar.PreferredTheme = overVideo ? TitleBarTheme.Dark : TitleBarTheme.UseDefaultAppMode;
        if (Look.HighContrast) { bar.ButtonForegroundColor = bar.ButtonInactiveForegroundColor = null; return; }
        var dark = overVideo || View.ActualTheme == ElementTheme.Dark;
        byte tone = dark ? (byte)255 : (byte)0;
        bar.ButtonBackgroundColor = bar.ButtonInactiveBackgroundColor = Windows.UI.Color.FromArgb(0, 0, 0, 0);
        bar.ButtonForegroundColor = Windows.UI.Color.FromArgb(255, tone, tone, tone);
        bar.ButtonInactiveForegroundColor = Windows.UI.Color.FromArgb(140, tone, tone, tone);
        bar.ButtonHoverBackgroundColor = Windows.UI.Color.FromArgb(24, tone, tone, tone);
        bar.ButtonHoverForegroundColor = Windows.UI.Color.FromArgb(255, tone, tone, tone);
        bar.ButtonPressedBackgroundColor = Windows.UI.Color.FromArgb(16, tone, tone, tone);
        bar.ButtonPressedForegroundColor = Windows.UI.Color.FromArgb(200, tone, tone, tone);
    }
}
