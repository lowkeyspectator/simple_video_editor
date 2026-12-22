using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SimpleVideoEditor;

/// <summary>
/// One piece of the highlights: a range of a video file. Saved in the same form on every system.
/// Never changed in place. The setters are for reading JSON, which would lose the defaults below with init.
/// </summary>
public sealed record Shot
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Path { get; set; } = "";
    public string Title { get; set; } = "";
    public double Start { get; set; }
    public double End { get; set; }
    public double SourceDuration { get; set; }
    public long SourceSize { get; set; }
    public SafeCopy? Copy { get; set; }

    // Optional, so lists saved by earlier versions still open.
    public double? Speed { get; set; }     // 0.5 is half speed
    public double? Volume { get; set; }    // 0 is silent, 1 is as recorded

    /// <summary>Anything a newer version saved that this one doesn't know about. Kept, so saving here loses nothing.</summary>
    [JsonExtensionData] public Dictionary<string, JsonElement>? Other { get; set; }

    /// <summary>How much footage the clip uses.</summary>
    [JsonIgnore] public double Length => Math.Max(0, End - Start);
    /// <summary>How long the clip lasts in the highlights.</summary>
    [JsonIgnore] public double Duration => Length / Pace;
    [JsonIgnore] public double Pace => Math.Max(0.1, Speed ?? 1);
    [JsonIgnore] public double Loudness => Math.Clamp(Volume ?? 1, 0, 1);
    [JsonIgnore] public bool Adjusted => Pace != 1 || Loudness != 1;
}

/// <summary>A private copy of the footage, so the highlights survive the original being deleted.</summary>
/// <param name="Offset">Where the copy begins, in source time.</param>
public sealed record SafeCopy(string File, double Offset, double Duration)
{
    public bool Covers(Shot s) => Offset <= s.Start + 0.03 && Offset + Duration >= s.End - 0.06;
    [JsonExtensionData] public Dictionary<string, JsonElement>? Other { get; set; }
}

/// <summary>Where a clip's footage is right now. Source time is file time plus the offset.</summary>
public readonly record struct Footage(string File, double Offset);

/// <summary>A range chosen in the open video, in seconds.</summary>
public readonly record struct Selection(double Start, double End)
{
    public double Length => End - Start;
}

public sealed record Project
{
    public List<Shot> Shots { get; set; } = [];
    /// <summary>What was saved for the highlights as a whole: music and fades (see <see cref="Finish"/>), and what other versions know.</summary>
    [JsonExtensionData] public Dictionary<string, JsonElement>? Other { get; set; }
}

/// <summary>Choices that belong to this computer rather than to the highlights.</summary>
public sealed record Preferences
{
    public string? Folder { get; set; }
    public double Jump { get; set; } = 0.25;
    public double Quick { get; set; } = 8;
    /// <summary>Left, top, width and height, then 1 when maximised.</summary>
    public int[]? Window { get; set; }
}

[JsonSerializable(typeof(Project))]
[JsonSerializable(typeof(Preferences))]
[JsonSerializable(typeof(Music))]
[JsonSerializable(typeof(string))]
internal sealed partial class Json : JsonSerializerContext
{
    internal static readonly Json Saved = new(new JsonSerializerOptions
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,      // keep names readable in the file
        // Forgives what people get wrong when they change the file by hand.
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
    });
}

/// <summary>A problem worth telling the person about, already in plain words.</summary>
public class EditorException(string message, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>Only says that a file can't be played. Whoever knows what it was wanted for can say more.</summary>
    public bool Plain { get; private init; }

    /// <param name="clips">Whether they are clips in the highlights, where the person can do something about it.</param>
    public static EditorException Missing(IEnumerable<string> names, bool clips = false)
    {
        var list = names.Distinct().Order().ToList();
        var text = list.Count > 4 ? $"{string.Join(", ", list.Take(3))} and {list.Count - 3} more" : string.Join(", ", list);
        return new($"Can't find the footage for: {text}{(clips ? ". Choose “Find…” next to a missing clip to show where its video is now, or remove the clip." : "")}");
    }
    public static EditorException Empty() => new("There are no clips in your highlights yet.");
    public static EditorException NoVideo(string name) => new($"“{name}” has no video that this PC can play.") { Plain = true };
    public static EditorException Away(string name) => new($"“{name}” is only in the cloud, and has to be downloaded first.");
    /// <param name="title">The song's.</param>
    public static EditorException NoMusic(string title) => new($"The music “{title}” can't be found or played. Choose it again, or remove it from your highlights.");
}

/// <summary>The video uses a format Windows only plays after a free or paid add-on from the Microsoft Store.</summary>
public sealed class MissingCodecException(string name, string codec, string store)
    : EditorException($"This PC can't play “{name}” yet. It uses {codec}, which needs an add-on from the Microsoft Store.")
{
    public string Codec { get; } = codec;
    /// <summary>The add-on's page in the Microsoft Store.</summary>
    public string Store { get; } = store;
}
