namespace SimpleVideoEditor.Sound;

/// <summary>
/// One AAC packet, made here, to stand in for a packet from Windows that a player would turn into a click.
/// It keeps the number and the windows of the packet it replaces, so it fits the ones beside it.
/// </summary>
public static class AacPacket
{
    private const string Pairs =
        "0011gg10012112221331322023023341144224433430035152254415533554456226616336164g3gg5g3g464g64046042g555gg7g2g827723765" +
        "566gga7371g97g1g1747gb74gc8gg1669g2857aggd83823850gebg754867760584gfcg1881eg58dg39857729869293fg4968609459877819a306" +
        "a291954a2a963a69a488a597b31a70a6793b5aa14bb2d26ad32bg05bb5b4987a890g4d073db6d1d4c32dd58a6ba8a7e2c41b4cb13c1dc27b3e5c" +
        "5de44eb7e3c5d6c680b82c99e56daaf28b9ae6a95eb9e12e6c1cd808d77cc77df3c16e2ff5f41e9b4fe78dd98c5f3fabbac8f6f78ef17e90099d" +
        "9cc9e8ade9ca6f7f9ef8bbbe1facaedbdabdbc8febdccdf9eaa0cb9f0accb0ceafdd0decfafbbfedd00bdefcfdcfe0eedfc0ef0e0cfef00fff";

    // Codes for the pairs this one code book uses. Built on the first packet, not while the app is starting.
    private static readonly uint[] Book = Codes();
    private static double[]? wide, narrow;

    /// <param name="sound">The two frames that the packet covers: 2048 times left and right.</param>
    /// <param name="like">The packet it replaces. The new one has the same number and the same kind of windows, so it fits its neighbours.</param>
    /// <returns>Null when that packet is of a kind that can't be made here.</returns>
    public static byte[]? Make(ReadOnlySpan<short> sound, ReadOnlySpan<byte> like)
    {
        if (like.Length < 2 || like[0] >> 5 != 1 || (like[0] & 1) != 1 || ((like[1] >> 4) & 1) != 0) return null;
        // Apple's players leave out a packet, without a word, when its number isn't that of the one before.
        var number = (like[0] >> 1) & 15;
        var s = (like[1] >> 5) & 3;
        var blocks = s == 2 ? 8 : 1;
        var lines = s == 2 ? 128 : 1024;
        var spec = new double[2 * blocks * lines];
        for (var ch = 0; ch < 2; ch++)
            for (var block = 0; block < blocks; block++)
                Mdct(sound, ch, s, block, spec.AsSpan((ch * blocks + block) * lines, lines));
        double top = 0;
        foreach (var v in spec) top = Math.Max(top, Math.Abs(v));
        var g = 60;
        while (g < 255 && Raw(top, g) >= 8191) g++;
        for (; g <= 255; g++)
            if (Write(spec, s, number, g, blocks, lines) is { } packet) return packet;
        return null;
    }

    // The cosine repeats every 4N, so one table answers every term of the sum.
    private static double[] Table(int n)
    {
        var slot = n == 2048 ? wide : narrow;
        if (slot is not null) return slot;
        slot = new double[n * 4];
        for (var i = 0; i < slot.Length; i++) slot[i] = Math.Cos(Math.PI / (2.0 * n) * i);
        if (n == 2048) wide = slot; else narrow = slot;
        return slot;
    }

    private static void Mdct(ReadOnlySpan<short> sound, int ch, int s, int block, Span<double> dest)
    {
        var n = dest.Length * 2;
        var origin = s == 2 ? 448 + 128 * block : 0;
        var z = new double[n];
        for (var i = 0; i < n; i++) z[i] = At(sound, origin + i, ch) * (s == 2 ? Sine(i, 256) : Window(s, i));
        var cos = Table(n);
        var mod = n * 4;
        for (var k = 0; k < dest.Length; k++)
        {
            double sum = 0;
            var step = 2 * (2 * k + 1);
            var a = (1 + n / 2) * (2 * k + 1) % mod;
            for (var i = 0; i < n; i++)
            {
                sum += z[i] * cos[a];
                a += step;
                if (a >= mod) a -= mod;
            }
            dest[k] = sum * 2;
        }
    }

    private static double Window(int s, int n)
    {
        if (n < 1024)
        {
            if (s != 3) return Sine(n, 2048);
            return n < 448 ? 0 : n < 576 ? Sine(n - 448, 256) : 1;
        }
        if (s != 1) return Sine(n, 2048);
        return n < 1472 ? 1 : n < 1600 ? Sine(n - 1472 + 128, 256) : 0;
    }

