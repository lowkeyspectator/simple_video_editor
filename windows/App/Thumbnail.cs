using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Media.Imaging;
using Rectangle = Microsoft.UI.Xaml.Shapes.Rectangle;

namespace SimpleVideoEditor.Views;

/// <summary>A picture from a video. It loads in the background and fades in when it is there.</summary>
public sealed partial class Thumbnail : Grid
{
    private readonly Rectangle face = new() { Opacity = 0 };
    private readonly FontIcon missing = new() { Glyph = "\uE8B2", FontSize = 20, Opacity = 0.5, Visibility = Visibility.Collapsed };
    private PictureRequest? wanted;
    private CancellationTokenSource? loading;

    public Thumbnail()
    {
        Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 38, 38, 41));
        RequestedTheme = ElementTheme.Dark;
        AutomationProperties.SetAccessibilityView(this, AccessibilityView.Raw);
        Children.Add(missing);
        Children.Add(face);
        Motion.Grow(face, 0.22);
    }

    /// <summary>For a picture that takes up most of the window.</summary>
    public bool Big { set => missing.FontSize = value ? 56 : 20; }

    /// <summary>The picture itself, once it is there.</summary>
    public ImageSource? Source => (face.Fill as ImageBrush)?.ImageSource;

    /// <summary>Comes a little closer while the pointer is on it.</summary>
    public bool Near
    {
        set
        {
            face.CenterPoint = new(face.ActualSize / 2, 0);
            face.Scale = value && Motion.On ? new(1.035f, 1.035f, 1) : System.Numerics.Vector3.One;
        }
    }

    /// <param name="settle">Waits until the request stops changing, so a strip of pictures isn't decoded again for every step of a zoom.</param>
    public async void Show(PictureRequest? request, bool settle = false)
    {
        if (request == wanted) return;
        var other = wanted?.File != request?.File;
        settle &= wanted is not null;
        wanted = request;
        loading?.Cancel();
        if (other)
        {
            face.OpacityTransition = null;
            face.Opacity = 0;
            face.Fill = null;
            missing.Visibility = Visibility.Collapsed;
        }
        if (request is not { } r) return;
        var cancel = (loading = new()).Token;
        Picture? picture = null;
        try
        {
            if (settle) await Task.Delay(95, cancel);
            var began = Environment.TickCount64;
            picture = await App.Engine.PictureAsync(r, cancel);
            if (cancel.IsCancellationRequested) return;
            // A picture that was ready anyway shouldn't make a show of it.
            face.OpacityTransition = Motion.On && Environment.TickCount64 - began > 30 ? new ScalarTransition { Duration = TimeSpan.FromSeconds(0.2) } : null;
        }
        catch (OperationCanceledException) { return; }
        catch (Exception e) when (e is EditorException or IOException or UnauthorizedAccessException or NotImplementedException) { }
        if (cancel.IsCancellationRequested) return;
        missing.Visibility = Look.When(picture is null);
        if (picture is null) return;
        var bitmap = new WriteableBitmap(picture.Width, picture.Height);
        picture.Pixels.CopyTo(bitmap.PixelBuffer);
        face.Fill = new ImageBrush { ImageSource = bitmap, Stretch = Stretch.UniformToFill };
        face.Opacity = 1;
    }
}
