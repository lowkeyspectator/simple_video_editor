using SimpleVideoEditor.Sound;

namespace SimpleVideoEditor.Media;

/// <summary>Music files.</summary>
internal static class Songs
{
    public static ISoundSource Open(string file) => new SoundReader(file, 0);
}
