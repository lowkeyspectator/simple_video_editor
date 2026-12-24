using System.ComponentModel;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace SimpleVideoEditor.Views;

/// <summary>Everything inside the window: the library, the player over it, and what floats above both.</summary>
public sealed partial class MainView : UserControl
{
    private readonly Editor editor = App.Editor;
    private readonly MainWindow window;
    private readonly Dialogs dialogs;
    private CinemaView? cinema;

    public UIElement DragArea => Drag;

    public MainView(MainWindow window)
    {
        this.window = window;
        InitializeComponent();
        AppName.Text = App.Called;
        dialogs = new(this);
        Motion.Appear(Stage, scale: 0.97f, seconds: 0.28);
        Motion.Appear(Clips, x: 40);
        Motion.Appear(Message, y: -20);
        Motion.Appear(DropHint, seconds: 0.15);
        Stage.Visibility = Visibility.Collapsed;
        // Also when a button under the pointer handles the press itself.
        Root.AddHandler(PointerPressedEvent, new PointerEventHandler(Pressed), handledEventsToo: true);
        foreach (var end in (RoutedEvent[])[PointerReleasedEvent, PointerCanceledEvent, PointerCaptureLostEvent])
            Root.AddHandler(end, new PointerEventHandler((_, _) => Careful.Later(KeepFocus, Microsoft.UI.Dispatching.DispatcherQueuePriority.Low)), handledEventsToo: true);
        Clips.Hovers += Hint;
        editor.PropertyChanged += Changed;
        Library.Filled += () => filled.TrySetResult();
        Look.Desktop.TextScaleFactorChanged += (_, _) => Careful.Later(Fit);
        // A mistake in one of these would come back for ever, because XAML starts over with its layout.
        SizeChanged += (_, _) => Careful.Do(Fit);
        LibraryCommands.SizeChanged += (_, _) => Careful.Do(Fit);
        AppName.SizeChanged += (_, _) => Careful.Do(Fit);
        Loaded += (_, _) =>
        {
            XamlRoot.Changed += (_, _) => Fit();        // the window went to a screen with another scale
            Fit();
            Focus(FocusState.Programmatic);
        };
    }

    private readonly TaskCompletionSource filled = new();
    /// <summary>Done once there is something to see.</summary>
    public Task Filled => filled.Task;

    protected override Microsoft.UI.Xaml.Automation.Peers.AutomationPeer OnCreateAutomationPeer() => new AreaPeer(this);

    /// <summary>The window has an animation of its own when it opens. Ours only begin after that.</summary>
    public void Appeared() => Motion.Appear(Library, scale: 1.03f);

    public void TitleBarMoved(Windows.Foundation.Point point) => cinema?.Moved(point);

    /// <summary>The parts of the title bar that can be clicked.</summary>
    public FrameworkElement[] InTitleBar => cinema is { Active: true } ? cinema.InTitleBar : [SearchBox, LibraryCommands];

    /// <summary>On Windows 10 there is nothing behind the window that could shine through.</summary>
    public void Solid() => Root.Background = (Brush)Application.Current.Resources["ApplicationPageBackgroundThemeBrush"];

