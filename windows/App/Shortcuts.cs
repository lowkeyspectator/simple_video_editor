namespace SimpleVideoEditor.Views;

/// <summary>The list of keyboard shortcuts, with each key drawn as a key.</summary>
public sealed partial class Shortcuts : UserControl
{
    private static readonly (string Title, (string Keys, string What)[] Lines)[] groups =
    [
        ("Choosing a clip",
        [
            ("G", "Add the last few seconds"), ("I", "Start here"), ("O", "End here"), ("P", "Preview the clip"), ("Enter", "Add the clip to your highlights"),
            ("N", "Next loud moment"), ("B", "Previous loud moment"), ("S", "Split the open clip here"), ("Delete", "Remove the open clip"),
            ("+ −", "Zoom the trim strip"), ("Esc", "Cancel or go back"),
        ]),
        ("Playing",
        [
            ("Space", "Play or pause"), ("← →", "Back or forward one jump"), (", .", "Back or forward one frame"), ("J L", "Back or forward 5 seconds"),
            ("Home End", "To the beginning or the end"), ("[ ]", "Slower or faster"), ("E", "Play the end of your highlights"), ("F11", "Full screen"),
            ("Media keys", "Play, pause and skip, also from a headset or while another app is in front"),
        ]),
        ("Everywhere",
        [
            ("Ctrl Z", "Undo"), ("Ctrl Y", "Redo"), ("Ctrl E", "Export your highlights"), ("Ctrl O", "Add whole videos"), ("Ctrl F", "Search your videos"),
            ("Alt ↑ ↓", "Move the chosen clip in the list"), ("F1", "Show this list"),
        ]),
        ("Mouse and touch",
        [
            ("Wheel", "Frame by frame, with Shift ten at a time"), ("Ctrl Wheel", "Zoom the trim strip"), ("Side buttons", "Back or forward one jump"),
            ("Double-click", "Full screen"),
        ]),
    ];

    public Shortcuts()
    {
        var list = new StackPanel { Spacing = 20, Padding = new(12, 8, 28, 8) };
        foreach (var (title, lines) in groups)
        {
            var group = new StackPanel { Spacing = 6 };
            var heading = new TextBlock { Text = title, Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"], Margin = new(0, 0, 0, 2) };
            AutomationProperties.SetHeadingLevel(heading, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
            group.Children.Add(heading);
            foreach (var (keys, what) in lines) group.Children.Add(Line(keys, what));
            list.Children.Add(group);
        }
        // The arrow keys scroll it, so it has the keyboard first. It gets no frame for that, only when Tab brings the keyboard back.
        var all = new ScrollViewer { Content = list, MaxHeight = 476, Margin = new(-12, -8, -12, -8), IsTabStop = true };
        all.Loaded += (_, _) => Careful.Later(() => all.Focus(FocusState.Pointer));
        Content = all;
    }

    private static Grid Line(string keys, string what)
    {
        var line = new Grid { ColumnSpacing = 16, ColumnDefinitions = { new() { Width = new(Math.Min(136 * Look.TextScale, 230)) }, new() } };
        var caps = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        // Names of two words are one key. A comma is only three pixels wide, so its text gets all the room inside the key.
        foreach (var key in keys is "Side buttons" or "Media keys" ? [keys] : keys.Split(' '))
            caps.Children.Add(new Border
            {
                Style = (Style)Application.Current.Resources["KeyCapStyle"],
                Child = new TextBlock { Text = key, FontSize = 12, MinWidth = 10, HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center },
            });
        var words = new TextBlock { Text = what, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(words, 1);
        line.Children.Add(caps);
        line.Children.Add(words);
        return line;
    }
}
