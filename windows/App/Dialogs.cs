namespace SimpleVideoEditor.Views;

/// <summary>
/// Windows allows one dialog at a time. A question that can't wait puts the open one aside, which comes back once
/// the question is answered.
/// </summary>
public sealed class Dialogs(FrameworkElement root)
{
    private readonly List<ContentDialog> stack = [];
    private bool showing;
    private TaskCompletionSource moved = new();

    /// <summary>A dialog has the keyboard to itself.</summary>
    public bool Any => stack.Count > 0;

    public async Task<ContentDialogResult> ShowAsync(ContentDialog dialog, ElementTheme theme)
    {
        dialog.XamlRoot = root.XamlRoot;
        dialog.RequestedTheme = theme;
        dialog.HighContrastAdjustment = ElementHighContrastAdjustment.None;
        stack.Add(dialog);
        if (stack.Count > 1) stack[^2].Hide();
        var result = ContentDialogResult.None;
        do
        {
            while (stack.Contains(dialog) && (showing || stack[^1] != dialog)) await moved.Task;
            if (!stack.Contains(dialog)) return ContentDialogResult.None;
            showing = true;
            try { result = await dialog.ShowAsync(); }
            finally { showing = false; Moved(); }
        }
        while (stack.Contains(dialog) && stack[^1] != dialog);
        stack.Remove(dialog);
        Moved();
        return result;
    }

    /// <summary>Its work is done, whether it is on screen or put aside.</summary>
    public void Close(ContentDialog dialog)
    {
        if (!stack.Remove(dialog)) return;
        dialog.Hide();
        Moved();
    }

    private void Moved()
    {
        var before = moved;
        moved = new();
        before.SetResult();
    }
}
