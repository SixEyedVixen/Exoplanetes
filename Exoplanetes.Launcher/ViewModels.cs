using Microsoft.CommandPalette.Extensions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace Exoplanetes.Launcher;

/// <summary>One row in the main list: an item, or a section header like CmdPal's.</summary>
public sealed class ListRow
{
    private ListRow()
    {
    }

    public IListItem? Item { get; private init; }

    public bool IsSection { get; private init; }

    public string Title { get; private init; } = string.Empty;

    public string Subtitle { get; private init; } = string.Empty;

    public string Section { get; private init; } = string.Empty;

    public IIconInfo? Icon { get; private init; }

    public IReadOnlyList<TagView> Tags { get; private init; } = [];

    public Visibility SubtitleVisibility => Subtitle.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    public Visibility TagsVisibility => Tags.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

    internal static ListRow FromItem(IListItem item)
    {
        var tags = (Safe.Obj(() => item.Tags) ?? []).Where(t => t is not null).Select(t => new TagView(t)).ToList();
        return new ListRow
        {
            Item = item,
            Title = Safe.Str(() => item.Title),
            Subtitle = Safe.Str(() => item.Subtitle),
            Section = Safe.Str(() => item.Section),
            Icon = Safe.Obj(() => item.Icon) ?? Safe.Obj(() => item.Command?.Icon),

            // CmdPal caps visible tags at 3 so they never push the title out of view.
            Tags = tags.Count > 3 ? [.. tags.Take(3), TagView.Overflow(tags.Count - 3)] : tags,
        };
    }

    internal static ListRow Header(string section) => new() { IsSection = true, Title = section, Section = section };
}

public sealed class TagView
{
    private TagView(string text)
    {
        Text = text;
    }

    // Created on a worker thread: keep plain colors here and make brushes on the UI thread.
    internal TagView(ITag tag)
    {
        Text = Safe.Str(() => tag.Text);
        ToolTip = Safe.Str(() => tag.ToolTip) is { Length: > 0 } tip ? tip : null;
        _foreground = ToColor(() => tag.Foreground);
        _background = ToColor(() => tag.Background);
    }

    private readonly Windows.UI.Color? _foreground;
    private readonly Windows.UI.Color? _background;

    public string Text { get; }

    public string? ToolTip { get; }

    public Brush? Foreground => _foreground is { } c ? new SolidColorBrush(c) : Theme("TagForeground");

    public Brush? Background => _background is { } c ? new SolidColorBrush(c) : Theme("TagBackground");

    internal static TagView Overflow(int count) => new("+" + count);

    private static Windows.UI.Color? ToColor(Func<OptionalColor> read)
    {
        try
        {
            var color = read();
            if (!color.HasValue)
            {
                return null;
            }

            return Windows.UI.Color.FromArgb(color.Color.A, color.Color.R, color.Color.G, color.Color.B);
        }
        catch (Exception)
        {
            return null;
        }
    }

    internal static Brush? Theme(string key)
        => Application.Current.Resources.TryGetValue(key, out var value) ? value as Brush : null;
}

/// <summary>One row in the More menu (CmdPal's ContextMenu).</summary>
public sealed class ContextEntry
{
    private ContextEntry()
    {
    }

    public ICommandContextItem? Item { get; private init; }

    public bool IsSeparator { get; private init; }

    public bool IsCritical { get; private init; }

    public string Title { get; private init; } = string.Empty;

    public IIconInfo? Icon { get; private init; }

    public string Shortcut { get; private init; } = string.Empty;

    public Brush? TitleBrush => IsCritical ? TagView.Theme("SystemFillColorCriticalBrush") : TagView.Theme("TextFillColorPrimaryBrush");

    public Brush? ShortcutBrush => IsCritical ? TagView.Theme("SystemFillColorCriticalBrush") : TagView.Theme("MenuFlyoutItemKeyboardAcceleratorTextForeground");

