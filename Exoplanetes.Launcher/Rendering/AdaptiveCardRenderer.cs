using System.Text.Json.Nodes;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Exoplanetes.Launcher.Rendering;

/// <summary>
/// Renders the Adaptive Card subset Command Palette forms use (TextBlock, Image, Container,
/// ColumnSet, FactSet, Input.Text / Number / Toggle / ChoiceSet, Action.Submit / OpenUrl)
/// with WinUI controls. Spacing and the type ramp follow CmdPal's Adaptive Cards host config
/// (Controls/AdaptiveHostConfigJson.cs). Submitting returns the inputs JSON the toolkit expects.
/// </summary>
internal sealed class AdaptiveCardRenderer
{
    private readonly Dictionary<string, Func<string>> _inputs = new(StringComparer.Ordinal);
    private readonly Action<string, string> _submit;
    private Control? _firstInput;
    private string? _firstSubmitData;

    private AdaptiveCardRenderer(Action<string, string> submit)
    {
        _submit = submit;
    }

    /// <param name="submit">Called with (inputsJson, actionDataJson).</param>
    public static FrameworkElement Render(string templateJson, string? dataJson, Action<string, string> submit, out Control? firstInput)
    {
        var renderer = new AdaptiveCardRenderer(submit);
        var card = AdaptiveCardTemplate.Expand(templateJson, dataJson);
        if (card is null)
        {
            firstInput = null;
            return new TextBlock { Text = "This form could not be displayed.", Opacity = 0.7 };
        }

        var panel = new StackPanel();
        renderer.AddElements(panel, card["body"] as JsonArray);

        if (card["actions"] is JsonArray actions && actions.Count > 0)
        {
            var bar = renderer.ActionBar(actions);
            bar.Margin = new Thickness(0, panel.Children.Count > 0 ? 8 : 0, 0, 0);
            panel.Children.Add(bar);
        }

        // Enter in a single-line text box submits, like CmdPal's ContentFormControl.
        panel.KeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Enter && e.OriginalSource is TextBox { AcceptsReturn: false } && renderer._firstSubmitData is { } data)
            {
                e.Handled = true;
                renderer._submit(renderer.CollectInputs(), data);
            }
        };

        firstInput = renderer._firstInput;
        return panel;
    }

    private static double Spacing(string spacing) => spacing switch
    {
        "None" => 0,
        "Small" => 4,
        "Medium" => 16,
        "Large" => 24,
        "ExtraLarge" => 32,
        "Padding" => 12,
        _ => 8,
    };

    private void AddElements(Panel panel, JsonArray? elements)
    {
        if (elements is null)
        {
            return;
        }

        foreach (var node in elements)
        {
            if (node is not JsonObject element)
            {
                continue;
            }

            if (element["isVisible"] is JsonValue visible && visible.TryGetValue<bool>(out var isVisible) && !isVisible)
            {
                continue;
            }

            var rendered = RenderElement(element);
            if (rendered is null)
            {
                continue;
            }

            var top = panel.Children.Count == 0 ? 0 : Spacing(Str(element, "spacing"));
            if (Bool(element, "separator") && panel.Children.Count > 0)
            {
                panel.Children.Add(new Border
                {
                    Height = 1,
                    Margin = new Thickness(0, top, 0, 0),
                    Background = ThemeBrush("DividerStrokeColorDefaultBrush"),
                });
            }

            rendered.Margin = new Thickness(0, top, 0, 0);
            panel.Children.Add(rendered);
        }
    }

    private FrameworkElement? RenderElement(JsonObject element)
    {
        return Str(element, "type") switch
        {
            "TextBlock" => TextBlockElement(element),
            "RichTextBlock" => RichText(element),
            "Image" => ImageElement(element),
            "Container" => Container(element),
            "ColumnSet" => ColumnSet(element),
            "FactSet" => FactSet(element),
            "ActionSet" => element["actions"] is JsonArray a ? ActionBar(a) : null,
            "Input.Text" => TextInput(element),
            "Input.Number" => TextInput(element),
            "Input.Date" or "Input.Time" => TextInput(element),
            "Input.Toggle" => ToggleInput(element),
            "Input.ChoiceSet" => ChoiceInput(element),
            _ => null,
        };
    }

    private static TextBlock TextBlockElement(JsonObject element)
    {
        var block = Markdown.RenderInline(Str(element, "text"));
        var wrap = Bool(element, "wrap");
        block.TextWrapping = wrap ? TextWrapping.WrapWholeWords : TextWrapping.NoWrap;
        block.TextTrimming = TextTrimming.CharacterEllipsis;
        block.IsTextSelectionEnabled = true;

        var style = Str(element, "style");
        var size = Str(element, "size");
        var weight = Str(element, "weight");
        if (style is "heading")
        {
            size = size.Length > 0 ? size : "Large";
            weight = weight.Length > 0 ? weight : "Bolder";
        }

        block.FontSize = size switch
        {
            "Small" => 12,
            "Medium" => 16,
            "Large" => 20,
            "ExtraLarge" => 28,
            _ => 14,
        };
        block.FontWeight = weight switch
        {
            "Bolder" => FontWeights.SemiBold,
            "Lighter" => FontWeights.Light,
            _ => FontWeights.Normal,
        };

        var color = Str(element, "color");
        if (color is "Attention")
        {
            block.Foreground = ThemeBrush("SystemFillColorCriticalBrush");
        }
        else if (color is "Good")
        {
            block.Foreground = ThemeBrush("SystemFillColorSuccessBrush");
        }
        else if (color is "Warning")
        {
            block.Foreground = ThemeBrush("SystemFillColorCautionBrush");
        }
        else if (color is "Accent")
        {
            block.Foreground = ThemeBrush("AccentTextFillColorPrimaryBrush");
        }
        else if (Bool(element, "isSubtle"))
        {
            block.Foreground = ThemeBrush("TextFillColorSecondaryBrush");
        }

        return block;
    }

    private static TextBlock RichText(JsonObject element)
    {
        var text = string.Concat((element["inlines"] as JsonArray ?? [])
            .Select(n => n is JsonObject o ? Str(o, "text") : AdaptiveCardTemplate.Stringify(n)));
        return TextBlockElement(new JsonObject { ["text"] = text, ["wrap"] = true });
    }

    private static Image ImageElement(JsonObject element)
    {
        var size = Str(element, "size") switch
        {
            "Small" => 16,
            "Medium" => 24,
            "Large" => 32,
            _ => 240,
        };
        var image = IconLoader.CreateImage(Str(element, "url"), size);
        if (size < 100)
        {
            image.Width = size;
            image.Height = size;
        }

        return image;
    }

    private StackPanel Container(JsonObject element)
    {
        var panel = new StackPanel();
        AddElements(panel, element["items"] as JsonArray);
        return panel;
    }

    private Grid ColumnSet(JsonObject element)
    {
        var grid = new Grid { ColumnSpacing = 8 };
        var col = 0;
        foreach (var node in element["columns"] as JsonArray ?? [])
        {
            if (node is not JsonObject column)
            {
                continue;
            }

            var width = Str(column, "width");
            GridLength length;
            if (width is "auto")
            {
                length = GridLength.Auto;
            }
            else if (width.EndsWith("px", StringComparison.Ordinal) && double.TryParse(width[..^2], out var px))
            {
                length = new GridLength(px);
            }
            else if (double.TryParse(width, out var weight))
            {
                length = new GridLength(weight, GridUnitType.Star);
            }
            else
            {
                length = width is "stretch" or "" ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
            }

            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = length });
            var panel = new StackPanel
            {
                VerticalAlignment = Str(column, "verticalContentAlignment") switch
                {
                    "Center" => VerticalAlignment.Center,
                    "Bottom" => VerticalAlignment.Bottom,
                    _ => VerticalAlignment.Top,
                },
            };
            AddElements(panel, column["items"] as JsonArray);
            Grid.SetColumn(panel, col++);
            grid.Children.Add(panel);
        }

        return grid;
    }

    private static Grid FactSet(JsonObject element)
    {
        var grid = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MaxWidth = 150 });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var row = 0;
        foreach (var node in element["facts"] as JsonArray ?? [])
        {
            if (node is not JsonObject fact)
            {
                continue;
            }

            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var title = new TextBlock { Text = Str(fact, "title"), FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.WrapWholeWords };
            var value = Markdown.RenderInline(Str(fact, "value"));
            Grid.SetRow(title, row);
            Grid.SetRow(value, row);
            Grid.SetColumn(value, 1);
            grid.Children.Add(title);
            grid.Children.Add(value);
            row++;
        }

        return grid;
    }

    private StackPanel TextInput(JsonObject element)
    {
        var panel = LabeledPanel(element);
        var multiline = Bool(element, "isMultiline");
        Control input;
        Func<string> getter;
        if (Str(element, "style") is "Password")
        {
            var box = new PasswordBox { Password = Str(element, "value"), PlaceholderText = Str(element, "placeholder") };
            input = box;
            getter = () => box.Password;
        }
        else
        {
            var box = new TextBox
            {
                Text = Str(element, "value"),
                PlaceholderText = Str(element, "placeholder"),
                AcceptsReturn = multiline,
                TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
                MinHeight = multiline ? 72 : 0,
            };
            input = box;
            getter = () => box.Text;
        }

        Register(element, input, getter);
        panel.Children.Add(input);
        return panel;
    }

    private CheckBox ToggleInput(JsonObject element)
    {
        var valueOn = Str(element, "valueOn", "true");
        var valueOff = Str(element, "valueOff", "false");
        var title = Str(element, "title").Trim();
        var label = Str(element, "label").Trim();
        var text = title.Length > 0 ? title : label;
        var box = new CheckBox
        {
            IsChecked = string.Equals(Str(element, "value"), valueOn, StringComparison.OrdinalIgnoreCase),
            Content = text.Length > 0 ? new TextBlock { Text = text, TextWrapping = TextWrapping.WrapWholeWords } : null,
            VerticalAlignment = VerticalAlignment.Center,
            MinWidth = 0,
        };
        Register(element, box, () => box.IsChecked == true ? valueOn : valueOff);
        return box;
    }

    private StackPanel ChoiceInput(JsonObject element)
    {
        var panel = LabeledPanel(element);
        var choices = (element["choices"] as JsonArray ?? [])
            .OfType<JsonObject>()
            .Select(c => (Title: Str(c, "title"), Value: Str(c, "value")))
            .ToList();
        var selected = new HashSet<string>(
            Str(element, "value").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            StringComparer.Ordinal);

        if (Bool(element, "isMultiSelect"))
        {
            var boxes = new List<(CheckBox Box, string Value)>();
            foreach (var (title, value) in choices)
            {
                var box = new CheckBox { Content = title, IsChecked = selected.Contains(value), MinWidth = 0 };
                boxes.Add((box, value));
                panel.Children.Add(box);
            }

            Register(element, boxes.Count > 0 ? boxes[0].Box : null, () => string.Join(",", boxes.Where(b => b.Box.IsChecked == true).Select(b => b.Value)));
            return panel;
        }

        if (Str(element, "style") is "expanded")
        {
            var group = "g" + Guid.NewGuid().ToString("N");
            var radios = new List<(RadioButton Radio, string Value)>();
            foreach (var (title, value) in choices)
            {
                var radio = new RadioButton { Content = title, GroupName = group, IsChecked = selected.Contains(value), MinWidth = 0 };
                radios.Add((radio, value));
                panel.Children.Add(radio);
            }

            Register(element, radios.Count > 0 ? radios[0].Radio : null, () => radios.FirstOrDefault(r => r.Radio.IsChecked == true).Value ?? string.Empty);
            return panel;
        }

        var combo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, PlaceholderText = Str(element, "placeholder") };
        foreach (var (title, _) in choices)
        {
            combo.Items.Add(title);
        }

        combo.SelectedIndex = choices.FindIndex(c => selected.Contains(c.Value));
        Register(element, combo, () => combo.SelectedIndex >= 0 && combo.SelectedIndex < choices.Count ? choices[combo.SelectedIndex].Value : string.Empty);
        panel.Children.Add(combo);
        return panel;
    }

    private static StackPanel LabeledPanel(JsonObject element)
    {
        var panel = new StackPanel { Spacing = 4 };
        var label = Str(element, "label");
        var title = Str(element, "title");
        if (title.Length > 0 && !string.Equals(title, label, StringComparison.Ordinal))
        {
            panel.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.WrapWholeWords });
        }

        if (label.Length > 0)
        {
            panel.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.WrapWholeWords });
        }

        return panel;
    }

    private Grid ActionBar(JsonArray actions)
    {
        // CmdPal's host config: horizontal actions, stretched, 8px apart.
        var bar = new Grid { ColumnSpacing = 8 };
        foreach (var node in actions)
        {
            if (node is not JsonObject action)
            {
                continue;
            }

            var type = Str(action, "type");
            var button = new Button
            {
                Content = Str(action, "title", type is "Action.Submit" or "Action.Execute" ? "Submit" : "Open"),
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            switch (type)
            {
                case "Action.Submit":
                case "Action.Execute":
                    var data = action["data"]?.ToJsonString() ?? "{}";
                    _firstSubmitData ??= data;
                    button.Click += (_, _) => _submit(CollectInputs(), data);
                    break;
                case "Action.OpenUrl":
                    var url = Str(action, "url");
                    button.Click += (_, _) =>
                    {
                        if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
                        {
                            Markdown.OpenUrl(uri);
                        }
                    };
                    break;
                default:
                    continue;
            }

            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(button, bar.Children.Count);
            bar.Children.Add(button);
        }

        return bar;
    }

    private void Register(JsonObject element, Control? control, Func<string> getter)
    {
        var id = Str(element, "id");
        if (id.Length > 0)
        {
            _inputs[id] = getter;
        }

        _firstInput ??= control;
    }

    private string CollectInputs()
    {
        var obj = new JsonObject();
        foreach (var (id, getter) in _inputs)
        {
            obj[id] = getter();
        }

        return obj.ToJsonString();
    }

    private static Brush? ThemeBrush(string key)
        => Application.Current.Resources.TryGetValue(key, out var value) ? value as Brush : null;

    private static string Str(JsonObject obj, string key, string fallback = "")
    {
        if (obj.TryGetPropertyValue(key, out var node) && node is not null)
        {
            var text = AdaptiveCardTemplate.Stringify(node);
            return text.Length > 0 ? text : fallback;
        }

        return fallback;
    }

    private static bool Bool(JsonObject obj, string key)
    {
        if (!obj.TryGetPropertyValue(key, out var node) || node is not JsonValue value)
        {
            return false;
        }

        if (value.TryGetValue<bool>(out var b))
        {
            return b;
        }

        return value.TryGetValue<string>(out var s) && string.Equals(s, "true", StringComparison.OrdinalIgnoreCase);
    }
}
