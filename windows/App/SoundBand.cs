using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Media.Imaging;
using Rectangle = Microsoft.UI.Xaml.Shapes.Rectangle;

namespace SimpleVideoEditor.Views;

/// <summary>
/// How loud the video is, along the trim strip, so a cheer can be seen as well as heard. All of it is one picture that is
/// painted here: there are hundreds of bars, and a zoom changes every one of them many times a second.
/// </summary>
public sealed partial class SoundBand : Grid
{
    // The bars stay clear of the yellow line below them.
    private const double High = 26, Below = 4, Above = 2;

    private readonly Rectangle bars = new();
    private WriteableBitmap? paper;
    private byte[] dots = [];

    public SoundBand()
    {
        Height = High;
        VerticalAlignment = VerticalAlignment.Bottom;
        IsHitTestVisible = false;
        Visibility = Visibility.Collapsed;
        // White on a dark band can be seen over snow as well as at night.
        Background = new SolidColorBrush(Windows.UI.Color.FromArgb(140, 0, 0, 0));
        Children.Add(bars);
    }

    /// <param name="all">Where each bar begins, and how wide and high it is, as Waveform gives them.</param>
    public void Paint(IEnumerable<(double X, double Width, double Height)> all, double width)
    {
        var k = XamlRoot?.RasterizationScale ?? 1;
        // As many dots as XAML gives this band, or they would be stretched and blurred.
        int across = (int)Math.Ceiling(width * k - 0.01), down = (int)Math.Round(High * k, MidpointRounding.AwayFromZero);
        if (across < 1) return;
        if (paper is null || paper.PixelWidth != across || paper.PixelHeight != down)
        {
            dots = new byte[across * down * 4];
            bars.Fill = new ImageBrush { ImageSource = paper = new(across, down), Stretch = Stretch.Fill };
        }
        Array.Clear(dots);
        var paint = MemoryMarshal.Cast<byte, uint>(dots.AsSpan());
        double floor = down - Math.Round(Below * k), room = floor - Above * k;
        foreach (var (x, wide, high) in all)
        {
            // Edges seldom fall between two dots, so the dots there are only partly white.
            double left = Math.Max(0, x * k), right = Math.Min(across, (x + wide) * k), top = floor - Math.Max(k, high * room);
            for (var column = (int)left; column < right; column++)
                for (var row = (int)top; row < floor; row++)
                {
                    var part = (Math.Min(column + 1, right) - Math.Max(column, left)) * Math.Min(1, row + 1 - top);
                    paint[row * across + column] = (uint)(242 * part) * 0x01010101;
                }
        }
        dots.CopyTo(paper.PixelBuffer);
        paper.Invalidate();
    }
}
