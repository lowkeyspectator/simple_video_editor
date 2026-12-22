using System.Buffers.Binary;
using System.Text;

namespace SimpleVideoEditor.Media.Tests;

/// <summary>Prints how an MP4 file is put together.</summary>
internal static class Boxes
{
    private static readonly HashSet<string> Folders = ["moov", "trak", "mdia", "minf", "stbl", "edts"];

    /// <summary>Whether the index comes before the pictures.</summary>
    public static bool IndexFirst(string file)
    {
        var data = File.ReadAllBytes(file).AsSpan();
        return data.IndexOf("moov"u8) is > 0 and var index && index < data.IndexOf("mdat"u8);
    }

    public static void Print(string file)
    {
        using var f = File.OpenRead(file);
        var top = new List<string>();
        var head = new byte[16];
        for (long at = 0; at + 8 <= f.Length;)
        {
            f.Position = at;
            f.ReadExactly(head, 0, (int)Math.Min(16, f.Length - at));
            long size = BinaryPrimitives.ReadUInt32BigEndian(head);
            var type = Encoding.Latin1.GetString(head, 4, 4);
            if (size == 1) size = BinaryPrimitives.ReadInt64BigEndian(head.AsSpan(8)); else if (size == 0) size = f.Length - at;
            top.Add($"{type} {size}");
            if (type == "moov")
            {
                var data = new byte[size];
                f.Position = at;
                f.ReadExactly(data);
                var words = new List<string>();
                Walk(data, 8, data.Length, words);
                Check.Note("index: " + string.Join("  ", words));
            }
            at += Math.Max(8, size);
        }
        Check.Note("file: " + string.Join(", ", top));
    }

    private static void Walk(byte[] d, int from, int to, List<string> words)
    {
        for (var at = from; at + 8 <= to;)
        {
            var size = (int)BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(at));
            var type = Encoding.Latin1.GetString(d, at + 4, 4);
            if (size < 8) return;
            var s = at + 8;
            if (Folders.Contains(type)) { words.Add(type); Walk(d, s, at + size, words); }
            else words.Add(type switch
            {
                "mvhd" or "mdhd" => d[s] == 1 ? $"{type} {U(s + 20)}/s long {I64(s + 24)}" : $"{type} {U(s + 12)}/s long {U(s + 16)}",
                "elst" => "elst " + string.Join(",", Enumerable.Range(0, Math.Min(6, U(s + 4))).Select(i => d[s] == 1 ? $"({I64(s + 8 + 20 * i)} from {I64(s + 16 + 20 * i)})" : $"({U(s + 8 + 12 * i)} from {U(s + 12 + 12 * i)})")),
                "stts" or "ctts" => $"{type}[{U(s + 4)}] " + string.Join(",", Enumerable.Range(0, Math.Min(8, U(s + 4))).Select(i => $"{U(s + 8 + 8 * i)}x{U(s + 12 + 8 * i)}")),
                "stss" => $"stss[{U(s + 4)}] " + string.Join(",", Enumerable.Range(0, Math.Min(8, U(s + 4))).Select(i => U(s + 8 + 4 * i))),
                "stsd" => $"stsd {Encoding.Latin1.GetString(d, s + 12, 4)} {Convert.ToHexString(d, s + 8, Math.Min(size - 16, 240))}",
                "stsc" or "stco" or "co64" => $"{type}[{U(s + 4)}]",
                "stsz" => $"stsz[{U(s + 8)}]",
                "tkhd" => $"tkhd {Convert.ToHexString(d, s, 4)} matrix {Convert.ToHexString(d, s + (d[s] == 1 ? 52 : 40), 36)}",
                _ => $"{type} {size}",
            });
            at += size;
        }
        int U(int at) => BinaryPrimitives.ReadInt32BigEndian(d.AsSpan(at));
        long I64(int at) => BinaryPrimitives.ReadInt64BigEndian(d.AsSpan(at));
    }
}
