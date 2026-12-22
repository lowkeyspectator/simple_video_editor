using SimpleVideoEditor.Sound;

namespace SimpleVideoEditor.Tests;

/// <summary>Where the music in files of every kind begins and ends. It lasts five seconds in all of them.</summary>
public class SongEndsTests
{
    [Theory]
    [InlineData("song.wav", 44100, 0, true)]
    [InlineData("mono.wav", 22050, 0, true)]
    [InlineData("song.m4a", 44100, 1024, true)]
    [InlineData("surround.m4a", 44100, 1024, true)]
    [InlineData("lossless.m4a", 44100, 0, true)]
    [InlineData("apple.m4a", 44100, 2112, true)]
    // Stored at half the rate that it is played at.
    [InlineData("apple-he.m4a", 44100, 2 * (2112 + 481), true)]
    // Windows takes the note in the first one for a frame of sound.
    [InlineData("song.mp3", 44100, 1152 + 577, false)]
    [InlineData("cover.mp3", 44100, 577, false)]
    [InlineData("half.mp3", 22050, 576 + 577, false)]
    public void FindsTheMusic(string name, int rate, int skip, bool index) =>
        Assert.Equal(new SongEnds(skip, 5 * rate, index), SongEnds.Of(Samples.Get("songs/" + name), rate));

    [Theory]
    [InlineData("bare.mp3")]
    [InlineData("song.aac")]
    [InlineData("song.wma")]
    [InlineData("song.flac")]
    public void SaysSoWhenTheFileDoesNotTell(string name) => Assert.Equal(default(SongEnds), SongEnds.Of(Samples.Get("songs/" + name), 44100));

    [Theory]
    [InlineData(1, false, 400u, 100)]
    [InlineData(3, true, 400u, 100)]
    // It was cut short, or whoever wrote it didn't know yet how long it would be.
    [InlineData(1, true, 400u, 60)]
    [InlineData(1, false, 0xFFFFFFFF, 100)]
    public void FindsTheSoundInAWavFile(int kind, bool longer, uint promised, int frames)
    {
        var data = new MemoryStream();
        var write = new BinaryWriter(data);
        write.Write("RIFF\0\0\0\0WAVEJUNK\u0003\0\0\0abc\0fmt "u8);
        write.Write(longer ? 40 : 16);
        write.Write((ushort)(longer ? 0xFFFE : kind));
        write.Write((ushort)2);
        write.Write(44100);
        write.Write(44100 * 4);
        write.Write((ushort)4);
        write.Write((ushort)16);
        if (longer) { write.Write(new byte[8]); write.Write((ushort)kind); write.Write(new byte[14]); }
        write.Write("data"u8);
        write.Write(promised);
        write.Write(new byte[frames * 4]);
        Assert.Equal(new SongEnds(0, frames, true), With(data.ToArray(), f => SongEnds.Of(f, 44100)));
    }

    [Fact]
    public void DamagedFilesDoNoHarm()
    {
        Assert.Equal(default(SongEnds), SongEnds.Of("nowhere.mp3", 44100));
        var random = new Random(1);
        foreach (var name in new[] { "song.wav", "song.m4a", "apple.m4a", "song.mp3", "cover.mp3" })
        {
            var good = File.ReadAllBytes(Samples.Get("songs/" + name));
            for (var i = 0; i < 60; i++)
            {
                var bad = good[..(i % 3 == 0 ? random.Next(400) : random.Next(good.Length))];
                if (i % 2 == 0) for (var n = 0; n < 40 && bad.Length > 0; n++) bad[random.Next(Math.Min(bad.Length, 4000))] = (byte)random.Next(256);
                var ends = With(bad, f => SongEnds.Of(f, 44100));
                Assert.True(ends.Skip >= 0 && ends.Length is null or >= 0, $"{name}: {ends}");
                Assert.True(ends.Length is not null || !ends.Index, $"{name}: {ends}");
            }
        }
    }

    private static T With<T>(byte[] data, Func<string, T> look)
    {
        var file = Path.GetTempFileName();
        try { File.WriteAllBytes(file, data); return look(file); }
        finally { File.Delete(file); }
    }
}