    private void Changed(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(Editor.Showing): Switch(); break;
            case nameof(Editor.Toast): Tell(); break;
            case nameof(Editor.Problem) when editor.Problem is not null: _ = ExplainAsync(); break;
            case nameof(Editor.Fetching) when Messages.Children.Count == 1: Messages.Children.Insert(0, new DownloadCard()); break;
            case nameof(Editor.Export): Entitle(); _ = ShowExportAsync(); break;
            case nameof(Editor.Progress) when editor.Exporting:
                Native.Progress(window.Handle, editor.Progress);
                Entitle();
                export?.Move();
                break;
            case nameof(Editor.Shots) when editor.Shots.Count == 0: Browsing = false; break;
            case nameof(Editor.Videos): SearchBox.Visibility = Look.When(editor.Videos.Count > 4 || SearchBox.Text.Length > 0); break;
        }
    }

    // MARK: Going from the library to a video and back

    private void Switch()
    {
        Browsing = false;
        var watching = editor.Showing.Screen != Screen.Library;
        Entitle();
        if (watching == (Stage.Visibility == Visibility.Visible)) return;
        var player = Cinema();
        Stage.Visibility = Look.When(watching);
        player.Active = watching;
        Library.Visibility = Bar.Visibility = Look.Unless(watching);
        if (watching)
        {
            player.Focus(FocusState.Programmatic);
            filled.TrySetResult();
        }
        else
        {
            window.DressButtons(overVideo: false, faded: false);
            if (window.Full) window.ToggleFull();
            // Back to the video that was open, so the next one is one key away.
            if (opened is null || !Library.GoTo(opened)) Focus(FocusState.Programmatic);
        }
    }

    /// <summary>The window's name, which is also what the taskbar shows of a minimized one. So it says how far an export is.</summary>
    private void Entitle()
    {
        var title = editor.Exporting ? $"{Look.Percent(editor.Progress)} · {App.Called}"
            : editor.Showing is { Screen: Screen.Video, File: { } file } ? $"{new ClipName(file).Title} – {App.Called}" : App.Called;
        if (window.Title != title) window.Title = title;
    }

    private string? opened;

    /// <summary>Only made when the first video opens, which lets the window appear sooner.</summary>
    private CinemaView Cinema()
    {
        if (cinema is null)
        {
            Stage.Children.Add(cinema = new());
            FullChanged(window.Full);
            // The video comes first. A Windows without them plays it all the same.
            Careful.Later(() => _ = new MediaKeys(window.Handle, () => dialogs.Any), Microsoft.UI.Dispatching.DispatcherQueuePriority.Low);
        }
        return cinema;
    }

    /// <summary>The picture that was clicked grows into the video, so it is clear where it went.</summary>
    public void FlyFrom(VideoCard card)
    {
        opened = card.Video?.File;
        Cinema().Cover(card.Picture.Source);
        if (Motion.On && card.Picture.Source is not null) ConnectedAnimationService.GetForCurrentView().PrepareToAnimate("video", card.Picture);
    }

    // MARK: The clips

    /// <summary>Shows the list of clips over whatever is on screen.</summary>
    public bool Browsing
    {
        get => Clips.Visibility == Visibility.Visible;
        set
        {
            value &= editor.Shots.Count > 0;
            if (Browsing == value) return;
            Clips.OverVideo = editor.Showing.Screen != Screen.Library;
            Clips.Visibility = Beside.Visibility = Look.When(value);
            Fit();
            if (value) Clips.Arrive(); else TakeFocus();
        }
    }

    private void PutAway(object sender, TappedRoutedEventArgs e) => Browsing = false;

    // MARK: Messages

    private void Tell()
    {
        if (editor.Toast is not { } toast) { Message.Visibility = Visibility.Collapsed; return; }
        MessageWords.Text = toast.Text;
        MessageTrim.Visibility = Look.When(toast.Added is not null);
        MessageUndo.Visibility = Look.When(toast.Added is not null || toast.Undoes);
        Message.Visibility = Visibility.Visible;
        Look.Announce(MessageWords, toast.Text);
    }

    private void TrimAdded(object sender, RoutedEventArgs e) { if (editor.Toast?.Added is { } id) editor.Show(Showing.Trim(id)); }
    private void UndoIt(object sender, RoutedEventArgs e) => editor.Undo();

    // MARK: Dropped files

    private void FilesOver(object sender, DragEventArgs e)
    {
#if DRIVE
        var offer = $"{string.Join(", ", e.DataView.AvailableFormats)}\n";
        var notes = Path.Combine(App.Home, "offered.txt");
        if (!File.Exists(notes) || !File.ReadAllText(notes).EndsWith(offer)) File.AppendAllText(notes, offer);
#endif
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.IsCaptionVisible = false;
        e.Handled = true;
        Hint(e);
    }

    /// <summary>Over the list of clips, a gap there shows the exact place instead.</summary>
    private void Hint(DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.StorageItems)) DropHint.Visibility = Look.Unless(Browsing && Clips.Aim(e) is not null);
    }

    private void FilesGone(object sender, DragEventArgs e) => DropHint.Visibility = Visibility.Collapsed;

    private async void FilesDropped(object sender, DragEventArgs e)
    {
        DropHint.Visibility = Visibility.Collapsed;
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.Handled = true;
        var place = Browsing ? Clips.Aim(e) : null;
        var wait = e.GetDeferral();
        var items = await e.DataView.GetStorageItemsAsync();
        wait.Complete();
        if (items is [StorageFolder folder]) { editor.Folder = folder.Path; editor.GoHome(); }
        else await editor.AddWholeAsync(items.OfType<StorageFile>().Select(f => f.Path), place);
    }

    // MARK: Size

    private void Fit()
    {
        var width = ActualWidth;
        var right = window.ButtonsWidth;
        Bar.Height = Drag.Height = window.ButtonsHeight;
        // Bigger text needs a wider window for the same words.
        var roomy = width / Look.TextScale;
        LibraryCommands.Margin = new(0, 0, right + 8, 0);
        LibraryCommands.Brief = roomy < 720;
        var named = roomy > 860;
        AppName.Visibility = Look.When(named);
        // In the middle of the window, or as near to it as the buttons leave room. What is hidden still says how wide it was.
        double from = (named ? AppName.ActualWidth : 0) + 60, to = width - right - LibraryCommands.ActualWidth - 20;
        SearchBox.Width = Math.Clamp(to - from, 120, 360);
        SearchBox.Margin = new(Math.Clamp((width - SearchBox.Width) / 2, from, Math.Max(from, to - SearchBox.Width)), 0, 0, 0);
        Clips.Width = Math.Min(340 * (1 + (Look.TextScale - 1) / 2), Math.Max(280, width - 24));
        // The list of clips lies over the right side. What belongs in the middle moves over for it, if there is room.
        var covered = Browsing && width - Clips.Width >= 572 ? Clips.Width + 12 : 0;
        Clips.OverButtons = covered == 0;
        Messages.Margin = new(16, 64, 16 + covered, 0);
        cinema?.Fit(width, right, covered);
    }

    public void FullChanged(bool full)
    {
        Fit();
        cinema?.FullChanged(full);
    }

    private void Searched(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs e) => Library.Search = sender.Text;

    /// <summary>The mouse's side buttons go back and forward in small steps.</summary>
    private void Pressed(object sender, PointerRoutedEventArgs e)
    {
        var buttons = e.GetCurrentPoint(this).Properties;
        if (!buttons.IsXButton1Pressed && !buttons.IsXButton2Pressed) return;
        e.Handled = true;
        editor.Nudge(buttons.IsXButton1Pressed ? -1 : 1);
    }
}
