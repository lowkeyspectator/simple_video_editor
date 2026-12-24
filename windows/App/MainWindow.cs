using System.Runtime.InteropServices;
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
        Title = App.Called;
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "icon.ico"));
        ExtendsContentIntoTitleBar = true;
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        View = new(this);
        Content = View;
        SetTitleBar(View.DragArea);
        if (MicaController.IsSupported()) SystemBackdrop = new MicaBackdrop();
        else View.Solid();

        Place();
        View.LayoutUpdated += (_, _) => Careful.Do(KeepButtonsClickable);
        // Movement along the title bar doesn't reach the view by itself.
        edge.PointerMoved += (_, e) => Careful.Do(() => View.TitleBarMoved(e.Point));
        View.ActualThemeChanged += (_, _) => DressButtons();
        // Meanwhile a drive may have been plugged in, or a folder changed that Windows can't watch.
        Activated += (_, e) =>
        {
            if (e.WindowActivationState == WindowActivationState.Deactivated) away = true;
            else if (away) { away = false; App.Editor.Refresh(); }
        };
        AppWindow.Changed += (_, e) => Careful.Do(() => Moved(e));
        App.Editor.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Editor.Export)) Careful.Do(() => Native.HoldShutdown(Handle, App.Editor.Exporting));
        };
        AppWindow.Closing += async (_, e) =>
        {
            Careful.Do(Remember);
            if (!App.Editor.Unfinished && !App.Editor.Exporting) { End(); return; }
            e.Cancel = true;
            if (asking) return;
            asking = true;
            try { if (await View.MayCloseAsync()) End(); }
            finally { asking = false; }
        };
#if DRIVE
        // Once a second: how often the layout was worked out, how many frames were drawn, and how long the slowest took.
        var (layouts, frames, slowest) = (0, 0, 0.0);
        View.LayoutUpdated += (_, _) => layouts++;
        CompositionTarget.Rendered += (_, e) => { frames++; slowest = Math.Max(slowest, e.FrameDuration.TotalMilliseconds); };
        each = DispatcherQueue.CreateTimer();
        each.Interval = TimeSpan.FromSeconds(1);
        each.Tick += (_, _) =>
        {
            App.Jot("work.txt", $"{layouts}/{frames}/{slowest:0} ");
            (layouts, frames, slowest) = (0, 0, 0);
        };
        each.Start();
        FocusManager.GotFocus += (_, e) => App.Jot("focus.txt", $"{e.NewFocusedElement?.GetType().Name ?? "nothing"} ");
#endif
        Closed += (_, _) => End();
    }