    internal static ContextEntry Separator() => new() { IsSeparator = true };

    internal static ContextEntry? From(IContextItem? context)
    {
        if (context is ISeparatorContextItem)
        {
            return Separator();
        }

        if (context is not ICommandContextItem item)
        {
            return null;
        }

        var title = Safe.Str(() => item.Title);
        if (title.Length == 0)
        {
            title = Safe.Str(() => item.Command?.Name);
        }

        var critical = false;
        KeyChord chord = default;
        try
        {
            critical = item.IsCritical;
            chord = item.RequestedShortcut;
        }
        catch (Exception)
        {
        }

        return new ContextEntry
        {
            Item = item,
            Title = title,
            IsCritical = critical,
            Icon = Safe.Obj(() => item.Icon) ?? Safe.Obj(() => item.Command?.Icon),
            Shortcut = FormatChord(chord),
        };
    }

    internal static string FormatChord(KeyChord chord)
    {
        if (chord.Vkey == 0)
        {
            return string.Empty;
        }

        var parts = new List<string>(4);
        if (chord.Modifiers.HasFlag(VirtualKeyModifiers.Control))
        {
            parts.Add("Ctrl");
        }

        if (chord.Modifiers.HasFlag(VirtualKeyModifiers.Menu))
        {
            parts.Add("Alt");
        }

        if (chord.Modifiers.HasFlag(VirtualKeyModifiers.Shift))
        {
            parts.Add("Shift");
        }

        if (chord.Modifiers.HasFlag(VirtualKeyModifiers.Windows))
        {
            parts.Add("Win");
        }

        var key = (VirtualKey)chord.Vkey;
        parts.Add(key switch
        {
            >= VirtualKey.Number0 and <= VirtualKey.Number9 => ((char)('0' + (key - VirtualKey.Number0))).ToString(),
            >= VirtualKey.A and <= VirtualKey.Z => ((char)chord.Vkey).ToString(),
            VirtualKey.Delete => "Del",
            _ => key.ToString(),
        });
        return string.Join("+", parts);
    }
}

public sealed partial class ListRowTemplateSelector : DataTemplateSelector
{
    public DataTemplate? ItemTemplate { get; set; }

    public DataTemplate? SectionTemplate { get; set; }

    protected override DataTemplate? SelectTemplateCore(object item) => item is ListRow { IsSection: true } ? SectionTemplate : ItemTemplate;

    protected override DataTemplate? SelectTemplateCore(object item, DependencyObject container) => SelectTemplateCore(item);
}

public sealed partial class ListRowStyleSelector : StyleSelector
{
    public Style? ItemStyle { get; set; }

    public Style? SectionStyle { get; set; }

    protected override Style? SelectStyleCore(object item, DependencyObject container) => item is ListRow { IsSection: true } ? SectionStyle : ItemStyle;
}

public sealed partial class ContextEntryTemplateSelector : DataTemplateSelector
{
    public DataTemplate? ItemTemplate { get; set; }

    public DataTemplate? SeparatorTemplate { get; set; }

    protected override DataTemplate? SelectTemplateCore(object item) => item is ContextEntry { IsSeparator: true } ? SeparatorTemplate : ItemTemplate;

    protected override DataTemplate? SelectTemplateCore(object item, DependencyObject container) => SelectTemplateCore(item);
}

/// <summary>CommunityToolkit's StringVisibilityConverter (EmptyValue=Visible), used by SearchTextBoxStyle.</summary>
public sealed partial class ReverseStringVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
        => string.IsNullOrEmpty(value as string) ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, string language) => throw new NotSupportedException();
}

internal static class Safe
{
    internal static string Str(Func<string?> read)
    {
        try
        {
            return read() ?? string.Empty;
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }

    internal static T? Obj<T>(Func<T?> read)
        where T : class
    {
        try
        {
            return read();
        }
        catch (Exception)
        {
            return null;
        }
    }
}