    private static double Sine(int i, int m) => Math.Sin(Math.PI / m * (i + 0.5));
    private static short At(ReadOnlySpan<short> sound, int frame, int channel) { var i = frame * 2 + channel; return (uint)i < (uint)sound.Length ? sound[i] : (short)0; }
    private static double Raw(double v, int g) => Math.Pow(Math.Abs(v) * Math.Pow(2, -0.25 * (g - 100)), 0.75) + 0.4054;
    private static int Quant(double v, int g) => Raw(v, g) >= 8191 ? 8191 : (int)Raw(v, g);

    private static byte[]? Write(double[] spec, int s, int number, int g, int blocks, int lines)
    {
        var o = new Out();
        o.Put(1, 3); o.Put(number, 4); o.Put(1, 1);
        o.Put(0, 1); o.Put(s, 2); o.Put(0, 1);
        if (s == 2) { o.Put(14, 4); o.Put(0, 7); } else { o.Put(49, 6); o.Put(0, 1); }
        o.Put(0, 2);
        for (var ch = 0; ch < 2; ch++)
        {
            o.Put(g, 8);
            for (var block = 0; block < blocks; block++)
            {
                o.Put(11, 4);
                if (s == 2) { o.Put(7, 3); o.Put(7, 3); o.Put(0, 3); } else { o.Put(31, 5); o.Put(18, 5); }
            }
            o.Zeros(blocks * (s == 2 ? 14 : 49));
            o.Put(0, 3);
            for (var block = 0; block < blocks; block++)
            {
                var at = (ch * blocks + block) * lines;
                for (var k = 0; k < lines; k += 2)
                {
                    var (a, b) = (Level(spec[at + k], g), Level(spec[at + k + 1], g));
                    var pair = Book[Math.Min(Math.Abs(a), 16) * 17 + Math.Min(Math.Abs(b), 16)];
                    o.Put((int)pair, (int)(pair >> 16));
                    if (a != 0) o.Put(a < 0 ? 1 : 0, 1);
                    if (b != 0) o.Put(b < 0 ? 1 : 0, 1);
                    o.Escape(Math.Abs(a));
                    o.Escape(Math.Abs(b));
                }
            }
        }
        return o.Finish();
    }

    private static int Level(double v, int g) { var q = Quant(v, g); return v < 0 ? -q : q; }

    private static uint[] Codes()
    {
        if (Pairs.Length != 578) throw new InvalidOperationException("The code table is the wrong length.");
        var book = new uint[289];
        ReadOnlySpan<int> count = [2, 6, 7, 16, 59, 55, 95, 43, 6];
        int at = 0, code = 0;
        for (var len = 4; len <= 12; len++)
        {
            for (var n = 0; n < count[len - 4]; n++, code++)
            {
                var slot = Digit(Pairs[at++]) * 17 + Digit(Pairs[at++]);
                if ((uint)slot >= (uint)book.Length || book[slot] != 0) throw new InvalidOperationException("The code table repeats itself.");
                book[slot] = (uint)(len << 16 | code);
            }
            code <<= 1;
        }
        foreach (var entry in book) if (entry == 0) throw new InvalidOperationException("The code table has a hole.");
        return book;

        static int Digit(char c) => c <= '9' ? c - '0' : c is >= 'a' and <= 'g' ? c - 'a' + 10 : throw new InvalidOperationException("The code table has a digit it can't use.");
    }

    /// <summary>Bits one after the other. More than 1000 bytes don't fit into a packet for certain, so there it stops.</summary>
    private sealed class Out
    {
        private readonly byte[] data = new byte[1000];
        private int at, bits;
        private ulong word;
        private bool full;

        public void Put(int value, int count)
        {
            while (count > 0 && !full)
            {
                var n = Math.Min(16, count);
                count -= n;
                word = (word << n) | (uint)((value >> count) & ((1 << n) - 1));
                bits += n;
                while (bits >= 8)
                {
                    bits -= 8;
                    if (at < data.Length) data[at] = (byte)(word >> bits);
                    if (++at > data.Length) full = true;
                }
                word &= bits == 0 ? 0 : (1ul << bits) - 1;
            }
        }

        public void Zeros(int count) { while (count > 0 && !full) { var n = Math.Min(8, count); Put(0, n); count -= n; } }

        public void Escape(int v)
        {
            if (v < 16) return;
            var m = 0;
            for (var x = v; x > 1; x >>= 1) m++;
            if (m > 4) Put((1 << (m - 4)) - 1, m - 4);
            Put(0, 1);
            Put(v - (1 << m), m);
        }

        public byte[]? Finish()
        {
            if (full || at * 8L + bits + 3 > 8000) return null;
            Put(7, 3);
            if (full || at > data.Length) return null;
            if (bits > 0)
            {
                if (at >= data.Length) return null;
                data[at++] = (byte)(word << (8 - bits));
            }
            return data[..at];
        }
    }
}
