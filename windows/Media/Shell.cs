using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.System.Com.StructuredStorage;
using Windows.Win32.System.Variant;
using Windows.Win32.UI.Shell;
using Windows.Win32.UI.Shell.PropertiesSystem;

namespace SimpleVideoEditor.Media;

/// <summary>
/// What Windows shows about a video in its own folders: a picture, and how long it is. For a video that is only in the
/// cloud, both can come from the cloud's own program. Nothing in here downloads the video.
/// </summary>
internal static unsafe class Shell
{
    /// <summary>Null when Windows doesn't know.</summary>
    public static double? Length(string file, GETPROPERTYSTOREFLAGS how = GETPROPERTYSTOREFLAGS.GPS_DEFAULT)
    {
        using var item = Item(file);
        if (item is null) return null;
        var id = IPropertyStore.IID_Guid;
        void* found;
        if (item.Ptr->GetPropertyStore(how, &id, &found).Failed) return null;
        using var store = new Com<IPropertyStore>((IPropertyStore*)found);
        var key = PInvoke.PKEY_Media_Duration;
        var value = new PROPVARIANT();
        if (store.Ptr->GetValue(&key, &value).Failed) return null;
        double? seconds = value.vt == VARENUM.VT_UI8 && value.uhVal > 0 ? value.uhVal / 1e7 : null;
        PInvoke.PropVariantClear(&value);
        return seconds;
    }

    /// <summary>Null when Windows has none.</summary>
    /// <param name="width">The longest side it may have.</param>
    public static Picture? Picture(string file, int width, SIIGBF how = SIIGBF.SIIGBF_THUMBNAILONLY)
    {
        using var item = Item(file);
        using var pictures = item?.As<IShellItemImageFactory>();
        if (pictures is null) return null;
        HBITMAP bitmap;
        if (pictures.Ptr->GetImage(new SIZE(width, width), how, &bitmap).Failed) return null;
        try { return Read(bitmap); }
        finally { PInvoke.DeleteObject(new HGDIOBJ(bitmap.Value)); }
    }

    private static Com<IShellItem2>? Item(string file)
    {
        var id = IShellItem2.IID_Guid;
        void* item;
        fixed (char* path = file) return PInvoke.SHCreateItemFromParsingName(path, null, &id, &item).Succeeded ? new((IShellItem2*)item) : null;
    }

    private static Picture? Read(HBITMAP bitmap)
    {
        BITMAP about;
        if (PInvoke.GetObject(new HGDIOBJ(bitmap.Value), sizeof(BITMAP), &about) == 0) return null;
        int width = about.bmWidth, height = Math.Abs(about.bmHeight);
        if (width <= 0 || height == 0) return null;
        var layout = new BITMAPINFO();
        // A negative height puts the top row first.
        layout.bmiHeader = new() { biSize = (uint)sizeof(BITMAPINFOHEADER), biWidth = width, biHeight = -height, biPlanes = 1, biBitCount = 32 };
        var pixels = new byte[width * height * 4];
        var screen = PInvoke.CreateCompatibleDC(default);
        int rows;
        fixed (byte* p = pixels) rows = PInvoke.GetDIBits(screen, bitmap, 0, (uint)height, p, &layout, DIB_USAGE.DIB_RGB_COLORS);
        PInvoke.DeleteDC(screen);
        if (rows != height) return null;
        // Nothing shines through a video, whatever the bitmap says.
        for (var i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
        return new(width, height, pixels);
    }
}
