using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Exoplanetes.Launcher.Rendering;

/// <summary>
/// Minimal Adaptive Card templating: <c>${path}</c> bindings, <c>$data</c> array repeats,
/// <c>$when</c> conditions and <c>$root</c>. Enough for every form Exoplanetes and the toolkit's
/// Settings page produce.
/// </summary>
internal static partial class AdaptiveCardTemplate
{
    public static JsonObject? Expand(string templateJson, string? dataJson)
    {
        JsonNode? template;
        JsonNode? data = null;
        try
        {
            template = JsonNode.Parse(templateJson);
            if (!string.IsNullOrWhiteSpace(dataJson))
            {
                data = JsonNode.Parse(dataJson);
            }
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }

        if (template is not JsonObject)
        {
            return null;
        }

        return ExpandNode(template, data, data) as JsonObject;
    }

    private static JsonNode? ExpandNode(JsonNode? node, JsonNode? context, JsonNode? root)
    {
        switch (node)
        {
            case JsonObject obj:
            {
                if (obj.TryGetPropertyValue("$when", out var when) && !IsTruthy(ExpandValue(when, context, root)))
                {
                    return null;
                }

                var result = new JsonObject();
                foreach (var (key, value) in obj)
                {
                    if (key is "$when" or "$data")
                    {
                        continue;
                    }

                    var expanded = ExpandNode(value, context, root);
                    result[key] = expanded;
                }

                return result;
            }

            case JsonArray array:
            {
                var result = new JsonArray();
                foreach (var element in array)
                {
                    if (element is JsonObject elementObj && elementObj.TryGetPropertyValue("$data", out var dataBinding))
                    {
                        var scoped = ExpandValue(dataBinding, context, root);
                        if (scoped is JsonArray items)
                        {
                            foreach (var item in items)
                            {
                                if (ExpandNode(elementObj, item, root) is { } repeated)
                                {
                                    result.Add(repeated);
                                }
                            }
                        }
                        else if (ExpandNode(elementObj, scoped, root) is { } single)
                        {
                            result.Add(single);
                        }

                        continue;
                    }

                    if (ExpandNode(element, context, root) is { } expanded)
                    {
                        result.Add(expanded);
                    }
                }

                return result;
            }

            default:
                return ExpandValue(node, context, root);
        }
    }

    private static JsonNode? ExpandValue(JsonNode? node, JsonNode? context, JsonNode? root)
    {
        if (node is not JsonValue value || !value.TryGetValue<string>(out var text) || !text.Contains("${", StringComparison.Ordinal))
        {
            return node?.DeepClone();
        }

        var whole = WholeBindingRegex().Match(text);
        if (whole.Success)
        {
            // Keep the bound value's own type (arrays, bools, numbers).
            return Resolve(whole.Groups[1].Value, context, root)?.DeepClone() ?? JsonValue.Create(string.Empty);
        }

        var replaced = BindingRegex().Replace(text, m => Stringify(Resolve(m.Groups[1].Value, context, root)));
        return JsonValue.Create(replaced);
    }

    private static JsonNode? Resolve(string expression, JsonNode? context, JsonNode? root)
    {
        var path = expression.Trim();
        var negate = path.StartsWith('!');
        if (negate)
        {
            path = path[1..].Trim();
        }

        JsonNode? current = context;
        if (path.StartsWith("$root", StringComparison.Ordinal))
        {
            current = root;
            path = path["$root".Length..].TrimStart('.');
        }
        else if (path.StartsWith("$data", StringComparison.Ordinal))
        {
            path = path["$data".Length..].TrimStart('.');
        }

        if (path.Length > 0)
        {
            foreach (var segment in path.Split('.'))
            {
                current = current is JsonObject obj ? GetCaseInsensitive(obj, segment) : null;
                if (current is null)
                {
                    break;
                }
            }
        }

        return negate ? JsonValue.Create(!IsTruthy(current)) : current;
    }

    private static JsonNode? GetCaseInsensitive(JsonObject obj, string key)
    {
        if (obj.TryGetPropertyValue(key, out var exact))
        {
            return exact;
        }

        foreach (var (name, value) in obj)
        {
            if (string.Equals(name, key, StringComparison.OrdinalIgnoreCase))
            {
                return value;
            }
        }

        return null;
    }

    internal static string Stringify(JsonNode? node)
    {
        if (node is null)
        {
            return string.Empty;
        }

        if (node is JsonValue value)
        {
            if (value.TryGetValue<string>(out var s))
            {
                return s;
            }

            if (value.TryGetValue<bool>(out var b))
            {
                return b ? "true" : "false";
            }

            if (value.TryGetValue<double>(out var d))
            {
                return d.ToString(CultureInfo.InvariantCulture);
            }
        }

        return node.ToJsonString();
    }

    private static bool IsTruthy(JsonNode? node)
    {
        if (node is null)
        {
            return false;
        }

        if (node is JsonValue value)
        {
            if (value.TryGetValue<bool>(out var b))
            {
                return b;
            }

            if (value.TryGetValue<string>(out var s))
            {
                return s.Length > 0 && !string.Equals(s, "false", StringComparison.OrdinalIgnoreCase);
            }

            if (value.TryGetValue<double>(out var d))
            {
                return d != 0;
            }
        }

        return node is not JsonArray array || array.Count > 0;
    }

    [GeneratedRegex(@"^\$\{([^}]*)\}$")]
    private static partial Regex WholeBindingRegex();

    [GeneratedRegex(@"\$\{([^}]*)\}")]
    private static partial Regex BindingRegex();
}