#if DRIVE
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? each;     // it stops when nobody holds it
#endif
    private bool asking, away;

    /// <summary>
    /// Opens the window, but lets it be seen only with everything in it. Otherwise it is an empty white sheet first,
    /// even for people who like it dark. A slow disk can't hold it back for long.
    /// </summary>
    public async void Appear()
    {
        Activate();
        App.Reached("open");
        await Task.WhenAny(View.Filled, Task.Delay(500));
        App.Reached("filled");
        var painted = new TaskCompletionSource();
        int frames = 0, later = 0;
        CompositionTarget.Rendered += Drawn;
        CompositionTarget.Rendering += Next;
        await Task.WhenAny(painted.Task, Task.Delay(1000));
        CompositionTarget.Rendering -= Next;
        CompositionTarget.Rendered -= Drawn;
        Native.Cloak(Handle, false);
        App.Reached("seen", last: true);
        View.Appeared();

        void Drawn(object? sender, RenderedEventArgs e)
        {
            App.Reached("a frame");
            if (++frames == 2) painted.TrySetResult();
        }

        // A second frame is only drawn if something on it is new.
        void Next(object? sender, object e) { if (frames > 0 && ++later == 2) painted.TrySetResult(); }
    }

    /// <summary>
    /// Ends the app right here. If the window closed in the usual way, WinUI would take itself apart while pictures and
    /// messages still come in from other threads, and whatever finds only half of it there makes the app crash.
    /// </summary>
    private void End()
    {
        Native.Hide(Handle);
        // Whatever hangs, nothing may stay behind that nobody sees. The next start would only wake that up.
        new Thread(() => { Thread.Sleep(5000); Native.End(); }) { IsBackground = true }.Start();
        Careful.Do(App.Editor.Dispose);
        Careful.Do(App.Player.Dispose);
        Careful.Do(App.Engine.Dispose);
        Native.End();
    }

    // MARK: Where it is

    private RectInt32 normal;       // where it was before it filled the screen
    private bool wide;              // whether it was maximised before that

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
        int width = (int)(560 * Scale), height = (int)(440 * Scale);
        // Every time these are set the window is measured again, and this is asked for each step of making it bigger.
        if (p.PreferredMinimumWidth != width) p.PreferredMinimumWidth = width;
        if (p.PreferredMinimumHeight != height) p.PreferredMinimumHeight = height;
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
        if (!Full) wide = Native.Maximised(Handle);
        App.Settings.Change(p => p with { Window = [normal.X, normal.Y, normal.Width, normal.Height, wide ? 1 : 0] });
    }

    public bool Full => AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen;
    public void ToggleFull()
    {
        var full = !Full;
        if (full) wide = Native.Maximised(Handle);
        Native.FillScreen(Handle, full);
        AppWindow.SetPresenter(full ? AppWindowPresenterKind.FullScreen : AppWindowPresenterKind.Overlapped);
    }

    // MARK: The title bar

    private double buttons = 138, tall = 48;

    /// <summary>Room for the minimise, maximise and close buttons, also while they are hidden, so nothing moves when they come back.</summary>
    public double ButtonsWidth
    {
        get
        {
            if (AppWindow.TitleBar.RightInset is > 0 and var inset) buttons = inset / Scale;
            return Full ? 0 : buttons;
        }
    }

    /// <summary>At some scales Windows makes these buttons smaller than it says. Ours still have to be in line with them.</summary>
    public double ButtonsHeight
    {
        get
        {
            if (AppWindow.TitleBar.Height is > 0 and var height) tall = height / Scale;
            return tall;
        }
    }

    private RectInt32[] holes = [];

    /// <summary>The top of the window drags it around, except where our own buttons are.</summary>
    private void KeepButtonsClickable()
    {
        var k = View.XamlRoot?.RasterizationScale ?? 1;
        var next = View.InTitleBar.Where(b => b.ActualWidth > 0 && b.IsLoaded && Shown(b)).Select(b =>
        {
            var r = b.TransformToVisual(null).TransformBounds(new(0, 0, b.ActualWidth, b.ActualHeight));
            return new RectInt32((int)(r.X * k), (int)(r.Y * k), (int)Math.Ceiling(r.Width * k), (int)Math.Ceiling(r.Height * k));
        }).ToArray();
        if (next.SequenceEqual(holes)) return;
        edge.SetRegionRects(NonClientRegionKind.Passthrough, next);
        holes = next;
    }

    /// <summary>Whether neither it nor anything around it is hidden.</summary>
    public static bool Shown(DependencyObject e)
    {
        for (; e is not null; e = VisualTreeHelper.GetParent(e)) if (e is UIElement { Visibility: Visibility.Collapsed }) return false;
        return true;
    }

    private bool overVideo, faded, hidden;
    private (bool, bool, bool)? colours;

    /// <summary>White buttons on a video, and none while it plays undisturbed.</summary>
    public void DressButtons(bool overVideo, bool faded)
    {
        if ((overVideo, faded) == (this.overVideo, this.faded)) return;
        (this.overVideo, this.faded) = (overVideo, faded);
        DressButtons();
    }

    /// <summary>Windows draws these buttons itself, and refuses any change while it is doing that.</summary>
    private async void DressButtons()
    {
        for (var tries = 0; tries < 20; tries++)
        {
            try { DressNow(); return; }
            catch (COMException) { await Task.Delay(40); }
        }
    }

    private void DressNow()
    {
        var bar = AppWindow.TitleBar;
        if (hidden != faded)
        {
            // It ignores see-through colours. The documentation leaves out that there is a third height, for no buttons at all.
            bar.PreferredHeightOption = faded ? (TitleBarHeightOption)2 : TitleBarHeightOption.Tall;
            hidden = faded;
        }
        var dark = overVideo || View.ActualTheme == ElementTheme.Dark;
        var wanted = (overVideo, dark, Look.HighContrast);
        if (colours == wanted) return;
        bar.PreferredTheme = overVideo ? TitleBarTheme.Dark : TitleBarTheme.UseDefaultAppMode;
        if (Look.HighContrast) bar.ButtonForegroundColor = bar.ButtonInactiveForegroundColor = null;
        else
        {
            var tone = dark ? (byte)255 : (byte)0;
            Windows.UI.Color See(byte much) => Windows.UI.Color.FromArgb(much, tone, tone, tone);
            bar.ButtonBackgroundColor = bar.ButtonInactiveBackgroundColor = See(0);
            bar.ButtonForegroundColor = bar.ButtonHoverForegroundColor = See(255);
            bar.ButtonInactiveForegroundColor = See(140);
            bar.ButtonHoverBackgroundColor = See(24);
            bar.ButtonPressedBackgroundColor = See(16);
            bar.ButtonPressedForegroundColor = See(200);
        }
        colours = wanted;
    }
}
