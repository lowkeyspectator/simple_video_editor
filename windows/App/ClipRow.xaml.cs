namespace SimpleVideoEditor.Views;

/// <summary>One clip in the list. A click opens it for trimming, dragging moves it.</summary>
public sealed partial class ClipRow : UserControl
{
    private readonly Editor editor = App.Editor;
    private Guid id;
    private bool near;

    public ClipRow() => InitializeComponent();

    private Shot? Shot => editor.Shots.FirstOrDefault(s => s.Id == id);
    private int Index => editor.Shots.TakeWhile(s => s.Id != id).Count();

    public void Show(Guid clip)
    {
        id = clip;
        Update();
    }

    /// <summary>What Narrator says for the whole row.</summary>
    public string Description { get; private set; } = "";

    public void Update()
    {
        if (Shot is not { } shot) return;
        var active = editor.Showing.Screen == Screen.Reel && editor.PlayingShot == Index;
        var found = editor.Located.TryGetValue(id, out var footage);
        var checking = editor.Checking == id;
        // It stays "missing" while its new video is opened, which can take a moment.
        var missing = checking || (!found && !editor.Looking);
        var away = found && editor.Videos.Any(v => v.Away && v.File == footage.File);

        Heading.Text = $"Clip {Index + 1}{(missing ? "  ·  Missing" : "")}";
        var parts = new List<string> { missing ? "Missing" : $"{shot.Duration:0.0} s" };
        if (shot.Pace != 1) parts.Add(Look.Rate(shot.Pace));
        if (shot.Loudness == 0) parts.Add("Muted"); else if (shot.Loudness < 1) parts.Add(Look.Percent(shot.Loudness));
        // The name tells which video to look for.
        Details.Text = missing ? shot.Title : string.Join("  ·  ", parts);

        Cloud.Visibility = Look.When(away);
        Art.Visibility = Look.Unless(missing);
        Lost.Visibility = Look.When(missing);
        Search.Visibility = Look.When(missing && !checking);
        Look.Spin(Ring, checking);
        if (found) Art.Show(new(footage.File, Math.Max(0, shot.Start - footage.Offset + Math.Min(4, shot.Length / 2)), 240, Math.Min(1, shot.Length / 3)), away: away);

        Mark.Glyph = active ? "\uE767" : "\uE76F";
        Mark.Visibility = Look.When(!missing && (active || near));
        Mark.Opacity = active || Look.HighContrast ? 1 : 0.6;
        Face.Style = (Style)Resources[active ? "Playing" : "Resting"];
        foreach (var words in (TextBlock[])[Heading, Details]) words.Style = (Style)Resources[(words == Heading ? "Heading" : "Details") + (active ? "Playing" : "Resting")];
        Mark.Style = (Style)Resources[active ? "MarkPlaying" : "MarkResting"];

        Description = $"Clip {Index + 1} of {editor.Shots.Count}, {shot.Title}, {string.Join(", ", parts)}{(away ? ", only in the cloud" : "")}{(active ? ", playing now" : "")}";
        ToolTipService.SetToolTip(Face, $"{shot.Title}\nClick to {(missing ? "find the video" : away ? "download and trim" : "trim")}. Drag to reorder.");
    }

    private void Entered(object sender, PointerRoutedEventArgs e) { near = true; Update(); }
    private void Exited(object sender, PointerRoutedEventArgs e) { near = false; Update(); }
    private void Finds(object sender, RoutedEventArgs e) => _ = App.Window.View.FindVideoAsync(id);

    private void Menu(object sender, object e)
    {
        var items = Menus.Opening(sender, $"Clip {Index + 1}");
        if (Shot is not { } shot) return;
        int i = Index, last = editor.Shots.Count - 1;
        // Only the first line differs. The rest is there even when the video itself is missing.
        if (Lost.Visibility == Visibility.Visible)
            items.Add(Menus.Item("Find the video…", "\uE721", () => _ = App.Window.View.FindVideoAsync(id)));
        else
            items.Add(Menus.Item("Trim clip", "\uE8C6", () => editor.Show(Showing.Trim(id)), "Enter"));
        items.Add(Menus.Item("Play all from here", "\uE768", () => editor.Show(Showing.Reel, editor.StartOf(i), play: true)));
        items.Add(Menus.Item("Duplicate", "\uE8C8", () => editor.Duplicate(id)));
        items.Add(new MenuFlyoutSeparator());
        Menus.AddClipChoices(items, shot);
        items.Add(new MenuFlyoutSeparator());
        items.Add(Menus.Item("Move to start", null, () => editor.Move(id, 0), enabled: i > 0));
        items.Add(Menus.Item("Move earlier", null, () => editor.Move(id, i - 1), "Alt+Up", i > 0));
        items.Add(Menus.Item("Move later", null, () => editor.Move(id, i + 1), "Alt+Down", i < last));
        items.Add(Menus.Item("Move to end", null, () => editor.Move(id, last), enabled: i < last));
        items.Add(new MenuFlyoutSeparator());
        items.Add(Menus.Item("Remove", "\uE74D", () => editor.Remove(id), "Delete"));
    }
}
