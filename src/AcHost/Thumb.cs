using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AcHost;

/// <summary>
/// Loads a small preview of an image file into an <see cref="Image"/> without blocking the UI:
/// <c>&lt;Image local:Thumb.Path="{Binding Preview}"/&gt;</c>.
/// Decoding is done once per file on a worker thread, at the size it is shown, and cached.
/// </summary>
public static class Thumb
{
    // Wide enough for the largest preview in the UI, before display scaling.
    private const int Width = 240;

    // Touched only on the UI thread; holds the task so concurrent requests share one decode.
    private static readonly Dictionary<string, Task<ImageSource?>> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static readonly DependencyProperty PathProperty = DependencyProperty.RegisterAttached(
        "Path", typeof(string), typeof(Thumb), new PropertyMetadata(null, OnPathChanged));

    public static string? GetPath(DependencyObject d) => (string?)d.GetValue(PathProperty);
    public static void SetPath(DependencyObject d, string? value) => d.SetValue(PathProperty, value);

    private static async void OnPathChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Image image) return;
        image.Source = null;
        if (e.NewValue is not string path || path.Length == 0) return;

        if (!Cache.TryGetValue(path, out var task))
        {
            var width = (int)(Width * Math.Min(VisualTreeHelper.GetDpi(image).DpiScaleX, 2));
            task = Task.Run(() => Decode(path, width));
            Cache[path] = task;
        }
        var source = await task;
        // Virtualized rows are recycled: only apply if this Image still wants the same file.
        if (string.Equals(GetPath(image), path, StringComparison.OrdinalIgnoreCase))
            image.Source = source;
    }

    private static ImageSource? Decode(string path, int width)
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.UriSource = new Uri(path, UriKind.Absolute);
            bmp.CacheOption = BitmapCacheOption.OnLoad; // read fully now so the file is not kept open
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bmp.DecodePixelWidth = width;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or UnauthorizedAccessException
                                       or InvalidOperationException or ArgumentException or FileFormatException)
        {
            return null; // missing or broken image: the placeholder stays
        }
    }
}
