using System.Collections.Concurrent;
using Microsoft.CommandPalette.Extensions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Windows.Storage.Streams;
using FontFamily = Microsoft.UI.Xaml.Media.FontFamily;

namespace Exoplanetes.Launcher.Rendering;

/// <summary>
/// Turns Command Palette <see cref="IIconInfo"/> values (Segoe Fluent glyphs, emoji,
/// image files, .exe icons, URLs or streams) into WinUI elements, like CmdPal's IconBox.
/// </summary>
internal static class IconLoader
{
    private static readonly ConcurrentDictionary<string, Task<ImageSource?>> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly string[] ImageExtensions = [".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp", ".tif", ".tiff", ".jfif", ".ico", ".svg"];

    public static bool IsDarkTheme { get; set; } = true;

    public static FrameworkElement? Create(IIconInfo? icon, double size, int decodeWidth = 0)
    {
        IIconData? data;
        try
        {
            data = icon is null ? null : (IsDarkTheme ? icon.Dark : icon.Light) ?? icon.Light ?? icon.Dark;
        }
        catch (Exception)
        {
            return null;
        }

        if (data is null)
        {
            return null;
        }

        string? text;
        IRandomAccessStreamReference? stream;
        try
        {
            text = data.Icon;
            stream = data.Data;
        }
        catch (Exception)
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            return stream is null ? null : CreateFromStream(stream, size);
        }

        if (IsGlyph(text))
        {
            var isPrivateUse = text[0] >= '\uE000' && text[0] <= '\uF8FF';
            if (isPrivateUse)
            {
                return new FontIcon
                {
                    Glyph = text,
                    FontSize = size,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                };
            }

            return new TextBlock
            {
                Text = text,
                FontFamily = new FontFamily("Segoe UI Emoji"),
                FontSize = size * 0.85,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                TextAlignment = TextAlignment.Center,
            };
        }

        var image = new Image
        {
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _ = LoadIntoAsync(image, text, decodeWidth > 0 ? decodeWidth : (int)Math.Ceiling(size * 2));
        return image;
    }

    /// <summary>Loads any image source (URL or local path) for markdown and adaptive-card images.</summary>
    public static Image CreateImage(string pathOrUrl, double maxHeight, int decodeWidth = 900)
    {
        var image = new Image { Stretch = Stretch.Uniform, MaxHeight = maxHeight, HorizontalAlignment = HorizontalAlignment.Left };
        _ = LoadIntoAsync(image, pathOrUrl, decodeWidth);
        return image;
    }

    private static bool IsGlyph(string text)
    {
        if (text.Length > 4)
        {
            return false;
        }

        // A short string with no path characters is a font glyph or an emoji.
        return text.IndexOfAny(['\\', '/', '.', ':']) < 0;
    }

    private static async Task LoadIntoAsync(Image image, string path, int decodeWidth)
    {
        try
        {
            var source = await Cache.GetOrAdd(path + "|" + decodeWidth, _ => LoadAsync(path, decodeWidth));
            if (source is not null)
            {
                image.Source = source;
            }
        }
        catch (Exception)
        {
        }
    }

    private static async Task<ImageSource?> LoadAsync(string path, int decodeWidth)
    {
        // Runs on the UI thread: bitmap sources must be created there.
        if (Uri.TryCreate(path, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            if (uri.AbsolutePath.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
            {
                return new SvgImageSource(uri);
            }

            return new BitmapImage(uri) { DecodePixelWidth = decodeWidth, DecodePixelType = DecodePixelType.Logical };
        }

        var filePath = path;
        if (uri is { IsFile: true })
        {
            filePath = uri.LocalPath;
        }
        else if (uri is { Scheme: "ms-appx" })
        {
            filePath = uri.AbsolutePath.TrimStart('/').Replace('/', Path.DirectorySeparatorChar);
        }

        // Package-relative paths ("Assets\icon.png") resolve next to the app, as in the MSIX.
        if (!Path.IsPathRooted(filePath) && !filePath.StartsWith('%'))
        {
            filePath = Path.Combine(AppContext.BaseDirectory, filePath);
        }

        var comma = filePath.LastIndexOf(',');
        if (comma > 2 && !File.Exists(filePath))
        {
            filePath = filePath[..comma]; // "C:\game.exe,0" style icon references
        }

        filePath = Environment.ExpandEnvironmentVariables(filePath.Trim('"'));
        if (!File.Exists(filePath))
        {
            return null;
        }

        var ext = Path.GetExtension(filePath).ToLowerInvariant();
        var file = await StorageFile.GetFileFromPathAsync(filePath);
        if (Array.IndexOf(ImageExtensions, ext) >= 0)
        {
            using var stream = await file.OpenReadAsync();
            if (ext == ".svg")
            {
                var svg = new SvgImageSource();
                await svg.SetSourceAsync(stream);
                return svg;
            }

            var bitmap = new BitmapImage();
            if (ext != ".ico")
            {
                bitmap.DecodePixelWidth = decodeWidth;
                bitmap.DecodePixelType = DecodePixelType.Logical;
            }

            await bitmap.SetSourceAsync(stream);
            return bitmap;
        }

        // .exe, .lnk, .url, .bat ... use the file's shell icon.
        using var thumbnail = await file.GetThumbnailAsync(ThumbnailMode.SingleItem, 64, ThumbnailOptions.UseCurrentScale);
        if (thumbnail is null)
        {
            return null;
        }

        var icon = new BitmapImage();
        await icon.SetSourceAsync(thumbnail);
        return icon;
    }

    private static Image CreateFromStream(IRandomAccessStreamReference reference, double size)
    {
        var image = new Image { Width = size, Height = size, Stretch = Stretch.Uniform };
        _ = LoadStreamAsync(image, reference);
        return image;
    }

    private static async Task LoadStreamAsync(Image image, IRandomAccessStreamReference reference)
    {
        try
        {
            using var stream = await reference.OpenReadAsync();
            var bitmap = new BitmapImage();
            await bitmap.SetSourceAsync(stream);
            image.Source = bitmap;
        }
        catch (Exception)
        {
        }
    }
}

/// <summary>Displays an <see cref="IIconInfo"/> bound from XAML (CmdPal's IconBox).</summary>
public sealed partial class IconBox : ContentControl
{
    public static readonly DependencyProperty IconProperty = DependencyProperty.Register(
        nameof(Icon), typeof(object), typeof(IconBox), new PropertyMetadata(null, OnChanged));

    public static readonly DependencyProperty IconSizeProperty = DependencyProperty.Register(
        nameof(IconSize), typeof(double), typeof(IconBox), new PropertyMetadata(16.0, OnChanged));

    public IconBox()
    {
        IsTabStop = false;
        HorizontalContentAlignment = HorizontalAlignment.Center;
        VerticalContentAlignment = VerticalAlignment.Center;
    }

    public object? Icon
    {
        get => GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    public double IconSize
    {
        get => (double)GetValue(IconSizeProperty);
        set => SetValue(IconSizeProperty, value);
    }

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var box = (IconBox)d;
        box.Content = IconLoader.Create(box.Icon as IIconInfo, box.IconSize);
    }
}
