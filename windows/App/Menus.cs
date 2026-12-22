using Windows.System;

namespace SimpleVideoEditor.Views;

/// <summary>Menus are filled each time they open, so they always fit what is on screen.</summary>
public static class Menus
{
    private static readonly Editor editor = App.Editor;

    /// <param name="keys">Shown at the end of the line. The key itself is handled in one place, in Keys.cs.</param>
    public static MenuFlyoutItem Item(string text, string? glyph, Action run, string? keys = null, bool enabled = true)
    {
        var item = new MenuFlyoutItem { Text = text, IsEnabled = enabled };
        if (glyph is not null) item.Icon = new FontIcon { Glyph = glyph };
        if (keys is not null) item.KeyboardAcceleratorTextOverride = keys;
        item.Click += (_, _) => run();
        return item;
    }

    /// <summary>A choice of one value out of a few.</summary>
    public static MenuFlyoutSubItem Choice<T>(string text, string? glyph, IEnumerable<T> values, T now, Func<T, string> name, Action<T> choose)
    {
        var menu = new MenuFlyoutSubItem { Text = text };
        if (glyph is not null) menu.Icon = new FontIcon { Glyph = glyph };
        foreach (var item in Choices(text, values, now, name, choose)) menu.Items.Add(item);
        return menu;
    }

    public static IEnumerable<MenuFlyoutItemBase> Choices<T>(string group, IEnumerable<T> values, T now, Func<T, string> name, Action<T> choose)
    {
        foreach (var value in values)
        {
            var item = new RadioMenuFlyoutItem { Text = name(value), GroupName = group, IsChecked = EqualityComparer<T>.Default.Equals(value, now) };
            item.Click += (_, _) => choose(value);
            yield return item;
        }
    }

    private static string Pace(double pace) => pace == 1 ? "Normal" : Look.Rate(pace);
    public static string Level(double level) => level == 0 ? "Muted" : Look.Percent(level);

    /// <summary>Slow motion and sound for one clip.</summary>
    public static void AddClipChoices(IList<MenuFlyoutItemBase> items, Shot shot)
    {
        items.Add(Choice("Clip speed", "\uEC4A", Editor.Paces, shot.Pace, Pace, v => editor.SetPace(shot.Id, v)));
        items.Add(Choice("Clip volume", "\uE767", Editor.Levels, shot.Loudness, Level, v => editor.SetLevel(shot.Id, v)));
    }

    public static void AddSpeeds(IList<MenuFlyoutItemBase> items)
    {
        foreach (var item in Choices("Playback speed", Editor.Rates, editor.Rate, Look.Rate, editor.SetRate)) items.Add(item);
    }

    /// <summary>
    /// Empties a menu that is about to open and gives it a name, which screen readers say first. Only a style reaches the
    /// part that has the name.
    /// </summary>
    public static IList<MenuFlyoutItemBase> Opening(object sender, string name)
    {
        var menu = (MenuFlyout)sender;
        menu.Items.Clear();
        if (menu.MenuFlyoutPresenterStyle?.Setters is not [Setter { Value: string now }] || now != name)
            menu.MenuFlyoutPresenterStyle = new(typeof(MenuFlyoutPresenter))
            {
                BasedOn = (Style)Application.Current.Resources["DefaultMenuFlyoutPresenterStyle"],
                Setters = { new Setter(AutomationProperties.NameProperty, name) },
            };
        return menu.Items;
    }

    /// <summary>Everything there is to do on the current screen that isn't a button already.</summary>
    public static void FillMore(object sender)
    {
        var items = Opening(sender, "More");
        var shell = App.Window.View;
        void Line() { if (items.Count > 0 && items[^1] is not MenuFlyoutSeparator) items.Add(new MenuFlyoutSeparator()); }

        if (editor.Showing.Screen != Screen.Library)
        {
            items.Add(Choice("Playback speed", "\uEC4A", Editor.Rates, editor.Rate, Look.Rate, editor.SetRate));
            items.Add(Choice("Jump by", "\uE72A", Editor.Jumps, editor.Jump, Look.Seconds, v => editor.Jump = v));
            items.Add(Choice("Quick add length", "\uE916", Editor.QuickLengths, editor.Quick, Look.Seconds, v => editor.Quick = v));
            Line();
            if (editor.IsLibraryVideo)
            {
                items.Add(Item("Next loud moment", "\uE893", () => editor.Moment(1), "N"));
                items.Add(Item("Previous loud moment", "\uE892", () => editor.Moment(-1), "B"));
                Line();
            }
            if (editor.Editing is { } shot)
            {
                AddClipChoices(items, shot);
                items.Add(Item("Split here", "\uE8C6", editor.Split, "S"));
                items.Add(Item("Remove clip", "\uE74D", () => editor.Remove(shot.Id), "Delete"));
                Line();
            }
        }
        if (editor.CanUndo) items.Add(Item("Undo", "\uE7A7", editor.Undo, "Ctrl+Z"));
        if (editor.CanRedo) items.Add(Item("Redo", "\uE7A6", editor.Redo, "Ctrl+Y"));
        Line();
        if (editor.Shots.Count > 0)
        {
            items.Add(Item("Play highlights", "\uE768", () => editor.Show(Showing.Reel, play: true)));
            items.Add(Item("Play the ending", "\uE893", editor.PlayEnding, "E"));
            items.Add(Item("Export highlights…", "\uEDE1", () => _ = editor.StartExportAsync(), "Ctrl+E"));
            Line();
        }
        if (editor.Shots.Count == 0 && editor.Suggested is { } old) items.Add(Item($"Use “{Path.GetFileName(old)}”", "\uE8B2", () => _ = editor.AddWholeAsync(new[] { old })));
        items.Add(Item(editor.Shots.Count == 0 ? "Use existing highlights…" : "Add whole videos…", "\uE710", () => _ = shell.PickVideosAsync(), "Ctrl+O"));
        items.Add(Item("Choose video folder…", "\uE838", () => _ = shell.PickFolderAsync()));
        Line();
        items.Add(Item(App.Window.Full ? "Leave full screen" : "Full screen", App.Window.Full ? "\uE73F" : "\uE740", App.Window.ToggleFull, "F11"));
        items.Add(Item("Keyboard shortcuts", "\uE765", () => _ = shell.ShowShortcutsAsync(), "F1"));
        items.Add(Item("Privacy policy", "\uE72E", () => _ = Windows.System.Launcher.LaunchUriAsync(new("https://github.com/lowkeyspectator/simple_video_editor/blob/main/PRIVACY.md"))));
        // Comes with the finished app, for the parts that are not our own.
        var licenses = Path.Combine(AppContext.BaseDirectory, "Licenses.txt");
        if (editor.Showing.Screen == Screen.Library && File.Exists(licenses)) items.Add(Item("Licenses", "\uE8A5", () => Native.OpenFile(licenses)));
    }
}
