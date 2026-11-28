using System.Text;

namespace Exoplanetes.Services;

/// <summary>
/// Minimal Valve KeyValues (VDF/ACF) text parser for Steam manifests, libraryfolders.vdf, and localconfig.vdf.
/// </summary>
internal sealed class VdfNode
{
    public Dictionary<string, VdfNode> Children { get; } = new(StringComparer.OrdinalIgnoreCase);
    public string? Value { get; }
    public bool IsObject => Value is null;

    private VdfNode(string? value)
    {
        Value = value;
    }

    public static VdfNode CreateObject() => new(null);
    public static VdfNode CreateValue(string value) => new(value);

    public VdfNode? GetNode(params string[] path)
    {
        var current = this;
        foreach (var segment in path)
        {
            if (!current.Children.TryGetValue(segment, out var next))
            {
                return null;
            }
            current = next;
        }
        return current;
    }

    public string? GetString(params string[] path) => GetNode(path)?.Value;

    public static VdfNode Parse(string text)
    {
        int index = 0;
        var root = CreateObject();
        ParseObject(text, ref index, root);
        return root;
    }

    private static void ParseObject(string text, ref int index, VdfNode target)
    {
        while (index < text.Length)
        {
            SkipWhitespaceAndComments(text, ref index);
            if (index >= text.Length)
            {
                break;
            }

            if (text[index] == '}')
            {
                index++;
                break;
            }

            var key = ReadToken(text, ref index);
            if (key is null)
            {
                break;
            }

            SkipWhitespaceAndComments(text, ref index);
            if (index >= text.Length)
            {
                break;
            }

            if (text[index] == '{')
            {
                index++;
                var child = CreateObject();
                ParseObject(text, ref index, child);
                target.Children[key] = child;
            }
            else
            {
                var value = ReadToken(text, ref index) ?? string.Empty;
                target.Children[key] = CreateValue(value);
            }
        }
    }

    private static void SkipWhitespaceAndComments(string text, ref int index)
    {
        while (index < text.Length)
        {
            if (char.IsWhiteSpace(text[index]))
            {
                index++;
                continue;
            }

            if (index + 1 < text.Length && text[index] == '/' && text[index + 1] == '/')
            {
                index += 2;
                while (index < text.Length && text[index] != '\n')
                {
                    index++;
                }
                continue;
            }

            break;
        }
    }

    private static string? ReadToken(string text, ref int index)
    {
        SkipWhitespaceAndComments(text, ref index);
        if (index >= text.Length)
        {
            return null;
        }

        if (text[index] == '"')
        {
            index++;
            var sb = new StringBuilder();
            while (index < text.Length)
            {
                char ch = text[index++];
                if (ch == '\\' && index < text.Length)
                {
                    char esc = text[index++];
                    sb.Append(esc switch
                    {
                        'n' => '\n',
                        't' => '\t',
                        'r' => '\r',
                        '\\' => '\\',
                        '"' => '"',
                        _ => esc,
                    });
                }
                else if (ch == '"')
                {
                    break;
                }
                else
                {
                    sb.Append(ch);
                }
            }
            return sb.ToString();
        }

        int start = index;
        while (index < text.Length && !char.IsWhiteSpace(text[index]) && text[index] != '{' && text[index] != '}')
        {
            index++;
        }
        return index > start ? text[start..index] : null;
    }
}
