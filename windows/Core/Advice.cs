namespace SimpleVideoEditor;

/// <summary>No battery (or unknown), a laptop that is plugged in, a laptop on its battery.</summary>
public enum PowerSource { Mains, Plugged, Battery }

/// <summary>What the graphics chip does for an export: nothing, reading and drawing the pictures, or compressing them, too.</summary>
public enum Chip { Unused, Draws, Compresses }

/// <summary>What people may do with the app and the PC while an export runs.</summary>
/// <param name="Fine">False when they had better do something.</param>
public sealed record Advice(bool Fine, string Title, string Text)
{
    private const string Minimize = "You can minimize the app, but don't close it";
    private const string Awake = "The export goes on at full speed, and your PC stays awake until it's done.";

    public static Advice For(PowerSource power) => power switch
    {
        PowerSource.Battery => new(false, "You can minimize the app, but plug in your PC", "On battery, Windows may put the PC to sleep after a while. The export then waits, and goes on when you wake it."),
        PowerSource.Plugged => new(true, Minimize, $"{Awake} Keep the lid open."),
        _ => new(true, Minimize, Awake),
    };
}
