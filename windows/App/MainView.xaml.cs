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
        dialogs = new(this);
        Motion.Appear(Stage, scale: 0.97f, seconds: 0.28);
        Motion.Appear(Clips, x: 40);
        Motion.Appear(Message, y: -20);
        Motion.Appear(DropHint, seconds: 0.15);
        Stage.Visibility = Visibility.Collapsed;
        // Also when a button under the pointer handles the press itself.
        Root.AddHandler(PointerPressedEvent, new PointerEventHandler(Pressed), handledEventsToo: true);
        editor.PropertyChanged += Changed;
        SizeChanged += (_, _) => Fit();
        LibraryCommands.SizeChanged += (_, _) => Fit();
        AppName.SizeChanged += (_, _) => Fit();
        Loaded += (_, _) => { Fit(); Focus(FocusState.Programmatic); };
    }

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
            case nameof(Editor.Export): _ = ShowExportAsync(); break;
            case nameof(Editor.Progress) when editor.Exporting:
                Native.Progress(window.Handle, editor.Progress);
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
        window.Title = editor.Showing is { Screen: Screen.Video, File: { } file } ? $"{new ClipName(file).Title} – simple_video_editor" : "simple_video_editor";
        if (watching && cinema is null) Stage.Children.Add(cinema = new());
        if (watching == (Stage.Visibility == Visibility.Visible)) return;
        Stage.Visibility = Look.When(watching);
        cinema!.Active = watching;
        Library.Visibility = Bar.Visibility = Look.Unless(watching);
        if (watching) cinema.Focus(FocusState.Programmatic);
        else
        {
            window.DressButtons(overVideo: false, faded: false);
            if (window.Full) window.ToggleFull();
            Focus(FocusState.Programmatic);
        }
    }

    /// <summary>The picture that was clicked grows into the video, so it is clear where it went.</summary>
    public void FlyFrom(VideoCard card)
    {
        if (cinema is null) Stage.Children.Add(cinema = new());
        cinema.Cover(card.Picture.Source);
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
            Clips.RequestedTheme = editor.Showing.Screen == Screen.Library ? ElementTheme.Default : ElementTheme.Dark;
            Clips.Visibility = Beside.Visibility = Look.When(value);
            if (value) Clips.Arrive(); else ((Control?)cinema ?? this).Focus(FocusState.Programmatic);
            cinema?.Update();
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
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.IsCaptionVisible = false;
        e.Handled = true;
        // Over the list of clips, a line there shows the exact place instead.
        DropHint.Visibility = Look.Unless(Browsing && Clips.Aim(e));
    }

    private void FilesGone(object sender, DragEventArgs e)
    {
        DropHint.Visibility = Visibility.Collapsed;
        Clips.Aim(null);
    }

    private async void FilesDropped(object sender, DragEventArgs e)
    {
        DropHint.Visibility = Visibility.Collapsed;
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.Handled = true;
        int? place = Browsing && Clips.Aim(e) ? Clips.Aimed : null;
        Clips.Aim(null);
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
        LibraryCommands.Margin = new(0, 0, right + 8, 0);
        LibraryCommands.Brief = width < 720;
        AppName.Visibility = Look.When(width > 860);
        // In the middle of the window, or as near to it as the buttons leave room.
        double from = AppName.ActualWidth + 60, to = width - right - LibraryCommands.ActualWidth - 20;
        SearchBox.Width = Math.Clamp(to - from, 120, 360);
        SearchBox.Margin = new(Math.Clamp((width - SearchBox.Width) / 2, from, Math.Max(from, to - SearchBox.Width)), 0, 0, 0);
        cinema?.Fit(width, right);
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
