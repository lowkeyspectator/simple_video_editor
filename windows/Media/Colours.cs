using System.Drawing;
using System.Numerics;
using Windows.Win32.Media.MediaFoundation;

namespace SimpleVideoEditor.Media;

/// <summary>What the numbers stored in a picture stand for, as far as the video says. Zero is for what it doesn't.</summary>
internal readonly record struct Colours(MFVideoTransferMatrix Matrix, MFVideoTransferFunction Curve, MFVideoPrimaries Primaries, MFNominalRange Range)
{
    /// <summary>What nearly all videos use.</summary>
    public static readonly Colours Usual = new(MFVideoTransferMatrix.MFVideoTransferMatrix_BT709, MFVideoTransferFunction.MFVideoTransFunc_709, MFVideoPrimaries.MFVideoPrimaries_BT709, MFNominalRange.MFNominalRange_16_235);

    /// <summary>Without a note about it, small pictures use the colours of old televisions.</summary>
    public Colours For(Size size) => Matrix != 0 ? this : this with
    {
        Matrix = Math.Min(size.Width, size.Height) < 720 ? MFVideoTransferMatrix.MFVideoTransferMatrix_BT601 : MFVideoTransferMatrix.MFVideoTransferMatrix_BT709,
    };

    /// <summary>
    /// Fills in the zeros from a file's own note. The numbers there are the standard's, which Windows numbers differently.
    /// The range is filled in only when nothing was said about it yet.
    /// </summary>
    public Colours From((int Primaries, int Curve, int Matrix, bool Full)? note) => note is { } n ? this with
    {
        Primaries = Primaries != 0 ? Primaries : n.Primaries switch
        {
            1 => MFVideoPrimaries.MFVideoPrimaries_BT709,
            5 => MFVideoPrimaries.MFVideoPrimaries_BT470_2_SysBG,
            6 => MFVideoPrimaries.MFVideoPrimaries_SMPTE170M,
            7 => MFVideoPrimaries.MFVideoPrimaries_SMPTE240M,
            9 => MFVideoPrimaries.MFVideoPrimaries_BT2020,
            11 => MFVideoPrimaries.MFVideoPrimaries_DCI_P3,
            12 => MFVideoPrimaries.MFVideoPrimaries_Display_P3,
            _ => MFVideoPrimaries.MFVideoPrimaries_Unknown,
        },
        Curve = Curve != 0 ? Curve : n.Curve switch
        {
            1 or 6 => MFVideoTransferFunction.MFVideoTransFunc_709,
            7 => MFVideoTransferFunction.MFVideoTransFunc_240M,
            13 => MFVideoTransferFunction.MFVideoTransFunc_sRGB,
            14 or 15 => MFVideoTransferFunction.MFVideoTransFunc_2020,
            16 => MFVideoTransferFunction.MFVideoTransFunc_2084,
            18 => MFVideoTransferFunction.MFVideoTransFunc_HLG,
            _ => MFVideoTransferFunction.MFVideoTransFunc_Unknown,
        },
        Matrix = Matrix != 0 ? Matrix : n.Matrix switch
        {
            1 => MFVideoTransferMatrix.MFVideoTransferMatrix_BT709,
            5 or 6 => MFVideoTransferMatrix.MFVideoTransferMatrix_BT601,
            7 => MFVideoTransferMatrix.MFVideoTransferMatrix_SMPTE240M,
            9 => MFVideoTransferMatrix.MFVideoTransferMatrix_BT2020_10,
            _ => MFVideoTransferMatrix.MFVideoTransferMatrix_Unknown,
        },
        Range = Range != 0 ? Range : n.Full ? MFNominalRange.MFNominalRange_0_255 : MFNominalRange.MFNominalRange_16_235,
    } : this;

    /// <summary>How the shader has to read brightness: 0 when the numbers can be used as they are.</summary>
    public int Light => Curve switch
    {
        MFVideoTransferFunction.MFVideoTransFunc_HLG => 1,
        MFVideoTransferFunction.MFVideoTransFunc_2084 => 2,
        _ => Primaries is MFVideoPrimaries.MFVideoPrimaries_BT2020 or MFVideoPrimaries.MFVideoPrimaries_Display_P3 or MFVideoPrimaries.MFVideoPrimaries_DCI_P3 ? 3 : 0,
    };

    /// <summary>Brighter than ordinary screens can show.</summary>
    public bool Hdr => Light is 1 or 2;

    /// <summary>Whether they are stored the way nearly all videos do it.</summary>
    public bool Store709 => Matrix == Usual.Matrix && Range != MFNominalRange.MFNominalRange_0_255 && Light == 0;

    // How much red and blue add to brightness.
    private (double Red, double Blue) Weights => Matrix switch
    {
        MFVideoTransferMatrix.MFVideoTransferMatrix_BT601 => (0.299, 0.114),
        MFVideoTransferMatrix.MFVideoTransferMatrix_SMPTE240M => (0.212, 0.087),
        MFVideoTransferMatrix.MFVideoTransferMatrix_BT2020_10 or MFVideoTransferMatrix.MFVideoTransferMatrix_BT2020_12 => (0.2627, 0.0593),
        _ => (0.2126, 0.0722),
    };

    /// <summary>Rows of three factors and a constant that turn a stored brightness and colour, read as 0 to 1, into red, green and blue.</summary>
    /// <param name="deep">Ten bits, kept in the upper part of sixteen.</param>
    public double[][] ToScreen(bool deep)
    {
        var (red, blue) = Weights;
        var green = 1 - red - blue;
        var full = Range == MFNominalRange.MFNominalRange_0_255;
        double most = deep ? 1023 : 255, step = deep ? 4 : 1, read = deep ? 65535 / (64 * 1023.0) : 1;
        double black = full ? 0 : 16 * step / most, y = full ? 1 : most / (219 * step), middle = 128 * step / most, c = full ? 1 : most / (224 * step);
        return
        [
            Row(0, 2 * (1 - red)),
            Row(-2 * blue * (1 - blue) / green, -2 * red * (1 - red) / green),
            Row(2 * (1 - blue), 0),
        ];
        double[] Row(double u, double v) => [read * y, read * c * u, read * c * v, -black * y - middle * c * (u + v)];
    }

    /// <summary>Turns ordinary red, green and blue into the brightness and colour that nearly all videos store.</summary>
    public static readonly double[][] ToVideo =
    [
        [0.2126 * 219 / 255, 0.7152 * 219 / 255, 0.0722 * 219 / 255, 16 / 255.0],
        [-0.2126 / 1.8556 * 224 / 255, -0.7152 / 1.8556 * 224 / 255, 0.5 * 224 / 255, 128 / 255.0],
        [0.5 * 224 / 255, -0.7152 / 1.5748 * 224 / 255, -0.0722 / 1.5748 * 224 / 255, 128 / 255.0],
    ];

    public static readonly double[][] Same = [[1, 0, 0, 0], [0, 1, 0, 0], [0, 0, 1, 0]];

    /// <summary>Turns the red, green and blue of a camera with richer colours into ordinary ones.</summary>
    public double[][] ToOrdinary => Primaries switch
    {
        MFVideoPrimaries.MFVideoPrimaries_BT2020 => [[1.6605, -0.5876, -0.0728, 0], [-0.1246, 1.1329, -0.0083, 0], [-0.0182, -0.1006, 1.1187, 0]],
        MFVideoPrimaries.MFVideoPrimaries_Display_P3 or MFVideoPrimaries.MFVideoPrimaries_DCI_P3 => [[1.2249, -0.2247, 0, 0], [-0.0420, 1.0419, 0, 0], [-0.0197, -0.0786, 1.0979, 0]],
        _ => Same,
    };

    /// <summary>One after the other, as a single step.</summary>
    public static double[][] Then(double[][] first, double[][] second) =>
        [.. second.Select(s => Enumerable.Range(0, 4).Select(i => s[0] * first[0][i] + s[1] * first[1][i] + s[2] * first[2][i] + (i == 3 ? s[3] : 0)).ToArray())];

    public static Vector4 Vector(double[] row) => new((float)row[0], (float)row[1], (float)row[2], (float)row[3]);
}
