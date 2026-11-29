using System.Diagnostics;
using System.Text.RegularExpressions;
using CommunityToolkit.WinUI.Controls;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;

namespace Exoplanetes.Launcher.Rendering;

/// <summary>
/// Markdown the way Command Palette shows it: the Community Toolkit MarkdownTextBlock with
/// CmdPal's theme tweaks (DetailsPane.xaml / ContentPage.xaml), plus a small inline renderer
/// for Adaptive Card text (bold, italic, code, links).
/// </summary>
internal static partial class Markdown
{
    private static MarkdownConfig? _config;

    public static MarkdownTextBlock Create(string? text)
    {
        var block = new MarkdownTextBlock
        {
            Config = Config,
            Text = text ?? string.Empty,
            UseEmphasisExtras = true,
            UsePipeTables = true,
            UseAutoLinks = true,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            IsTabStop = false,
        };
        block.OnLinkClicked += (_, args) =>
        {
            if (args.Uri is { } uri)
            {
                OpenUrl(uri);
            }
        };
        return block;
    }

    private static MarkdownConfig Config => _config ??= new MarkdownConfig
    {
        ImageProvider = new LocalImageProvider(),
        Themes = new MarkdownThemes
        {
            // CmdPal's DefaultMarkdownThemeConfig
            H3FontSize = 12,
            H3FontWeight = FontWeights.Normal,
            InlineCodeBackground = Brush("ControlFillColorDefaultBrush"),
            InlineCodeBorderBrush = Brush("ControlElevationBorderBrush"),
            InlineCodeCornerRadius = new CornerRadius(2),
            InlineCodeForeground = Brush("TextFillColorSecondaryBrush"),
            InlineCodePadding = new Thickness(2, 0, 2, 1),
        },
    };

    private static Brush Brush(string key)
        => Application.Current.Resources.TryGetValue(key, out var value) && value is Brush brush ? brush : new SolidColorBrush(Microsoft.UI.Colors.Transparent);

    /// <summary>Renders inline markdown (bold, italic, code, links) into a single TextBlock.</summary>
    public static TextBlock RenderInline(string? text)
    {
        var block = new TextBlock { TextWrapping = TextWrapping.Wrap };
        AddInlines(block.Inlines, text ?? string.Empty);
        return block;
    }

    private static void AddInlines(InlineCollection inlines, string text)
    {
        var position = 0;
        foreach (Match match in InlineRegex().Matches(text))
        {
            if (match.Index > position)
            {
                inlines.Add(new Run { Text = text[position..match.Index] });
            }

            if (match.Groups["code"].Success)
            {
                inlines.Add(new Run { Text = match.Groups["code"].Value, FontFamily = new FontFamily("Cascadia Mono, Consolas") });
            }
            else if (match.Groups["bold"].Success)
            {
                var bold = new Bold();
                AddInlines(bold.Inlines, match.Groups["bold"].Value);
                inlines.Add(bold);
            }
            else if (match.Groups["italic"].Success)
            {
                var italic = new Italic();
                AddInlines(italic.Inlines, match.Groups["italic"].Value);
                inlines.Add(italic);
            }
            else if (match.Groups["linktext"].Success)
            {
                var link = new Hyperlink();
                link.Inlines.Add(new Run { Text = match.Groups["linktext"].Value });
                if (Uri.TryCreate(match.Groups["url"].Value, UriKind.Absolute, out var uri))
                {
                    link.Click += (_, _) => OpenUrl(uri);
                }

                inlines.Add(link);
            }

            position = match.Index + match.Length;
        }

        if (position < text.Length)
        {
            inlines.Add(new Run { Text = text[position..] });
        }
    }

    internal static void OpenUrl(Uri uri)
    {
        try
        {
            Process.Start(new ProcessStartInfo(uri.ToString()) { UseShellExecute = true });
        }
        catch (Exception)
        {
        }
    }

    [GeneratedRegex(@"`(?<code>[^`]+)`|\*\*(?<bold>.+?)\*\*|__(?<bold>.+?)__|(?<![\w*])\*(?<italic>[^*\s][^*]*?)\*(?!\w)|(?<!\w)_(?<italic>[^_\s][^_]*?)_(?!\w)|\[(?<linktext>[^\]]+)\]\((?<url>[^)\s]+)\)")]
    private static partial Regex InlineRegex();

    /// <summary>Loads markdown images from local files as well as the web.</summary>
    private sealed class LocalImageProvider : IImageProvider
    {
        public bool ShouldUseThisProvider(string url) => true;

        public Task<Image> GetImage(string url) => Task.FromResult(IconLoader.CreateImage(url, 240));
    }
}
