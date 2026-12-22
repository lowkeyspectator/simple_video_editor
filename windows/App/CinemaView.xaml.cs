using System.ComponentModel;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.System;

namespace SimpleVideoEditor.Views;

/// <summary>The video fills the window. Everything else floats over it, and goes away while it plays.</summary>
public sealed partial class CinemaView : UserControl
{
    private readonly Editor editor = App.Editor;
    private readonly Chrome chrome = new();
    private readonly Follower follower;

    public CinemaView()
    {
        InitializeComponent();
        follower = new(time => Shown ? Dock.NextChange(time) : double.PositiveInfinity);
        App.Player.Screen += chain => Native.Show(Film, chain);
        Native.Show(Film, App.Player.SwapChain);
        Film.SizeChanged += (_, _) => Careful.Do(FitFilm);
        Film.CompositionScaleChanged += (_, _) => FitFilm();
        Collection.OverVideo = true;
        Motion.Appear(Controls, seconds: 0.23);
        Motion.Fade(Still, 0.2);
        chrome.Changed += Update;
        editor.PropertyChanged += Changed;
        editor.Head.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(Playhead.Playing)) PlayingChanged(); };
        // An open menu has the pointer, so the controls it belongs to wait.
        foreach (var menu in (FlyoutBase[])[Area.ContextFlyout, .. Collection.Flyouts, .. Dock.Flyouts])
        {
            menu.Opened += (s, _) => chrome.Hold(s!, true);
            menu.Closed += (s, _) => chrome.Hold(s!, false);
        }
    }

    protected override Microsoft.UI.Xaml.Automation.Peers.AutomationPeer OnCreateAutomationPeer() => new AreaPeer(this);

    /// <summary>On screen, instead of the library.</summary>
    public bool Active
    {
        get;
        set
        {
            field = value;
            if (value)
            {
                chrome.Reveal();
                ConnectedAnimationService.GetForCurrentView().GetAnimation("video")?.TryStart(Still);
                Describe();
            }
            Update();
        }
    }

    public FrameworkElement[] InTitleBar => [Leave, Tools];

    /// <summary>Fills in for the video until it is there.</summary>
    public void Cover(ImageSource? picture)
    {
        Still.Source = picture;
        Still.Opacity = 1;
        Still.Visibility = Look.When(picture is not null);
    }

    private void Changed(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(Editor.Showing): chrome.Reveal(); Describe(); Arrived(); break;
            case nameof(Editor.Selection) or nameof(Editor.PlayingShot) or nameof(Editor.Shots) or nameof(Editor.CanUndo) or nameof(Editor.Duration): Describe(); break;
            case nameof(Editor.Ready): Arrived(); break;
            // The download has a display of its own.
            case nameof(Editor.Fetching) when editor.Fetching is null || Waiting.IsActive: Arrived(); break;
        }
    }

    private async void Arrived()
    {
        var ready = editor.Ready;
        if (ready)
        {
            Still.Opacity = 0;
            Look.Spin(Waiting, false);
            await Task.Delay(220);
            if (editor.Ready) Cover(null);
        }
        else
        {
            // Most videos open in no time. Only a slow one gets a sign that it is coming.
            await Task.Delay(500);
            Look.Spin(Waiting, !editor.Ready && Active && editor.Problem is null && editor.Fetching is null);
            AutomationProperties.SetName(Waiting, editor.Showing.Screen == Screen.Reel ? "Preparing highlights" : "Opening video");
        }
        Update();
    }

    private bool Trimming => editor.Selection is not null || editor.Editing is not null;

    private void Describe()
    {
        var choosing = editor.IsLibraryVideo && editor.Selection is not null;
        var (words, name) = editor.Showing switch
        {
            { Screen: Screen.Video, File: { } file } => choosing ? ("Cancel", "Cancel the selection") : (new ClipName(file).Title, "All videos"),
            { Screen: Screen.Clip, Clip: var id } => ($"Trim clip {editor.Shots.TakeWhile(s => s.Id != id).Count() + 1}", "Go back"),
            { Screen: Screen.Reel } => ($"Highlights  ·  {(editor.PlayingShot ?? 0) + 1} of {editor.Shots.Count}", "Go back"),
            _ => ("Videos", "All videos"),
        };
        BackWords.Text = words;
        BackIcon.Glyph = choosing ? "\uE711" : "\uE72B";
        AutomationProperties.SetName(Back, $"{name}, {words}");
        AutomationProperties.SetName(this, choosing ? "Choosing a clip" : words);
        ToolTipService.SetToolTip(Back, name);

        TrimTools.Visibility = Look.When(Trimming && editor.Showing.Screen != Screen.Reel);
        TrimTools.IsHitTestVisible = editor.Duration > 0;
        UndoTrim.Visibility = Look.When(editor.CanUndo);
        Collection.OnlyMore = Trimming;
        var step = Look.Seconds(editor.Jump);
        foreach (var (button, way) in new[] { (StepBack, "Back"), (StepForward, "Forward") })
        {
            AutomationProperties.SetName(button, $"{way} {step}");
            ToolTipService.SetToolTip(button, $"{way} {step}. Hold to repeat.");
        }
        Update();
    }

    private bool Shown => Controls.Visibility == Visibility.Visible;

    /// <summary>
    /// Shows or hides the controls. The title bar's own buttons and the pointer go with them. They really go: what is
    /// only see-through would still be drawn with every picture of the video.
    /// </summary>
    public void Update()
    {
        var shown = !editor.Head.Playing || Trimming || !chrome.Idle || editor.Duration == 0 || App.Window.View.Browsing;
        if (shown != Shown)
        {
            // A button that isn't there any more can't have the keyboard.
            if (!shown && Look.HasFocus(Controls)) Focus(FocusState.Programmatic);
            Controls.Visibility = Look.When(shown);
            follower.Follow();
        }
        if (!Look.Laying) Dock.Visibility = Look.When(editor.Duration > 0);
        Backwards.Visibility = Forwards.Visibility = compact ? Visibility.Collapsed : Dock.Visibility;
        if (Active) App.Window.DressButtons(overVideo: true, faded: !shown);
        Native.HidePointer(Active && !shown);
    }

    private void PlayingChanged()
    {
        chrome.Reveal();
        Update();
        follower.Follow();
    }

    /// <summary>The player paints every pixel of the film itself, black edges too, so it has to know how many there are.</summary>
    private void FitFilm() => App.Player.Fit((int)Math.Round(Film.ActualWidth * Film.CompositionScaleX), (int)Math.Round(Film.ActualHeight * Film.CompositionScaleY), Film.CompositionScaleX);

    public void Reveal() => chrome.Reveal();
    public void Moved(Windows.Foundation.Point point) => chrome.Moved(point);
    public void KeyboardUsed() => chrome.Keyboard = true;

    // MARK: Size

    private bool compact;

    /// <param name="right">Room for the window's buttons.</param>
    /// <param name="covered">How much of the right side lies under the list of clips.</param>
    public void Fit(double width, double right, double covered)
    {
        // Bigger text needs a wider window for the same buttons.
        width /= Look.TextScale;
        compact = width < 640;
        var full = App.Window.Full;
        Top.Height = full ? 72 : App.Window.ButtonsHeight;
        Top.Padding = full ? new(16, 0, 16, 0) : new(8, 0, right + 8, 0);
        StartWords.Text = compact ? "Start" : "Start here";
        EndWords.Text = compact ? "End" : "End here";
        Collection.Brief = width < 900;
        Dock.Margin = compact ? new(12, 0, 12 + covered, 12) : new(24, 0, 24 + covered, 24);
        Forwards.Margin = new(16, 0, 16 + covered, 0);
        Dock.Listed = App.Window.View.Browsing;
        Dock.Fit(width - covered / Look.TextScale);
        Update();
    }

    public void FullChanged(bool full) => Collection.FullChanged(full);

    // MARK: Buttons

    private void Leaving(object sender, RoutedEventArgs e) => Return();

    public void Return()
    {
        if (editor.IsLibraryVideo && editor.Selection is not null) editor.Selection = null;
        else if (editor.IsLibraryVideo) editor.GoHome();
        else editor.Close();
    }

    private void Starts(object sender, RoutedEventArgs e) => editor.MarkStart();
    private void Ends(object sender, RoutedEventArgs e) => editor.MarkEnd();
    private void Undoes(object sender, RoutedEventArgs e) => editor.Undo();
    private void Earlier(object sender, RoutedEventArgs e) => editor.Nudge(-1);
    private void Later(object sender, RoutedEventArgs e) => editor.Nudge(1);

    private void AreaMenu(object sender, object e)
    {
        var name = editor.Showing switch
        {
            { Screen: Screen.Reel } => "Highlights",
            { Screen: Screen.Clip, Clip: var id } => $"Clip {editor.Shots.TakeWhile(s => s.Id != id).Count() + 1}",
            { File: { } file } => new ClipName(file).Title,
            _ => "Video",
        };
        var items = Menus.Opening(sender, name);
        items.Add(Menus.Item(Look.PlayName(editor.Head.Playing), Look.PlayIcon(editor.Head.Playing), editor.TogglePlay, "Space"));
        items.Add(new MenuFlyoutSeparator());
        items.Add(Menus.Item("Back one frame", "\uE76B", () => editor.Step(-1), ","));
        items.Add(Menus.Item("Forward one frame", "\uE76C", () => editor.Step(1), "."));
        if (editor.Showing.Screen != Screen.Reel)
        {
            items.Add(new MenuFlyoutSeparator());
            items.Add(Menus.Item("Start here", null, editor.MarkStart, "I"));
            items.Add(Menus.Item("End here", null, editor.MarkEnd, "O"));
            if (editor.Selection is not null) items.Add(Menus.Item("Preview", null, editor.PlaySelection, "P"));
        }
        items.Add(new MenuFlyoutSeparator());
        items.Add(Menus.Item(App.Window.Full ? "Leave full screen" : "Full screen", App.Window.Full ? "\uE73F" : "\uE740", App.Window.ToggleFull, "F11"));
    }

    // MARK: Pointer and touch

    private void PointerMoves(object sender, PointerRoutedEventArgs e)
    {
        // A finger shows and hides them with a tap.
        if (e.Pointer.PointerDeviceType != PointerDeviceType.Touch) chrome.Moved(e.GetCurrentPoint(this).Position);
    }

    private void Holds(object sender, PointerRoutedEventArgs e) => chrome.Hold(sender, true);
    private void LetsGo(object sender, PointerRoutedEventArgs e) => chrome.Hold(sender, false);

    private bool aside;
    /// <summary>The wheel and the side buttons of a mouse count as a tap as well, but only the main button plays and pauses.</summary>
    private void Pressed(object sender, PointerRoutedEventArgs e) =>
        aside = e.GetCurrentPoint(Area).Properties is { IsMiddleButtonPressed: true } or { IsXButton1Pressed: true } or { IsXButton2Pressed: true };

    private void Clicked(object sender, TappedRoutedEventArgs e)
    {
        if (aside) return;
        if (e.PointerDeviceType == PointerDeviceType.Touch)
        {
            // A finger has no other way to bring the controls back without stopping the video.
            if (editor.Head.Playing) chrome.Toggle();
            return;
        }
        chrome.Keyboard = false;
        editor.TogglePlay();
    }

    private void ClickedTwice(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (aside) return;
        if (e.PointerDeviceType == PointerDeviceType.Touch)
        {
            editor.Skip(e.GetPosition(Area).X < Area.ActualWidth / 2 ? -5 : 5);
            chrome.Reveal();
            return;
        }
        editor.TogglePlay();        // undoes what the first click did
        App.Window.ToggleFull();
    }

    private double left;

    /// <summary>The wheel goes frame by frame, ten at a time with Shift. With Ctrl, or two fingers pinching, it zooms the trim strip.</summary>
    private void Turned(object sender, PointerRoutedEventArgs e)
    {
        if (editor.Duration <= 0) return;
        e.Handled = true;
        chrome.Reveal();
        var wheel = e.GetCurrentPoint(this).Properties;
        double turn = wheel.IsHorizontalMouseWheel ? -wheel.MouseWheelDelta : wheel.MouseWheelDelta;
        if (e.KeyModifiers.HasFlag(VirtualKeyModifiers.Control)) { Zoom(Math.Pow(1.25, turn / 120)); return; }
        // A wheel turns in whole notches of 120. A touchpad sends small amounts, and more of them.
        left -= turn % 120 == 0 ? turn / 120 : turn / 12;
        var whole = Math.Truncate(left);
        if (whole == 0) return;
        left -= whole;
        editor.Step((int)whole * (e.KeyModifiers.HasFlag(VirtualKeyModifiers.Shift) ? 10 : 1));
    }

    private void Zoom(double by)
    {
        if (editor.Selection is not null) editor.Zoom(Math.Min(editor.Span, editor.Duration) / Math.Clamp(by, 0.2, 5));
    }

    private double swiped;
    private void SwipeBegins(object sender, ManipulationStartedRoutedEventArgs e) => swiped = 0;

    /// <summary>A finger across the picture moves frame by frame, two fingers zoom the trim strip.</summary>
    private void Swiped(object sender, ManipulationDeltaRoutedEventArgs e)
    {
        if (e.PointerDeviceType == PointerDeviceType.Mouse) return;
        if (e.Delta.Scale != 1) { Zoom(e.Delta.Scale); return; }
        swiped += e.Delta.Translation.X / 8;
        var whole = Math.Truncate(swiped);
        if (whole == 0) return;
        swiped -= whole;
        editor.Step((int)whole);
    }
}
