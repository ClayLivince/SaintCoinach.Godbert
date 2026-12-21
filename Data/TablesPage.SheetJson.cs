using System.Text.Encodings.Web;
using System.Text.Json;
using Godbert.Desktop;

namespace Godbert.Data;

sealed partial class TablesPage
{
    async Task RowJson(Sheet model, RowKey key, bool view)
    {
        var token = Lifetime.Token;
        var json = await Task.Run(() => model.Json(key, token), token);
        token.ThrowIfCancellationRequested();
        if (!view)
        {
            OwnerWindow.Copy(json);
            return;
        }
        using var doc = JsonDocument.Parse(json);
        var dialog = new Window
        {
            Title = string.Format(UiText.Data_JsonTitle, model.Name, key),
            Width = 820,
            Height = 680,
            MinHeight = 300,
            MinWidth = 380,
            Background = CanvasBg,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        var content = JsonTree(doc.RootElement);
        dialog.Content = CreateCard(
            GridWithRows(
                "Auto,*",
                HorizontalStack(
                    CreateButton(UiText.Data_CopyJSON, () => OwnerWindow.Copy(json)),
                    CreateButton(UiText.Common_Close, dialog.Close)
                ),
                new ScrollViewer
                {
                    Content = content,
                    HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                }
            )
        );
        await dialog.ShowDialog(OwnerWindow);
    }

    static readonly JsonSerializerOptions KeyOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    internal static Control JsonTree(JsonElement node, string? name = null, int depth = 0, bool comma = false)
    {
        TextBlock Text(string value, string color)
        {
            var t = CreateLabel(value, 14, ColorOf(color));
            t.FontFamily = new FontFamily("Consolas, monospace");
            t.TextTrimming = TextTrimming.None;
            return t;
        }
        var line = new StackPanel { Orientation = Orientation.Horizontal, MinHeight = 24 };
        void AddJsonKey()
        {
            if (name != null)
                line.Children.Add(Text(JsonSerializer.Serialize(name, KeyOptions) + ": ", "#93C5FD"));
        }
        var tail = comma ? "," : "";
        bool array = node.ValueKind == JsonValueKind.Array;
        if (!array && node.ValueKind != JsonValueKind.Object)
        {
            line.Margin = new(25, 0, 0, 0);
            AddJsonKey();
            line.Children.Add(
                Text(
                    node.GetRawText(),
                    node.ValueKind switch
                    {
                        JsonValueKind.String => "#86E0C2",
                        JsonValueKind.Number => "#FBC783",
                        _ => "#CE9AF7",
                    }
                )
            );
            if (comma)
                line.Children.Add(Text(",", "#93A5B8"));
            return line;
        }
        var children = new StackPanel { Margin = new(20, 0, 0, 0) };
        var marker = Text("", "#B8C7D7");
        var close = Text((array ? "]" : "}") + tail, "#B8C7D7");
        close.Margin = new(25, 0, 0, 0);
        bool expanded = depth < 2,
            filled = false;
        var toggle = new Button();
        toggle.Click += (_, _) =>
        {
            expanded = !expanded;
            Update();
        };
        toggle.Padding = new(3, 0);
        toggle.Width = 25;
        toggle.Height = 23;
        toggle.Background = Brushes.Transparent;
        line.Children.Add(toggle);
        AddJsonKey();
        line.Children.Add(marker);
        void Update()
        {
            toggle.Content = expanded ? "▾" : "▸";
            children.IsVisible = close.IsVisible = expanded;
            marker.Text = expanded ? (array ? "[" : "{") : (array ? "[ … ]" : "{ … }") + tail;
            if (filled || !expanded)
                return;
            filled = true;
            var entries = array
                ? node.EnumerateArray().Select(e => ((string?)null, e)).ToArray()
                : node.EnumerateObject().Select(p => ((string?)p.Name, p.Value)).ToArray();
            for (int i = 0; i < entries.Length; i++)
                children.Children.Add(
                    JsonTree(entries[i].Item2, entries[i].Item1, depth + 1, i + 1 < entries.Length)
                );
        }
        Update();
        return new StackPanel { Children = { line, children, close } };
    }

    async Task SaveJson(Sheet model, RowKey? key = null)
    {
        if (
            await OwnerWindow.ChooseSavePath(model.Name + (key == null ? "" : "-" + key) + ".json")
            is not string file
        )
            return;
        var ct = BeginOperation(UiText.Data_ExportingJSON);
        await Task.Run(() => model.ExportJson(file, key, ct), ct);
        OwnerWindow.SetStatus(string.Format(UiText.Common_FileSaved, file));
    }

    async Task SaveCsv(Sheet model)
    {
        if (await OwnerWindow.ChooseSavePath(model.Name + ".csv") is not string file)
            return;
        var ct = BeginOperation(UiText.Data_ExportingCSV);
        bool physical = rawMode;
        await Task.Run(() => model.Export(file, model.Keys, model.Fields, physical, ct), ct);
        OwnerWindow.SetStatus(string.Format(UiText.Common_FileSaved, file));
    }

    async Task ShowQuestCutscenes(int questId)
    {
        var token = Lifetime.Token;
        var index = await ClientSession.QuestCutscenes(token);
        token.ThrowIfCancellationRequested();
        var entries = new StackPanel { Spacing = 6 };
        var dialog = new Window
        {
            Title = $"{UiText.Data_QuestCutscenes}  #{questId}",
            Width = 760,
            Height = 400,
            Background = CanvasBg,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        foreach (var link in index.ByQuest[questId])
        {
            string suffix = link.Replayable ? "   ·   " + UiText.Data_Replayable : "";
            entries.Children.Add(
                CreateButton(
                    $"#{link.CutsceneId}   {link.Path}{suffix}",
                    () =>
                    {
                        dialog.Close();
                        OwnerWindow.Navigate(PageId.Studio, link.Path);
                    }
                )
            );
        }
        if (entries.Children.Count == 0)
            entries.Children.Add(CreateLabel(UiText.Data_NoQuestCutscenes));
        if (index.SkippedRows > 0)
            entries.Children.Add(
                CreateLabel(string.Format(UiText.Cutscene_LookupPartial, index.SkippedRows))
            );
        dialog.Content = CreateCard(
            new ScrollViewer
            {
                Content = entries,
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            }
        );
        await dialog.ShowDialog(OwnerWindow);
    }

    ContextMenu RowMenu(Sheet model, RowKey key)
    {
        MenuItem Item(string text, Func<Task> action)
        {
            var option = new MenuItem { Header = text };
            option.Click += (_, _) => RunOperation(action);
            return option;
        }
        var items = new List<Control>
        {
            Item(UiText.Data_ViewAsJSON, () => RowJson(model, key, true)),
            Item(UiText.Data_CopyRowAsJSON, () => RowJson(model, key, false)),
            Item(UiText.Data_SaveRowAsJSON, () => SaveJson(model, key)),
            new Separator(),
            Item(UiText.Data_ExportAllJSON, () => SaveJson(model)),
            Item(UiText.Data_ExportAllCSV, () => SaveCsv(model)),
        };
        if (model.Name == nameof(Xiv.Quest))
            items.Insert(0, Item(UiText.Data_QuestCutscenes, () => ShowQuestCutscenes(key.Row)));
        return new ContextMenu { ItemsSource = items };
    }
}
