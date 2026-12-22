using Microsoft.Windows.Storage.Pickers;
using Windows.System;

namespace SimpleVideoEditor.Views;

// Questions, choices and messages in windows of their own.
public sealed partial class MainView
{
    private ElementTheme Tone => editor.Showing.Screen == Screen.Library ? ElementTheme.Default : ElementTheme.Dark;

    private Task<ContentDialogResult> AskAsync(string title, object content, string? yes = null, string no = "OK", ContentDialogButton usual = ContentDialogButton.Close) =>
        dialogs.ShowAsync(new ContentDialog
        {
            Title = title, Content = content is string text ? new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap } : content,
            PrimaryButtonText = yes ?? "", CloseButtonText = no, DefaultButton = usual,
        }, Tone);

    private bool explaining;

    private async Task ExplainAsync()
    {
        if (explaining) return;
        explaining = true;
        while (editor.Problem is { } problem)
        {
            Native.CallBack(window.Handle);
            var answer = problem.Store is null ? await AskAsync(problem.Title ?? "Something went wrong", problem.Text)
                : await AskAsync("Something is missing", problem.Text, "Open Microsoft Store", "Not now", ContentDialogButton.Primary);
            if (answer == ContentDialogResult.Primary) _ = Launcher.LaunchUriAsync(new(problem.Store!));
            if (editor.Problem == problem) editor.Dismiss();
        }
        explaining = false;
    }

    /// <summary>Asks before losing an export, or the only good copy of someone's footage.</summary>
    public async Task<bool> MayCloseAsync()
    {
        while (true)
        {
            if (editor.Exporting)
            {
                if (await AskAsync("An export is still running", "If you close the app now, the video won't be saved.", "Close anyway", "Keep exporting") != ContentDialogResult.Primary) return false;
                editor.CancelExport();
                // It still has to put its unfinished file away.
                for (var left = 100; editor.Exporting && left > 0; left--) await Task.Delay(50);
            }
            if (await editor.FinishAsync(TimeSpan.FromSeconds(editor.Securing ? 1 : 5))) return true;
            using var done = new CancellationTokenSource();
            // A disk can be full, or the folder guarded against changes.
            var list = editor.Unsaved && !editor.Securing;
            var question = new ContentDialog
            {
                Title = list ? "Your highlights list isn't saved yet" : "Still copying the footage for your clips",
                Content = new StackPanel
                {
                    Spacing = 16,
                    Children =
                    {
                        new TextBlock
                        {
                            TextWrapping = TextWrapping.Wrap,
                            Text = list ? "The app keeps trying, and closes by itself once it worked. If you close it now, your latest changes are lost."
                                : "The app closes by itself when this is done. If you close it now, keep the original videos until you have opened it again.",
                        },
                        new ProgressBar { IsIndeterminate = true },
                    },
                },
                PrimaryButtonText = "Close anyway", CloseButtonText = "Stay",
            };
            _ = Watch();
            var answer = await dialogs.ShowAsync(question, Tone);
            done.Cancel();
            if (!editor.Unfinished || answer == ContentDialogResult.Primary) return true;
            return false;

            async Task Watch()
            {
                while (!done.IsCancellationRequested && !await editor.FinishAsync(TimeSpan.FromSeconds(1))) { }
                if (!done.IsCancellationRequested) dialogs.Close(question);
            }
        }
    }

    // MARK: Choosing files

    public async Task PickFolderAsync()
    {
        var picker = new FolderPicker(window.AppWindow.Id) { Title = "Choose the folder with your videos", CommitButtonText = "Use folder", SuggestedStartLocation = PickerLocationId.VideosLibrary, SettingsIdentifier = "folder" };
        if (await picker.PickSingleFolderAsync() is not { } folder) return;
        editor.Folder = folder.Path;
        editor.GoHome();
    }

    private FileOpenPicker VideoPicker(string title, string button, string purpose)
    {
        var picker = new FileOpenPicker(window.AppWindow.Id)
        {
            Title = title, CommitButtonText = button, SuggestedStartFolder = editor.Folder, SuggestedStartLocation = PickerLocationId.VideosLibrary,
            ViewMode = PickerViewMode.Thumbnail, SettingsIdentifier = purpose,
        };
        picker.FileTypeChoices.Add("Videos", [.. Editor.Kinds]);
        return picker;
    }

    public async Task PickVideosAsync()
    {
        var files = await VideoPicker("Add videos to your highlights", "Add", "add").PickMultipleFilesAsync();
        if (files.Count > 0) await editor.AddWholeAsync(files.Select(f => f.Path));
    }

    /// <summary>The video of a clip was moved or renamed.</summary>
    public async Task FindVideoAsync(Guid clip)
    {
        // One video is already being opened and measured. Another choice would only get in its way.
        if (editor.Checking is not null) return;
        if (editor.Shots.FirstOrDefault(s => s.Id == clip) is not { } lost) return;
        var clips = editor.Shots.Count(s => s.Path == lost.Path && s.SourceSize == lost.SourceSize && !editor.Located.ContainsKey(s.Id));
        var title = $"Find “{Path.GetFileName(lost.Path)}”{(clips > 1 ? $", used by {clips} missing clips" : "")}";
        if (await VideoPicker(title, "Use this video", "find").PickSingleFileAsync() is { } file)
            await editor.RelinkAsync(clip, file.Path, async doubt => await AskAsync("Is this the right video?", doubt, "Use this video", "Cancel") == ContentDialogResult.Primary);
    }

    public async Task PickMusicAsync()
    {
        var picker = new FileOpenPicker(window.AppWindow.Id) { Title = "Choose music for your highlights", CommitButtonText = "Use music", SuggestedStartLocation = PickerLocationId.MusicLibrary, SettingsIdentifier = "music" };
        picker.FileTypeChoices.Add("Music", [.. Editor.MusicKinds]);
        if (await picker.PickSingleFileAsync() is { } file) await editor.AddMusicAsync(file.Path);
    }

    // MARK: Export

    private ExportDialog? export;
    private bool fromClips;

    /// <param name="fromClips">It was asked for in the list of clips. Whoever cancels it is back there.</param>
    public async Task ExportAsync(bool fromClips)
    {
        this.fromClips = fromClips;
        await editor.StartExportAsync();
        if (editor.Export is not null) return;
        this.fromClips = false;
        // Without a problem, somebody didn't want to wait for a download.
        if (fromClips && editor.Problem is null) Browsing = true;
    }

    private async Task ShowExportAsync()
    {
        Native.Progress(window.Handle, editor.Exporting ? 0 : null);
        if (editor.Export is not { } stage)
        {
            if (export is not null) dialogs.Close(export);
            return;
        }
        if (stage is ExportStage.Done) Native.CallBack(window.Handle);
        if (export is not null) { export.Show(stage); return; }
        export = new(window);
        export.Show(stage);
        await dialogs.ShowAsync(export, Tone);
        var back = fromClips && export.Cancelled;
        (export, fromClips) = (null, false);
        editor.CloseExport();
        if (back) Browsing = true;
    }

    public async Task ShowShortcutsAsync()
    {
        if (!dialogs.Any) await AskAsync("Keyboard shortcuts", new Shortcuts(), no: "Close");
    }
}
