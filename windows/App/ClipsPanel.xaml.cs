using System.Collections.ObjectModel;
using System.ComponentModel;
using Windows.System;

namespace SimpleVideoEditor.Views;

/// <summary>The clips in their order: to look through, reorder, trim and export.</summary>
public sealed partial class ClipsPanel : UserControl
{
    private readonly Editor editor = App.Editor;
    private readonly ObservableCollection<object> items = [];
    private readonly Shadow shadow;
    private bool overVideo, overButtons;
    private bool lifted;

    public ClipsPanel()
    {
        InitializeComponent();
        shadow = Panel.Shadow;
        List.ItemsSource = items;
        // The list keeps these to itself while it makes room for something.
        List.AddHandler(DragOverEvent, new DragEventHandler((_, e) => Hovers?.Invoke(e)), handledEventsToo: true);
        editor.PropertyChanged += Changed;
        Update();
    }

    private void Changed(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(Editor.Shots) or nameof(Editor.Located) or nameof(Editor.Looking) or nameof(Editor.Showing): Update(); break;
            case nameof(Editor.Checking): Refresh(); break;
            case nameof(Editor.Total): Count(); break;
            case nameof(Editor.Videos): Refresh(); break;       // one of them may have come from the cloud
            case nameof(Editor.PlayingShot): Follow(); break;
            case nameof(Editor.Securing): Look.Spin(Copying, editor.Securing); break;
        }
    }

    private void Count() => Summary.Text = $"{Look.Clips(editor.Shots.Count)}  ·  {Clock.Text(editor.Total)}";

    private void Update()
    {
        Count();
        // While a clip is in the air, the list already has the order it may end up in.
        if (lifted) return;
        // Only what differs changes, so the rest stays where it is and the list doesn't jump.
        var wanted = editor.Shots.Select(s => s.Id).ToList();
        for (var i = items.Count - 1; i >= 0; i--) if (!wanted.Contains((Guid)items[i])) items.RemoveAt(i);
        for (var i = 0; i < wanted.Count; i++)
        {
            var now = items.IndexOf(wanted[i]);
            if (now < 0) items.Insert(i, wanted[i]); else if (now != i) items.Move(now, i);
        }
        Refresh();
    }

    private void Refresh()
    {
        for (var i = 0; i < items.Count; i++)
            if (List.ContainerFromIndex(i) is ListViewItem { ContentTemplateRoot: ClipRow row } holder) { row.Update(); Describe(holder, row, i); }
    }

    private void Describe(ListViewItem holder, ClipRow row, int i)
    {
        AutomationProperties.SetName(holder, row.Description);
        AutomationProperties.SetPositionInSet(holder, i + 1);
        AutomationProperties.SetSizeOfSet(holder, items.Count);
    }

    private void Fills(ListViewBase sender, ContainerContentChangingEventArgs e)
    {
        if (e.InRecycleQueue || e.ItemContainer is not ListViewItem { ContentTemplateRoot: ClipRow row } holder) return;
        row.Show((Guid)e.Item);
        // The keyboard is on the list's item, so that is where the menu key looks for the menu.
        if (row.ContextFlyout is { } menu) { row.ContextFlyout = null; holder.ContextFlyout = menu; }
        Describe(holder, row, e.ItemIndex);
        e.Handled = true;
    }

    /// <summary>Over a video it is a plain surface. Blur and shadow would have to be made again with every picture.</summary>
    public bool OverVideo { set { if (overVideo != value) { overVideo = value; Dress(); } } }

    /// <summary>In a narrow window the list also lies on the player's buttons.</summary>
    public bool OverButtons { set { if (overButtons != value) { overButtons = value; Dress(); } } }

    private void Dress()
    {
        Panel.Style = (Style)Application.Current.Resources[!overVideo ? "PanelStyle" : overButtons ? "PanelOverButtonsStyle" : "PanelOverVideoStyle"];
        Panel.Shadow = overVideo ? null : shadow;
        RequestedTheme = overVideo ? ElementTheme.Dark : ElementTheme.Default;
    }

    /// <summary>The panel was opened: shows the clip that is playing, or the newest one.</summary>
    public void Arrive()
    {
        // Only made now, which lets the window appear sooner.
        if (editor.Finishes && Foot.Children.Count == 1) Foot.Children.Insert(0, new FinishControls());
        if (items.Count == 0) return;
        List.UpdateLayout();
        List.ScrollIntoView(items[Math.Clamp(editor.PlayingShot ?? items.Count - 1, 0, items.Count - 1)]);
        List.Focus(FocusState.Programmatic);
    }

    private void Follow()
    {
        Refresh();
        if (!lifted && Visibility == Visibility.Visible && editor.PlayingShot is { } i && i < items.Count) List.ScrollIntoView(items[i]);
    }

    // MARK: Using a clip

    private void Opens(object sender, ItemClickEventArgs e)
    {
        var id = (Guid)e.ClickedItem;
        if (editor.Located.ContainsKey(id)) editor.Show(Showing.Trim(id));
        else _ = App.Window.View.FindVideoAsync(id);
    }

    private void KeyPressed(object sender, KeyRoutedEventArgs e)
    {
        if (FocusManager.GetFocusedElement(XamlRoot) is not ListViewItem holder || List.IndexFromContainer(holder) is var i && i < 0) return;
        var id = (Guid)items[i];
        var alt = Native.Down(VirtualKey.Menu);
        if (e.Key == VirtualKey.Delete)
        {
            editor.Remove(id);
            FocusOn(Math.Min(i, items.Count - 1));
        }
        else if (alt && e.Key is VirtualKey.Up or VirtualKey.Down)
        {
            var to = Math.Clamp(i + (e.Key == VirtualKey.Up ? -1 : 1), 0, items.Count - 1);
            if (to != i)
            {
                editor.Move(id, to);
                FocusOn(to);
                Look.Announce(this, $"Moved to place {to + 1}");
            }
        }
        else return;
        e.Handled = true;
    }

    private void FocusOn(int i)
    {
        if (i < 0) return;
        List.ScrollIntoView(items[i]);
        List.UpdateLayout();
        (List.ContainerFromIndex(i) as ListViewItem)?.Focus(FocusState.Keyboard);
    }

    private void Lifted(object sender, DragItemsStartingEventArgs e) => lifted = true;

    private void Dropped(ListViewBase sender, DragItemsCompletedEventArgs e)
    {
        lifted = false;
        if (e.Items is [Guid id]) editor.Move(id, items.IndexOf(id));
        Update();
    }

    // MARK: Files dropped between the clips

    /// <summary>Something is held over the list, a clip or files.</summary>
    public event Action<DragEventArgs>? Hovers;

    /// <summary>Where files would go in if they were dropped now. The list makes room there by itself. Null when they aren't over its rows.</summary>
    public int? Aim(DragEventArgs e)
    {
        var at = e.GetPosition(List);
        if (at.X < 0 || at.X > List.ActualWidth || at.Y < 0 || at.Y > List.ActualHeight) return null;
        int? place = null;
        for (var i = 0; i < items.Count; i++)
        {
            // Rows that are scrolled out of view have no place to measure.
            if (List.ContainerFromIndex(i) is not ListViewItem row) continue;
            var top = row.TransformToVisual(List).TransformPoint(default).Y;
            if (at.Y < top + row.ActualHeight / 2) return i;
            place = at.Y < top + row.ActualHeight + 4 ? i + 1 : null;
        }
        return place;
    }

    // MARK: Buttons

    private void Leaves(object sender, RoutedEventArgs e) => App.Window.View.Browsing = false;
    private void AddsMore(object sender, RoutedEventArgs e) => _ = App.Window.View.PickVideosAsync();

    private void Plays(object sender, RoutedEventArgs e)
    {
        App.Window.View.Browsing = false;
        editor.Show(Showing.Reel, play: true);
    }

    private void Exports(object sender, RoutedEventArgs e)
    {
        App.Window.View.Browsing = false;
        _ = App.Window.View.ExportAsync(fromClips: true);
    }
}
