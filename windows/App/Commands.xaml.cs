using System.ComponentModel;

namespace SimpleVideoEditor.Views;

/// <summary>Plays the highlights, shows their clips, and holds everything else in one menu. Stays at the top right.</summary>
public sealed partial class Commands : UserControl
{
    private readonly Editor editor = App.Editor;

    public Commands()
    {
        InitializeComponent();
        editor.PropertyChanged += Changed;
        Update();
    }

    /// <summary>Over a video there is also a button for full screen.</summary>
    public bool OverVideo { set => FullScreen.Visibility = Look.When(value); }

    /// <summary>While trimming, the rest of the highlights is out of the way.</summary>
    public bool OnlyMore { get; set { if (field != value) { field = value; Update(); } } }

    public IEnumerable<Microsoft.UI.Xaml.Controls.Primitives.FlyoutBase> Flyouts => [PlayReel.ContextFlyout, More.Flyout];

    /// <summary>In a narrow window the icons have to do.</summary>
    public bool Brief { set => PlayWords.Visibility = Look.Unless(value); }

    private void Changed(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(Editor.Shots) or nameof(Editor.Showing)) Update();
        if (e.PropertyName is nameof(Editor.Toast) && editor.Toast?.Added is not null) Motion.Bounce(ClipsIcon);
    }

    private void Update()
    {
        var count = editor.Shots.Count;
        PlayReel.Visibility = Look.When(count > 0 && !OnlyMore && editor.Showing.Screen != Screen.Reel);
        ShowClips.Visibility = Look.When(count > 0 && !OnlyMore);
        Count.Text = count.ToString();
        AutomationProperties.SetName(PlayReel, $"Play highlights, {Clock.Text(editor.Total)}");
        AutomationProperties.SetName(ShowClips, count == 1 ? "Show your clip" : $"Show all {count} clips");
        ToolTipService.SetToolTip(PlayReel, $"Play highlights ({Clock.Text(editor.Total)})");
    }

    /// <summary>The window went to or from full screen.</summary>
    public void FullChanged(bool full)
    {
        FullIcon.Glyph = full ? "\uE73F" : "\uE740";
        AutomationProperties.SetName(FullScreen, full ? "Leave full screen" : "Full screen");
        ToolTipService.SetToolTip(FullScreen, full ? "Leave full screen (F11)" : "Full screen (F11)");
    }

    private void Play(object sender, RoutedEventArgs e) => editor.Show(Showing.Reel, play: true);
    private void Browse(object sender, RoutedEventArgs e) => App.Window.View.Browsing = !App.Window.View.Browsing;
    private void Full(object sender, RoutedEventArgs e) => App.Window.ToggleFull();
    private void MoreMenu(object sender, object e) => Menus.FillMore((MenuFlyout)sender);

    private void PlayMenu(object sender, object e)
    {
        var menu = (MenuFlyout)sender;
        menu.Items.Clear();
        menu.Items.Add(Menus.Item("Play from the beginning", "\uE768", () => editor.Show(Showing.Reel, play: true)));
        menu.Items.Add(Menus.Item("Play the ending", "\uE893", editor.PlayEnding, "E"));
    }
}
