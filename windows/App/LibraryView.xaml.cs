using System.ComponentModel;

namespace SimpleVideoEditor.Views;

/// <summary>All videos in the folder: one big, the rest below it.</summary>
public sealed partial class LibraryView : UserControl
{
    private readonly Editor editor = App.Editor;
    private readonly VideoCard hero = new(hero: true);
    private List<Video> list = [];
    private Video? featured;
    private Order order = Order.Newest;
    private string search = "";
    private CancellationTokenSource? choosing;

    public LibraryView()
    {
        InitializeComponent();
        HeroPlace.Child = hero;
        editor.PropertyChanged += Changed;
        Fill();
    }

    private void Changed(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(Editor.Videos) or nameof(Editor.Scanning): Fill(); break;
            case nameof(Editor.Folder): featured = null; Fill(); break;
            case nameof(Editor.Suggested): Greet(); break;
            case nameof(Editor.Shots):
                hero.Describe();
                for (var i = 0; i < list.Count; i++) (Cards.TryGetElement(i) as VideoCard)?.Describe();
                Greet();
                break;
        }
    }

    /// <summary>The videos are on the screen, or the words that say there are none.</summary>
    public event Action? Filled;

    /// <summary>Only videos whose name has these words. Empty shows everything again.</summary>
    public string Search
    {
        get => search;
        set
        {
            if (search == value) return;
            search = value;
            Sorted();
            if (value.Length > 0) Scroller.ChangeView(null, 0, null, disableAnimation: true);
        }
    }

    private async void Fill()
    {
        choosing?.Cancel();
        var cancel = (choosing = new()).Token;
        var none = editor.Videos.Count == 0;
        if (!none && !editor.Scanning)
        {
            // Keeps the big picture while new files arrive, unless its video has gone.
            featured = editor.Videos.FirstOrDefault(v => v.File == featured?.File);
            if (featured is null)
            {
                try { featured = await Catalogue.FeaturedAsync(editor.Videos, cancel); }
                catch (OperationCanceledException) { return; }
                if (cancel.IsCancellationRequested) return;
            }
            hero.Show(featured);
            Sorted();
        }
        Look.Spin(Waiting, editor.Scanning);
        Scroller.Visibility = Look.When(!editor.Scanning && !none);
        Welcome.Visibility = Look.When(!editor.Scanning && none);
        Greet();
        if (!editor.Scanning) Filled?.Invoke();
    }

    private void Sorted()
    {
        var searching = search.Trim().Length > 0;
        list = [.. editor.Listed(search, order, featured)];
        HeroPlace.Visibility = Look.Unless(searching);
        ListTitle.Text = searching ? $"Results for “{search.Trim()}”" : "More videos";
        Header.Visibility = Look.When(searching || list.Count > 0);
        Sort.Visibility = Look.When(list.Count > 1);
        SortWords.Text = order.ToString();
        Cards.ItemsSource = list;
        Nothing.Visibility = Look.When(searching && list.Count == 0);
        NothingWords.Text = $"No video has “{search.Trim()}” in its name";
    }

    /// <summary>Gives the keyboard to a video. False when it isn't there any more.</summary>
    public bool GoTo(string file)
    {
        if (featured?.File == file && HeroPlace.Visibility == Visibility.Visible) return hero.Focus(FocusState.Programmatic);
        var i = list.FindIndex(v => v.File == file);
        if (i < 0) return false;
        var card = (VideoCard)Cards.GetOrCreateElement(i);
        UpdateLayout();     // the card may be new
        return card.Focus(FocusState.Programmatic);
    }

    private void Greet()
    {
        WelcomeWords.Text = $"There are no videos in “{Path.GetFileName(editor.Folder.TrimEnd('\\', '/'))}”. Choose the folder where you keep your videos, or drop videos here.";
        Existing.Visibility = Look.When(editor.Shots.Count == 0);
        Existing.Content = editor.Suggested is { } file ? $"Use “{Path.GetFileName(file)}”" : "Use existing highlights…";
    }

    private void Prepared(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs e)
    {
        var card = (VideoCard)e.Element;
        card.Show(list[e.Index]);
        AutomationProperties.SetPositionInSet(card, e.Index + 1);
        AutomationProperties.SetSizeOfSet(card, list.Count);
    }

    private void Cleared(ItemsRepeater sender, ItemsRepeaterElementClearingEventArgs e) => ((VideoCard)e.Element).Show(null);

    private void Resized(object sender, SizeChangedEventArgs e)
    {
        // Leaves the first row of the others peeking out below, so it is clear that there is more.
        HeroPlace.Height = Math.Max(300, e.NewSize.Height * 0.64);
        var side = e.NewSize.Width < 700 ? 16 : 24;
        Body.Padding = new(side, 4, side, 32);
        Tiles.MinItemWidth = e.NewSize.Width < 700 ? 200 : 256;
        Tiles.MinItemHeight = Tiles.MinItemWidth * 9 / 16;
    }

    private void SortMenu(object sender, object e)
    {
        var menu = (MenuFlyout)sender;
        menu.Items.Clear();
        foreach (var item in Menus.Choices("Sort by", Enum.GetValues<Order>(), order, o => o.ToString(), o => { order = o; Sorted(); })) menu.Items.Add(item);
    }

    private void PickFolder(object sender, RoutedEventArgs e) => _ = App.Window.View.PickFolderAsync();

    private void PickExisting(object sender, RoutedEventArgs e)
    {
        if (editor.Suggested is { } file) _ = editor.AddWholeAsync(new[] { file });
        else _ = App.Window.View.PickVideosAsync();
    }
}
