using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.System;

namespace SimpleVideoEditor.Views;

// Every shortcut in one place. The list for people is in Shortcuts.xaml.
public sealed partial class MainView
{
    private void KeyPressed(object sender, KeyRoutedEventArgs e)
    {
        if (dialogs.Any || MenuOpen) return;
        bool ctrl = Native.Down(VirtualKey.Control), shift = Native.Down(VirtualKey.Shift), alt = Native.Down(VirtualKey.Menu);
        var again = e.KeyStatus.WasKeyDown;
        if (e.Key == VirtualKey.Tab) cinema?.KeyboardUsed();
        if (ctrl && alt) return;        // how some keyboards type a bracket
        if (Typing)
        {
            if (e.Key == VirtualKey.Escape) { SearchBox.Text = ""; Focus(FocusState.Programmatic); e.Handled = true; return; }
            // The rest belongs to the text.
            if (ctrl ? e.Key is not (VirtualKey.E or VirtualKey.O) : e.Key is not (VirtualKey.F1 or VirtualKey.F5 or VirtualKey.F11)) return;
        }
        e.Handled = ctrl ? Combined(e.Key, shift, again) : alt ? WithAlt(e.Key) : Plain(e.Key, shift, again);
    }

    private static bool OnMedia(Showing s) => s.Screen != Screen.Library;
    private bool Typing => FocusManager.GetFocusedElement(XamlRoot) is TextBox;
    /// <summary>A menu needs its keys itself, though they come by here first. So does the sheet with the volume of the music.</summary>
    private bool MenuOpen => VisualTreeHelper.GetOpenPopupsForXamlRoot(XamlRoot).Any(p => p.Child is MenuFlyoutPresenter or FlyoutPresenter);

    /// <summary>A tap can leave the focus on something that has gone, or on what is around this view, and then letters wouldn't arrive here.</summary>
    private void KeepFocus()
    {
        if (dialogs.Any || MenuOpen) return;
        if (!Look.HasFocus(this) || !MainWindow.Shown((DependencyObject)FocusManager.GetFocusedElement(XamlRoot))) TakeFocus();
    }

    private void TakeFocus() => (cinema is { Active: true } ? cinema : (Control)this).Focus(FocusState.Programmatic);

    /// <summary>A control the person went to with the keyboard keeps the keys it needs itself.</summary>
    private bool Kept(VirtualKey key)
    {
        var focus = FocusManager.GetFocusedElement(XamlRoot);
        if (focus is ButtonBase { FocusState: FocusState.Keyboard }) return key is VirtualKey.Space or VirtualKey.Enter;
        if (focus is ListViewItem) return key is VirtualKey.Space or VirtualKey.Enter or VirtualKey.Delete or VirtualKey.Home or VirtualKey.End;
        return focus is TrimHandle { FocusState: FocusState.Keyboard } && key is VirtualKey.Left or VirtualKey.Right;
    }

    private bool Combined(VirtualKey key, bool shift, bool again)
    {
        switch (key)
        {
            case VirtualKey.Z when shift: editor.Redo(); break;
            case VirtualKey.Z: editor.Undo(); break;
            case VirtualKey.Y: editor.Redo(); break;
            case VirtualKey.E when !again: _ = editor.StartExportAsync(); break;
            case VirtualKey.O when !again: _ = PickVideosAsync(); break;
            case VirtualKey.F when SearchBox.Visibility == Visibility.Visible && !OnMedia(editor.Showing): SearchBox.Focus(FocusState.Keyboard); break;
            default: return false;
        }
        return true;
    }

    /// <summary>With Alt, the arrow keys go back as in a browser. In the list of clips they move a clip.</summary>
    private bool WithAlt(VirtualKey key)
    {
        if (key != VirtualKey.Left || !OnMedia(editor.Showing)) return false;
        cinema?.Return();
        return true;
    }

    private bool Plain(VirtualKey key, bool shift, bool again)
    {
        if (Kept(key)) return false;
        switch (key)
        {
            case VirtualKey.F1 when !again: _ = ShowShortcutsAsync(); return true;
            case VirtualKey.F11 when !again: window.ToggleFull(); return true;
            case VirtualKey.F5 when !OnMedia(editor.Showing): editor.Refresh(); return true;
            case VirtualKey.Escape when Browsing: Browsing = false; return true;
            // Without a video on screen that could be left, the download is for something else.
            case VirtualKey.Escape when editor.Fetching is not null && (editor.Duration > 0 || !OnMedia(editor.Showing)): editor.StopFetching(); return true;
        }
        if (!OnMedia(editor.Showing)) return false;     // the arrows move between the videos there
        switch (key)
        {
            case VirtualKey.Space: if (!again) editor.TogglePlay(); break;
            case VirtualKey.Left when shift: editor.Step(-1); break;
            case VirtualKey.Right when shift: editor.Step(1); break;
            case VirtualKey.Left: editor.Nudge(-1); break;
            case VirtualKey.Right: editor.Nudge(1); break;
            case VirtualKey.Home: editor.Scrub(0, 0); break;
            case VirtualKey.End: editor.Scrub(editor.Duration, 0); break;
            case VirtualKey.Enter: if (!again) editor.AddSelection(); break;
            case VirtualKey.Delete or VirtualKey.Back when editor.Editing is { } shot: if (!again) editor.Remove(shot.Id); break;
            case VirtualKey.Escape:
                if (editor.Editing is not null || editor.Showing.Screen == Screen.Reel) editor.Close();
                else if (editor.Selection is not null) editor.Selection = null;
                else if (window.Full) window.ToggleFull();
                else return false;
                break;
            default: return false;
        }
        cinema?.Reveal();
        return true;
    }

    /// <summary>Letters and signs, wherever they are on the person's keyboard.</summary>
    private void LetterTyped(UIElement sender, CharacterReceivedRoutedEventArgs e)
    {
        if (dialogs.Any || MenuOpen || Typing || Native.Down(VirtualKey.Control) && !Native.Down(VirtualKey.Menu)) return;
        var letter = char.ToLowerInvariant(e.Character);
        if (letter == 'e') { editor.PlayEnding(); e.Handled = true; return; }
        if (!OnMedia(editor.Showing)) return;
        switch (letter)
        {
            case 'i': editor.MarkStart(); break;
            case 'o': editor.MarkEnd(); break;
            case 'g': editor.Grab(); break;
            case 'p': editor.PlaySelection(); break;
            case 'j': editor.Skip(-5); break;
            case 'l': editor.Skip(5); break;
            case 'k': editor.TogglePlay(); break;
            case ',' or '<': editor.Step(-1); break;
            case '.' or '>': editor.Step(1); break;
            case '[': editor.ChangeRate(-1); break;
            case ']': editor.ChangeRate(1); break;
            case '-': editor.ZoomOut(); break;
            case '=' or '+': editor.ZoomIn(); break;
            case 'n': editor.Moment(1); break;
            case 'b': editor.Moment(-1); break;
            case 's' when editor.Editing is not null: editor.Split(); break;
            case 'f': window.ToggleFull(); break;
            default: return;
        }
        e.Handled = true;
        cinema?.Reveal();
    }
}
