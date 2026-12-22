namespace SimpleVideoEditor.Media;

/// <summary>Listens to a whole video for its loud moments.</summary>
internal static class Listener
{
    public static List<double> Moments(MediaInfo video, CancellationToken cancel)
    {
        using var sound = new SoundReader(video.Playable, video.SoundLead);
        var loudness = new Loudness(sound.Rate, sound.Channels);
        var quiet = new float[sound.Rate / 10 * sound.Channels];
        long heard = 0;     // samples of each channel so far
        while (sound.Read() is var (at, samples))
        {
            cancel.ThrowIfCancellationRequested();
            // What comes before the beginning doesn't belong to the video.
            samples = samples[((int)Math.Clamp(-at * sound.Rate, 0, samples.Length / sound.Channels) * sound.Channels)..];
            // Sound can begin late or have holes. What comes after must not move forward because of them.
            for (var missing = (long)(at * sound.Rate) - heard; missing > quiet.Length / sound.Channels; missing -= quiet.Length / sound.Channels)
            {
                loudness.Add(quiet);
                heard += quiet.Length / sound.Channels;
            }
            loudness.Add(samples.Span);
            heard += samples.Length / sound.Channels;
        }
        return loudness.Moments();
    }
}
