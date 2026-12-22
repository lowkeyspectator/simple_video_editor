using System.ComponentModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace SimpleVideoEditor.Views;

/// <summary>What is added to the clips as a whole: music under all of them, and fades from one to the next.</summary>
public sealed partial class FinishControls : UserControl
{
    private const string About = "Plays under all of your clips, repeats if it is shorter, and fades out at the end.";
    private readonly Editor editor = App.Editor;
    private readonly DispatcherQueueTimer rest = DispatcherQueue.GetForCurrentThread().CreateTimer();
    // Where the knob of the volume is, until that has been taken over.
    private double? wanted;
    private bool filling;

    public FinishControls()
    {
        InitializeComponent();
        Explained.Text = About;
        rest.Interval = TimeSpan.FromSeconds(0.4);
        rest.IsRepeating = false;
        rest.Tick += (_, _) => Careful.Do(Keep);
        SizeChanged += (_, _) => Careful.Do(Arrange);
        editor.PropertyChanged += Changed;
        Update();
    }

    private void Changed(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(Editor.Finish) or nameof(Editor.AddingMusic)) Update();
    }

    private void Update()
    {
        var (music, fade) = (editor.Finish.Music, editor.Finish.Fade);
        AddIcon.Visibility = Look.Unless(editor.AddingMusic);
        Look.Spin(Adding, editor.AddingMusic);
        AddWords.Text = editor.AddingMusic ? "Adding…" : "Add music";
        AutomationProperties.SetName(Add, editor.AddingMusic ? "Adding music" : "Add music");
        ToolTipService.SetToolTip(Add, editor.AddingMusic ? null : "Play a song under all of your clips");
        if (music is null || editor.AddingMusic) Swap(Song, Add); else Swap(Add, Song);

        if (music is not null)
        {
            var level = wanted ?? music.Loudness;
            SongIcon.Glyph = level == 0 ? "\uE74F" : "\uEC4F";
            SongWords.Text = Heading.Text = music.Title;
            Level.Text = Menus.Level(level);
            AutomationProperties.SetName(Song, $"Music, {music.Title}, {(level == 0 ? "muted" : $"volume {Look.Percent(level)}")}");
            ToolTipService.SetToolTip(Song, $"{music.Title}\n{About}");
            filling = true;
            if (wanted is null) Volume.Value = Math.Round(level * 100);
            filling = false;
        }

        BetweenWords.Text = fade switch { Fade.Black => "Fade to black", Fade.Crossfade => "Crossfade", _ => "No fades" };
        AutomationProperties.SetName(Between, $"Fades between clips, {Said(fade)}");
        BetweenDisc.Style = (Style)Resources[fade == Fade.None ? "DiscOff" : "DiscOn"];
        BetweenIcon.Style = (Style)Resources[fade == Fade.None ? "IconOff" : "IconOn"];
    }

    /// <summary>One button takes the place of the other, and the keyboard stays there.</summary>
    private static void Swap(Control old, Control next)
    {
        var focused = Look.HasFocus(old);
        next.Visibility = Visibility.Visible;
        if (focused) next.Focus(As(old));
        old.Visibility = Visibility.Collapsed;
    }

    /// <summary>Someone who uses the keyboard needs to see where it is, and presses a button with the space bar.</summary>
    private static FocusState As(object last) => ((Control)last).FocusState == FocusState.Keyboard ? FocusState.Keyboard : FocusState.Programmatic;

    /// <summary>With big text there is no room for the words of both next to each other.</summary>
    private void Arrange()
    {
        var stacked = ActualWidth < 280 * Look.TextScale;
        foreach (var button in (FrameworkElement[])[Add, Song, Between]) Grid.SetColumnSpan(button, stacked ? 2 : 1);
        Grid.SetColumn(Between, stacked ? 0 : 1);
        Grid.SetRow(Between, stacked ? 1 : 0);
        Both.RowSpacing = stacked ? 8 : 0;
    }

    // MARK: Music

    private void Picks(object sender, RoutedEventArgs e) => _ = PickAsync();

    private void Replaces(object sender, RoutedEventArgs e)
    {
        PutAway(sender);
        _ = PickAsync();
    }

    private async Task PickAsync()
    {
        if (editor.AddingMusic) return;
        var before = editor.Finish.Music;
        await App.Window.View.PickMusicAsync();
        if (editor.Finish.Music is { } music && music != before) Look.Announce(this, $"Music added, {music.Title}");
    }

    private void Removes(object sender, RoutedEventArgs e)
    {
        PutAway(sender);
        editor.RemoveMusic();
    }

    // As wide as both buttons, without its own edge.
    private void Opens(object sender, object e) => Sheet.Width = ActualWidth - 2;

    /// <summary>The keyboard goes back to the button at once, because that is about to change.</summary>
    private void PutAway(object pressed)
    {
        var focus = As(pressed);
        Song.Flyout.Hide();
        Song.Focus(focus);
    }

    private void Moves(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (filling) return;
        wanted = Math.Round(e.NewValue) / 100;
        Update();
        rest.Stop();
        rest.Start();
    }

    private void Closes(object sender, object e) => Keep();

    /// <summary>Takes the volume over once the knob rests. Before that, the highlights would start over with every step of it, and undo would go back through all of them.</summary>
    private void Keep()
    {
        rest.Stop();
        if (wanted is not { } level) return;
        wanted = null;
        editor.SetMusicLevel(level);
    }

    // MARK: Fades

    private static string Said(Fade fade) => fade switch { Fade.Black => "Fade through black", Fade.Crossfade => "Crossfade", _ => "None" };

    private void Fades(object sender, object e)
    {
        var menu = (MenuFlyout)sender;
        menu.Items.Clear();
        foreach (var item in Menus.Choices("Between clips", Enum.GetValues<Fade>(), editor.Finish.Fade, Said, editor.SetFade)) menu.Items.Add(item);
    }
}
