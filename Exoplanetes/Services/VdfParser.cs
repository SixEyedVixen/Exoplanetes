using System.Globalization;
using System.Text;

namespace Exoplanetes.Services;

/// <summary>
/// Minimal Valve KeyValues (VDF/ACF) parser for Steam manifests, libraryfolders.vdf,
/// and streaming extraction of playtime/last-played data from large localconfig.vdf files.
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

    /// <summary>
    /// Streams a Steam localconfig.vdf file without materializing a full DOM tree,
    /// skipping unrelated sections (friends, chat, cloud, etc.) and extracting only
    /// LastPlayed and Playtime under Software/Valve/Steam/apps.
    /// </summary>
    public static void ReadSteamAppsActivity(
        string localConfigPath,
        Dictionary<uint, (long? LastPlayed, long? PlaytimeMinutes)> target)
    {
        using var stream = new FileStream(
            localConfigPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite,
            bufferSize: 16384);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 16384);

        var scanner = new StreamingVdfScanner(reader);
        scanner.ExtractSteamApps(target);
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

    private sealed class StreamingVdfScanner
    {
        private readonly StreamReader _reader;
        private readonly StringBuilder _tokenBuffer = new(64);
        private int _peeked = -2;

        public StreamingVdfScanner(StreamReader reader)
        {
            _reader = reader;
        }

        public void ExtractSteamApps(Dictionary<uint, (long? LastPlayed, long? PlaytimeMinutes)> target)
        {
            while (true)
            {
                SkipWhitespaceAndComments();
                int ch = PeekChar();
                if (ch < 0)
                {
                    return;
                }

                if (ch == '}')
                {
                    ReadChar();
                    continue;
                }

                var key = ReadToken();
                if (key is null)
                {
                    return;
                }

                SkipWhitespaceAndComments();
                if (PeekChar() == '{')
                {
                    ReadChar();
                    if (key.Equals("UserLocalConfigStore", StringComparison.OrdinalIgnoreCase))
                    {
                        NavigatePath(["Software", "Valve", "Steam", "apps"], 0, target);
                        return;
                    }
                    else if (key.Equals("Software", StringComparison.OrdinalIgnoreCase))
                    {
                        NavigatePath(["Valve", "Steam", "apps"], 0, target);
                        return;
                    }
                    else
                    {
                        SkipBlockBody();
                    }
                }
                else
                {
                    SkipToken();
                }
            }
        }

        private void NavigatePath(
            string[] segments,
            int depth,
            Dictionary<uint, (long? LastPlayed, long? PlaytimeMinutes)> target)
        {
            var expected = segments[depth];
            while (true)
            {
                SkipWhitespaceAndComments();
                int ch = PeekChar();
                if (ch < 0)
                {
                    return;
                }

                if (ch == '}')
                {
                    ReadChar();
                    return;
                }

                var key = ReadToken();
                if (key is null)
                {
                    return;
                }

                SkipWhitespaceAndComments();
                if (PeekChar() == '{')
                {
                    ReadChar();
                    if (key.Equals(expected, StringComparison.OrdinalIgnoreCase))
                    {
                        if (depth == segments.Length - 1)
                        {
                            ParseAppsBlock(target);
                        }
                        else
                        {
                            NavigatePath(segments, depth + 1, target);
                        }
                        return;
                    }

                    SkipBlockBody();
                }
                else
                {
                    SkipToken();
                }
            }
        }

        private void ParseAppsBlock(Dictionary<uint, (long? LastPlayed, long? PlaytimeMinutes)> target)
        {
            while (true)
            {
                SkipWhitespaceAndComments();
                int ch = PeekChar();
                if (ch < 0)
                {
                    return;
                }

                if (ch == '}')
                {
                    ReadChar();
                    return;
                }

                var key = ReadToken();
                if (key is null)
                {
                    return;
                }

                SkipWhitespaceAndComments();
                if (PeekChar() == '{')
                {
                    ReadChar();
                    if (uint.TryParse(key, NumberStyles.Integer, CultureInfo.InvariantCulture, out uint appId))
                    {
                        ParseSingleAppBlock(appId, target);
                    }
                    else
                    {
                        SkipBlockBody();
                    }
                }
                else
                {
                    SkipToken();
                }
            }
        }

        private void ParseSingleAppBlock(
            uint appId,
            Dictionary<uint, (long? LastPlayed, long? PlaytimeMinutes)> target)
        {
            long? lastPlayed = null;
            long? playtime = null;

            while (true)
            {
                SkipWhitespaceAndComments();
                int ch = PeekChar();
                if (ch < 0)
                {
                    break;
                }

                if (ch == '}')
                {
                    ReadChar();
                    break;
                }

                var key = ReadToken();
                if (key is null)
                {
                    break;
                }

                SkipWhitespaceAndComments();
                if (PeekChar() == '{')
                {
                    ReadChar();
                    SkipBlockBody();
                }
                else if (key.Equals("LastPlayed", StringComparison.OrdinalIgnoreCase))
                {
                    var val = ReadToken();
                    if (long.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var lp) && lp > 0)
                    {
                        lastPlayed = lp;
                    }
                }
                else if (key.Equals("Playtime", StringComparison.OrdinalIgnoreCase))
                {
                    var val = ReadToken();
                    if (long.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var pt) && pt > 0)
                    {
                        playtime = pt;
                    }
                }
                else
                {
                    SkipToken();
                }
            }

            if (lastPlayed is null && playtime is null)
            {
                return;
            }

            if (!target.TryGetValue(appId, out var existing) || (lastPlayed ?? 0) >= (existing.LastPlayed ?? 0))
            {
                target[appId] = (lastPlayed, playtime);
            }
        }

        private void SkipBlockBody()
        {
            int depth = 1;
            while (depth > 0)
            {
                SkipWhitespaceAndComments();
                int ch = PeekChar();
                if (ch < 0)
                {
                    return;
                }

                if (ch == '{')
                {
                    ReadChar();
                    depth++;
                }
                else if (ch == '}')
                {
                    ReadChar();
                    depth--;
                }
                else
                {
                    SkipToken();
                }
            }
        }

        private void SkipWhitespaceAndComments()
        {
            while (true)
            {
                int ch = PeekChar();
                if (ch < 0)
                {
                    return;
                }

                if (char.IsWhiteSpace((char)ch))
                {
                    ReadChar();
                    continue;
                }

                if (ch == '/')
                {
                    ReadChar();
                    if (PeekChar() == '/')
                    {
                        ReadChar();
                        while (true)
                        {
                            int next = ReadChar();
                            if (next < 0 || next == '\n')
                            {
                                break;
                            }
                        }
                        continue;
                    }

                    // Unexpected single slash; treat as skipped character.
                    continue;
                }

                return;
            }
        }

        private void SkipToken()
        {
            SkipWhitespaceAndComments();
            int ch = PeekChar();
            if (ch < 0)
            {
                return;
            }

            if (ch == '"')
            {
                ReadChar();
                while (true)
                {
                    int next = ReadChar();
                    if (next < 0 || next == '"')
                    {
                        return;
                    }

                    if (next == '\\')
                    {
                        _ = ReadChar();
                    }
                }
            }

            while (true)
            {
                int next = PeekChar();
                if (next < 0 || char.IsWhiteSpace((char)next) || next == '{' || next == '}')
                {
                    return;
                }
                ReadChar();
            }
        }

        private string? ReadToken()
        {
            SkipWhitespaceAndComments();
            int ch = PeekChar();
            if (ch < 0)
            {
                return null;
            }

            _tokenBuffer.Clear();
            if (ch == '"')
            {
                ReadChar();
                while (true)
                {
                    int next = ReadChar();
                    if (next < 0 || next == '"')
                    {
                        break;
                    }

                    if (next == '\\')
                    {
                        int esc = ReadChar();
                        if (esc < 0)
                        {
                            break;
                        }
                        _tokenBuffer.Append((char)esc switch
                        {
                            'n' => '\n',
                            't' => '\t',
                            'r' => '\r',
                            '\\' => '\\',
                            '"' => '"',
                            _ => (char)esc,
                        });
                    }
                    else
                    {
                        _tokenBuffer.Append((char)next);
                    }
                }

                return _tokenBuffer.ToString();
            }

            while (true)
            {
                int next = PeekChar();
                if (next < 0 || char.IsWhiteSpace((char)next) || next == '{' || next == '}')
                {
                    break;
                }

                _tokenBuffer.Append((char)ReadChar());
            }

            return _tokenBuffer.Length > 0 ? _tokenBuffer.ToString() : null;
        }

        private int PeekChar()
        {
            if (_peeked == -2)
            {
                _peeked = _reader.Read();
            }
            return _peeked;
        }

        private int ReadChar()
        {
            if (_peeked != -2)
            {
                int val = _peeked;
                _peeked = -2;
                return val;
            }
            return _reader.Read();
        }
    }
}
