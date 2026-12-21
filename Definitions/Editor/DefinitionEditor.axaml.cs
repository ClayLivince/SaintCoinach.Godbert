using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Godbert.Controls;
using SaintCoinach.Schema.Editing;
using SaintCoinach.Schema.GameData;
using SaintCoinach.Schema.Model;

namespace Godbert.Definitions.Editor;

public sealed partial class DefinitionEditor : UserControl
{
    private MainViewModel? _vm;

    private Window HostWindow => (Window)TopLevel.GetTopLevel(this)!;

    private async Task ShowReferences(SheetViewModel sheet, IReadOnlyList<int>? columns)
    {
        var rows = sheet.Rows.Where(r => columns == null || columns.Contains(r.Index));
        var entries = rows.SelectMany(r =>
            r.References.Select(x => $"#{r.Index} {r.Name} · {x.Label}\n{x.Value}")
        );
        if (columns == null)
            entries = entries.Concat(sheet.Unresolved.Select(x => x.Label + "\n" + x.Value));
        var text = string.Join("\n\n", entries);
        var box = new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            Height = 450,
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            Text =
                text.Length > 0 ? text : "No indexed calls here. Check the sheet for unresolved expressions.",
        };
        await Dialogs.Frame($"Code references · {sheet.Title}", box, 770).ShowDialog(HostWindow);
    }

    private async void SheetReferences(object? sender, RoutedEventArgs args)
    {
        if (_vm?.Sheet is { } sheet)
            await ShowReferences(sheet, null);
    }

    public DefinitionEditor()
    {
        InitializeComponent();
        Glyph.Set(SheetFiltersButton, "\uF0B0", UiText.Definitions_EditorFilterSheets);
        Glyph.Set(UndoButton, "\uF0E2", $"{UiText.Definitions_EditorUndo} (Ctrl+Z)");
        Glyph.Set(RedoButton, "\uF01E", $"{UiText.Definitions_EditorRedo} (Ctrl+Y / Ctrl+Shift+Z)");
        Glyph.Set(SaveSheetButton, "\uF0C7", $"{UiText.Definitions_EditorSaveSheet} (Ctrl+S)");
        // Two stacked disks distinguish saving the workspace from saving the current sheet.
        var saveAllIcon = new PathIcon
        {
            Width = 18,
            Height = 18,
            Data = Geometry.Parse(
                "M5 1 H17 L21 5 V17 H5 Z M8 3 V7 H16 V3 Z M9 11 V15 H17 V11 Z M1 5 H3 V19 H17 V21 H1 Z"
            ),
        };

        Glyph.Set(SaveAllButton, saveAllIcon, $"{UiText.Definitions_EditorSaveAll} (Ctrl+Shift+S)");
        GoToRowBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && uint.TryParse(GoToRowBox.Text?.Trim(), out var id))
            {
                DataView.GoToRowId(id);
                DataView.Focus();
                e.Handled = true;
            }
        };
        // Enter in the name / converter boxes applies them.
        NameBox.KeyDown += (_, e) => OnEnter(e, () => _vm?.ApplyNameCommand.Execute(null));
        ChooseConverterButton.Click += async (_, _) => await ChooseConverter();
        ColumnsGrid.SelectionChanged += (_, _) =>
        {
            if (_vm?.Sheet is { } sheet)
                sheet.SelectedRows = ColumnsGrid.SelectedItems.OfType<ColumnRowViewModel>().ToList();
        };

        // context menu, built when it opens (its items depend on the selection)
        var menu = new ContextMenu();
        menu.Opening += (_, e) =>
        {
            var items = BuildMenu();
            menu.ItemsSource = items;
            if (items.Count == 0)
                e.Cancel = true;
        };
        ColumnsGrid.ContextMenu = menu;

        // dragging rows, right-click selection, folding
        ColumnsGrid.AddHandler(PointerPressedEvent, OnGridPointerPressed, RoutingStrategies.Tunnel);
        ColumnsGrid.AddHandler(PointerMovedEvent, OnGridPointerMoved, RoutingStrategies.Tunnel);
        ColumnsGrid.AddHandler(PointerReleasedEvent, OnGridPointerReleased, RoutingStrategies.Tunnel);
        ColumnsGrid.DoubleTapped += async (_, e) =>
        {
            if (RowAt(e.Source) is not { } row)
                return;
            if (
                (e.Source as Visual)?.GetSelfAndVisualAncestors().OfType<Border>().Any(b => b.Tag is "markup")
                == true
            )
            {
                e.Handled = true;
                await EditMarkup(row);
            }
            else if (
                !row.IsHeader
                && (e.Source as Visual)
                    ?.GetSelfAndVisualAncestors()
                    .OfType<Border>()
                    .Any(b => b.Tag is "legacy") == true
            )
            {
                e.Handled = true;
                await EditLegacy(row.Index);
            }
            else if (
                (e.Source as Visual)?.FindAncestorOfType<Border>(includeSelf: true) is { Tag: NameCellTag }
            )
                BeginRename(row);
            else if (row.IsHeader && _vm?.Sheet is { } sheet)
                ToggleRow(sheet, row);
        };

        DataView.ColumnDragged += (from, to) => _vm?.MoveColumnsTo([from], to);
        DataView.HeaderRenameText = column =>
            _vm?.Sheet is { } sheet && column < sheet.Rows.Count ? _vm.RenameText(sheet.Rows[column]) : null;
        DataView.HeaderRenamed += (column, name) =>
        {
            if (_vm?.Sheet is { } sheet && column < sheet.Rows.Count)
                _vm.RenameRow(sheet.Rows[column], name);
        };

        KeyDown += async (_, e) =>
        {
            if (e.KeyModifiers != KeyModifiers.Control)
                return;
            if (e.Key == Key.G)
            {
                e.Handled = true;
                await NewObject();
            }
            else if (e.Key == Key.R)
            {
                e.Handled = true;
                await NewArray();
            }
        };
    }

    private static void OnEnter(KeyEventArgs e, Action action)
    {
        if (e.Key != Key.Enter)
            return;
        action();
        e.Handled = true;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm != null)
        {
            _vm.FinishInlineEdit -= FinishInlineEdit;
            _vm.PropertyChanged -= OnViewModelPropertyChanged;
            _vm.SelectionMoved -= OnSelectionMoved;
        }
        _vm = DataContext as MainViewModel;
        if (_vm != null)
        {
            _vm.FinishInlineEdit += FinishInlineEdit;
            _vm.PropertyChanged += OnViewModelPropertyChanged;
            _vm.SelectionMoved += OnSelectionMoved;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.Sheet))
        {
            BuildColumns(_vm?.Sheet);
            if (_vm?.Sheet is { } sheet)
                sheet.PropertyChanged += (_, pe) =>
                {
                    // keep the selected definition row visible when the data view picks a column
                    if (
                        pe.PropertyName == nameof(SheetViewModel.SelectedRow)
                        && sheet.SelectedRow != null
                        && sheet.DisplayRows.Contains(sheet.SelectedRow)
                    )
                        ColumnsGrid.ScrollIntoView(sheet.SelectedRow, null);
                };
        }
    }

    /// <summary>After "Move up/down" the selection follows the fields, so the key can be pressed again.</summary>
    private void OnSelectionMoved(int delta)
    {
        if (_vm?.Sheet is not { } sheet)
            return;
        var target = ColumnsGrid
            .SelectedItems.OfType<ColumnRowViewModel>()
            .Where(r => !r.IsHeader)
            .Select(r => r.Index + delta)
            .Where(i => i >= 0 && i < sheet.Rows.Count)
            .Select(i => sheet.Rows[i])
            .ToList();
        SelectRows(target);
    }

    private void SelectRows(IReadOnlyList<ColumnRowViewModel> rows)
    {
        if (_vm?.Sheet is not { } sheet)
            return;
        var visible = rows.Where(sheet.DisplayRows.Contains).ToList();
        if (visible.Count == 0)
            return;
        ColumnsGrid.SelectedItem = visible[0];
        foreach (var row in visible.Skip(1))
            ColumnsGrid.SelectedItems.Add(row);
        ColumnsGrid.ScrollIntoView(visible[0], null);
    }

    private bool _askingToClose;

    public async Task<bool> ConfirmLeaveAsync()
    {
        if (_vm == null)
            return true;
        if (_askingToClose || _vm.IsBusy || _vm.MigrateCommand.IsRunning)
            return false;
        var valid = _vm.FinishNames();
        if (valid && !_vm.HasUnsavedChanges)
            return true;
        _askingToClose = true;
        try
        {
            var panel = new StackPanel { Spacing = 10 };
            var dialog = Dialogs.Frame("Unsaved changes", panel);
            panel.Children.Add(
                Dialogs.Label(
                    valid
                        ? "Save changes to all sheets, including name reviews, before closing?"
                        : _vm.EditError + "\nCancel to correct the name, or discard all unsaved changes."
                )
            );
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            panel.Children.Add(buttons);
            foreach (
                var option in valid
                    ? new[] { "Save all", "Discard", "Cancel" }
                    : new[] { "Discard", "Cancel" }
            )
            {
                var button = new Button
                {
                    Content = option,
                    IsDefault = option == "Save all",
                    IsCancel = option == "Cancel",
                };
                button.Click += (_, _) => dialog.Close(option);
                buttons.Children.Add(button);
            }
            var choice = await dialog.ShowDialog<string?>(HostWindow);
            if (choice == "Save all")
            {
                _vm.SaveAllCommand.Execute(null);
                return !_vm.HasUnsavedChanges;
            }
            return choice == "Discard";
        }
        finally
        {
            _askingToClose = false;
        }
    }

    // ---------- grid columns ----------

    /// <summary>
    /// The grid's columns depend on the sheet (which alias sources it has), so they are built here
    /// rather than in XAML.
    /// </summary>
    private void BuildColumns(SheetViewModel? sheet)
    {
        var grid = ColumnsGrid;
        grid.Columns.Clear();
        if (sheet == null)
            return;

        grid.Columns.Add(ColCell());
        grid.Columns.Add(Text("Offset", nameof(ColumnRowViewModel.Offset)));
        grid.Columns.Add(Text("Type", nameof(ColumnRowViewModel.Type)));
        grid.Columns.Add(NameCell(sheet));
        grid.Columns.Add(ConverterCell());
        if (sheet.Analysis.Version?.LegacyConverters.Count > 0)
            grid.Columns.Add(Text("Old SC (by index)", nameof(ColumnRowViewModel.LegacyRule), 250));
        grid.Columns.Add(
            new DataGridTemplateColumn
            {
                Header = "Markup",
                MinWidth = 95,
                MaxWidth = 230,
                CellTemplate = new FuncDataTemplate<ColumnRowViewModel>(
                    (_, _) =>
                        new Border
                        {
                            Tag = "markup",
                            Background = Brushes.Transparent,
                            Padding = new Thickness(5, 0),
                            Child = new TextBlock
                            {
                                VerticalAlignment = VerticalAlignment.Center,
                                MaxLines = 1,
                                TextTrimming = TextTrimming.CharacterEllipsis,
                                [!TextBlock.TextProperty] = new Binding(nameof(ColumnRowViewModel.Markup)),
                            },
                        }
                ),
            }
        );
        grid.Columns.Add(
            new DataGridTemplateColumn
            {
                Header = "References",
                CellTemplate = new FuncDataTemplate<ColumnRowViewModel>(
                    (_, _) =>
                    {
                        var button = new Button
                        {
                            Padding = new Thickness(4, 0),
                            MinHeight = 0,
                            [!ContentControl.ContentProperty] = new Binding(
                                nameof(ColumnRowViewModel.ReferenceBadge)
                            ),
                        };
                        button.Click += async (_, _) =>
                        {
                            if (button.DataContext is ColumnRowViewModel row)
                                await ShowReferences(sheet, row.Columns);
                        };
                        return button;
                    }
                ),
            }
        );
        for (var i = 0; i < sheet.AliasSources.Count; i++)
            grid.Columns.Add(
                Colored(
                    sheet.AliasSources[i],
                    $"AliasShown[{i}]",
                    $"AliasShownKinds[{i}]",
                    DifferenceBrushConverter.Instance
                )
            );
        grid.Columns.Add(Text("EXDSchema path", nameof(ColumnRowViewModel.ExdExport)));
        grid.Columns.Add(Text("YAML key", nameof(ColumnRowViewModel.YamlName)));
        grid.Columns.Add(Text("Legacy export", nameof(ColumnRowViewModel.LegacyExport)));
        grid.Columns.Add(Text(sheet.SampleHeader, nameof(ColumnRowViewModel.Sample), maxWidth: 260));
        grid.Columns.Add(Text("Issues", nameof(ColumnRowViewModel.IssueText)));
    }

    /// <summary>
    /// Fixed width so a long converter never pushes the other columns away: a plain link shows its
    /// sheet (cut short, full text in the tooltip); every other converter is a button that opens the
    /// converter dialog. Double-click anywhere in the cell opens the dialog too.
    /// </summary>
    private DataGridColumn ConverterCell() =>
        new DataGridTemplateColumn
        {
            Header = "Converter",
            Width = new DataGridLength(150),
            CellTemplate = new FuncDataTemplate<ColumnRowViewModel>(
                (_, _) =>
                {
                    var button = new Button
                    {
                        Padding = new Thickness(6, 0),
                        MinHeight = 0,
                        MaxWidth = 144,
                        HorizontalAlignment = HorizontalAlignment.Left,
                        VerticalAlignment = VerticalAlignment.Center,
                        Content = new TextBlock
                        {
                            TextTrimming = TextTrimming.CharacterEllipsis,
                            [!TextBlock.TextProperty] = new Binding(
                                nameof(ColumnRowViewModel.ConverterButton)
                            ),
                        },
                        [!Visual.IsVisibleProperty] = new Binding(
                            nameof(ColumnRowViewModel.HasConverterButton)
                        ),
                        [!ToolTip.TipProperty] = new Binding(nameof(ColumnRowViewModel.ConverterDescription)),
                    };
                    button.Click += async (s, _) =>
                    {
                        if ((s as Control)?.DataContext is ColumnRowViewModel row)
                            await ChooseConverterFor(row);
                    };
                    var cell = new Border
                    {
                        Background = Brushes.Transparent,
                        Padding = new Thickness(4, 0),
                        Child = new Panel
                        {
                            Children =
                            {
                                new TextBlock
                                {
                                    VerticalAlignment = VerticalAlignment.Center,
                                    TextTrimming = TextTrimming.CharacterEllipsis,
                                    [!TextBlock.TextProperty] = new Binding(
                                        nameof(ColumnRowViewModel.Converter)
                                    ),
                                    [!Visual.IsVisibleProperty] = new Binding(
                                        nameof(ColumnRowViewModel.IsLinkConverter)
                                    ),
                                    [!ToolTip.TipProperty] = new Binding(
                                        nameof(ColumnRowViewModel.ConverterDescription)
                                    ),
                                },
                                button,
                            },
                        },
                    };
                    cell.DoubleTapped += async (s, e) =>
                    {
                        if ((s as Control)?.DataContext is ColumnRowViewModel { IsHeader: false } row)
                        {
                            e.Handled = true;
                            await ChooseConverterFor(row);
                        }
                    };
                    return cell;
                }
            ),
        };

    private async Task ChooseConverterFor(ColumnRowViewModel row)
    {
        // the dialog works on the selection; make sure it is this row (or a selection that has it)
        if (!ColumnsGrid.SelectedItems.Contains(row))
            ColumnsGrid.SelectedItem = row;
        await ChooseConverter();
    }

    private static readonly IValueConverter DropBorder = new FuncValueConverter<bool, Thickness>(drop =>
        drop ? new Thickness(0, 3, 0, 0) : new Thickness(0)
    );

    private static readonly IBrush DropBrush = new SolidColorBrush(Color.FromRgb(0xFB, 0x8C, 0x00));
    private static readonly IBrush HeaderBrush = new SolidColorBrush(Color.FromArgb(0x30, 0x90, 0xA4, 0xAE));

    private static readonly IValueConverter HeaderBackground = new FuncValueConverter<bool, IBrush?>(h =>
        h ? HeaderBrush : null
    );

    private static readonly IValueConverter Not = new FuncValueConverter<bool, bool>(b => !b);

    private static readonly IValueConverter HeaderWeight = new FuncValueConverter<bool, FontWeight>(h =>
        h ? FontWeight.Bold : FontWeight.SemiBold
    );

    /// <summary>Column number; an orange line on top marks where dragged rows will land.</summary>
    private static DataGridColumn ColCell() =>
        new DataGridTemplateColumn
        {
            Header = "Col",
            CellTemplate = new FuncDataTemplate<ColumnRowViewModel>(
                (_, _) =>
                    new Border
                    {
                        BorderBrush = DropBrush,
                        Padding = new Thickness(6, 0),
                        [!Border.BorderThicknessProperty] = new Binding(
                            nameof(ColumnRowViewModel.IsDropTarget)
                        )
                        {
                            Converter = DropBorder,
                        },
                        [!Border.BackgroundProperty] = new Binding(nameof(ColumnRowViewModel.IsHeader))
                        {
                            Converter = HeaderBackground,
                        },
                        Child = new TextBlock
                        {
                            VerticalAlignment = VerticalAlignment.Center,
                            [!TextBlock.TextProperty] = new Binding(nameof(ColumnRowViewModel.ColText)),
                        },
                    }
            ),
        };

    private const string NameCellTag = "name";
    private const string GlyphTag = "glyph";

    /// <summary>Folds or unfolds a header row; the view stays where it was, with that row in sight.</summary>
    private void ToggleRow(SheetViewModel sheet, ColumnRowViewModel row)
    {
        sheet.Toggle(row);
        Avalonia.Threading.Dispatcher.UIThread.Post(
            () => ColumnsGrid.ScrollIntoView(row, null),
            Avalonia.Threading.DispatcherPriority.Background
        );
    }

    private void FinishInlineEdit()
    {
        DataView.EndHeaderEdit(true);
        if (_vm?.Sheet?.DisplayRows.FirstOrDefault(r => r.IsEditingName) is { } row)
            EndRename(row, true);
    }

    private void BeginRename(ColumnRowViewModel row)
    {
        if (_vm?.RenameText(row) is not { } text)
            return;
        row.EditText = text;
        row.IsEditingName = true;
    }

    private void EndRename(ColumnRowViewModel row, bool commit)
    {
        if (!row.IsEditingName)
            return;
        var text =
            ColumnsGrid
                .GetVisualDescendants()
                .OfType<TextBox>()
                .FirstOrDefault(box => box.DataContext == row && box.IsVisible)
                ?.Text
            ?? row.EditText;
        row.IsEditingName = false;
        if (commit)
            _vm?.RenameRow(row, text);
        ColumnsGrid.Focus();
    }

    /// <summary>Name, indented by depth; header rows have a fold arrow and a tinted background. Double-click edits it in place.</summary>
    private DataGridColumn NameCell(SheetViewModel sheet) =>
        new DataGridTemplateColumn
        {
            Header = "Name",
            CellTemplate = new FuncDataTemplate<ColumnRowViewModel>(
                (_, _) =>
                {
                    // the whole box takes the click (a background makes it hit-testable, not just the glyph);
                    // the click itself is handled in OnGridPointerPressed, before the grid selects or drags
                    var glyph = new Border
                    {
                        Width = 22,
                        Tag = GlyphTag,
                        Background = Brushes.Transparent,
                        Cursor = new Cursor(StandardCursorType.Hand),
                        Child = new TextBlock
                        {
                            VerticalAlignment = VerticalAlignment.Center,
                            [!TextBlock.TextProperty] = new Binding(nameof(ColumnRowViewModel.Glyph)),
                        },
                    };
                    var editor = new TextBox
                    {
                        MinWidth = 140,
                        Padding = new Thickness(4, 0),
                        VerticalContentAlignment = VerticalAlignment.Center,
                        [!TextBox.TextProperty] = new Binding(nameof(ColumnRowViewModel.EditText))
                        {
                            Mode = BindingMode.TwoWay,
                        },
                        [!Visual.IsVisibleProperty] = new Binding(nameof(ColumnRowViewModel.IsEditingName)),
                    };
                    editor.PropertyChanged += (s, e) =>
                    {
                        if (e.Property == Visual.IsVisibleProperty && e.NewValue is true && s is TextBox box)
                            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                            {
                                box.Focus();
                                box.SelectAll();
                            });
                    };
                    editor.KeyDown += (s, e) =>
                    {
                        if ((s as Control)?.DataContext is not ColumnRowViewModel row)
                            return;
                        if (e.Key is Key.Enter or Key.Escape)
                        {
                            EndRename(row, e.Key == Key.Enter);
                            e.Handled = true;
                        }
                    };
                    editor.LostFocus += (s, _) =>
                    {
                        if ((s as Control)?.DataContext is ColumnRowViewModel row)
                            EndRename(row, commit: true);
                    };
                    return new Border
                    {
                        Tag = NameCellTag,
                        Padding = new Thickness(4, 0),
                        [!Border.BackgroundProperty] = new Binding(nameof(ColumnRowViewModel.HasIssues))
                        {
                            Converter = IssueBrushConverter.Instance,
                        },
                        Child = new StackPanel
                        {
                            Orientation = Orientation.Horizontal,
                            [!StackPanel.MarginProperty] = new Binding(nameof(ColumnRowViewModel.Indent)),
                            Children =
                            {
                                glyph,
                                new TextBlock
                                {
                                    VerticalAlignment = VerticalAlignment.Center,
                                    [!TextBlock.FontWeightProperty] = new Binding(
                                        nameof(ColumnRowViewModel.IsHeader)
                                    )
                                    {
                                        Converter = HeaderWeight,
                                    },
                                    [!TextBlock.TextProperty] = new Binding(
                                        nameof(ColumnRowViewModel.ShownName)
                                    ),
                                    [!Visual.IsVisibleProperty] = new Binding(
                                        nameof(ColumnRowViewModel.IsEditingName)
                                    )
                                    {
                                        Converter = Not,
                                    },
                                },
                                editor,
                            },
                        },
                    };
                }
            ),
        };

    private static DataGridColumn Text(
        string header,
        string path,
        double maxWidth = double.PositiveInfinity
    ) =>
        new DataGridTextColumn
        {
            Header = header,
            Binding = new Binding(path),
            MaxWidth = maxWidth,
        };

    /// <summary>A text cell whose background comes from another property through a converter.</summary>
    private static DataGridColumn Colored(
        string header,
        string textPath,
        string brushPath,
        IValueConverter converter,
        bool bold = false
    ) =>
        new DataGridTemplateColumn
        {
            Header = header,
            CellTemplate = new FuncDataTemplate<ColumnRowViewModel>(
                (_, _) =>
                    new Border
                    {
                        Padding = new Thickness(6, 0),
                        Tag = header,
                        [!Border.BackgroundProperty] = new Binding(brushPath) { Converter = converter },
                        Child = new TextBlock
                        {
                            VerticalAlignment = VerticalAlignment.Center,
                            FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal,
                            [!TextBlock.TextProperty] = new Binding(textPath),
                        },
                    }
            ),
        };

    private async Task EditMarkup(ColumnRowViewModel row)
    {
        if (_vm?.Sheet is not { } sheet)
            return;
        var group = row.IsHeader ? row.GroupPath : null;
        var column = row.Field?.Column ?? row.Index;
        var box = new TextBox
        {
            Text = row.Markup,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Height = 145,
        };
        var panel = new StackPanel { Spacing = 8 };
        var w = Dialogs.Frame($"Markup · {sheet.Title} · {group ?? row.Field?.Name ?? $"#{column}"}", panel);
        panel.Children.Add(
            Dialogs.Label(
                "Saved in V2 only. Applies to all instances of this member or object. Leave blank to clear."
            )
        );
        panel.Children.Add(box);
        panel.Children.Add(Dialogs.Buttons(w, () => true, out _));
        w.Opened += (_, _) => box.Focus();
        if (await w.ShowDialog<bool>(HostWindow) && _vm.Sheet == sheet && box.Text != row.Markup)
            _vm.SetMarkup(column, group, box.Text ?? "");
    }

    private async Task EditLegacy(int column)
    {
        if (_vm?.Sheet is not { } sheet)
            return;
        var old = sheet.Analysis.Aliases["legacy"][column]?.Name ?? "";
        var name = await Dialogs.AskName(
            HostWindow,
            $"Legacy · {sheet.Title} #{column}",
            "Legacy name (leave empty to clear this column without shifting others)",
            old,
            allowEmpty: true
        );
        if (name != null && name != old && _vm.Sheet == sheet)
            _vm.SetLegacyNames([column], name);
    }

    // ---------- context menu ----------

    private List<ColumnRowViewModel> SelectedGridRows =>
        ColumnsGrid.SelectedItems.OfType<ColumnRowViewModel>().ToList();

    private List<object> BuildMenu()
    {
        var items = new List<object>();
        if (_vm?.Sheet is not { } sheet || _vm.SelectedColumns.Count == 0)
            return items;
        var vm = _vm;
        var rows = SelectedGridRows;
        var row = sheet.SelectedRow;
        var columns = vm.SelectedColumns;
        var version = vm.CurrentVersion;
        var fields =
            version == null
                ? []
                : columns
                    .Select(c => DefinitionEdits.FieldAt(version, c))
                    .OfType<FieldDefinition>()
                    .Distinct()
                    .ToList();
        var field =
            row?.Field
            ?? (row != null && version != null ? DefinitionEdits.FieldAt(version, row.Index) : null);
        var groupPath = row is { IsHeader: true, GroupPath: { } gp } ? gp : field?.Group;

        MenuItem Item(string header, Action action, string? gesture = null, bool enabled = true)
        {
            var m = new MenuItem { Header = header, IsEnabled = enabled };
            if (gesture != null)
                m.InputGesture = KeyGesture.Parse(gesture);
            m.Click += (_, _) => action();
            return m;
        }

        items.Add(Item("Code references…", async () => await ShowReferences(sheet, columns)));
        if (row != null && (row.Field != null || row.GroupPath != null))
            items.Add(Item("Edit markup…", async () => await EditMarkup(row)));
        var objectHeader = row is { IsHeader: true, GroupPath: not null };
        if (version != null && groupPath != null && version.FindGroup(groupPath) is { } group)
            items.Add(
                Item(
                    group.IsArray ? "Object array properties…" : "Object properties…",
                    async () => await EditProperties(version, groupPath, null, -1)
                )
            );
        if (
            !objectHeader
            && row != null
            && sheet.Formatter is { } formatter
            && vm.GuessWorkspace is { } workspace
        )
        {
            var selected = field ?? new FieldDefinition { Name = $"Column{row.Index}", Column = row.Index };
            items.Add(
                Item(
                    "GuessType…",
                    async () =>
                        await GuessDialog.Show(
                            HostWindow,
                            workspace,
                            vm.SelectedLanguage,
                            formatter,
                            vm.ProbeVersion(),
                            selected,
                            field == null ? null : text => vm.SetConverterText([row.Index], text)
                        )
                )
            );
        }
        if (!objectHeader && field != null)
        {
            for (var d = 0; d < field.Repeat.Count; d++)
            {
                if (field.Repeat[d].Var != null)
                    continue;
                var dimension = d;
                items.Add(
                    Item(
                        field.Repeat.Count == 1
                            ? "Array properties…"
                            : $"Array properties (dimension {d + 1})…",
                        async () => await EditProperties(version!, null, field, dimension)
                    )
                );
            }
        }
        if (!objectHeader)
            items.Add(Item("Edit…", () => vm.ShowEditPanel = true));
        items.Add(
            Item(
                "Rename…",
                async () =>
                {
                    if (row is { IsHeader: true, GroupPath: not null } && row.Type != "array")
                    {
                        if (
                            await Dialogs.AskName(
                                HostWindow,
                                "Rename object",
                                "Object name",
                                vm.EditGroupName
                            ) is
                            { } n
                        )
                            vm.RenameObject(n);
                    }
                    else if (
                        row != null
                        && await Dialogs.AskName(HostWindow, "Rename", "Field name", field?.Name ?? "")
                            is { } name
                    )
                        vm.RenameField(row.Index, name);
                },
                enabled: rows.Count == 1
            )
        );
        items.Add(Item("Converter / link…", async () => await ChooseConverter(), enabled: fields.Count > 0));
        items.Add(new Separator());
        items.Add(Item("New object…", async () => await NewObject(), "Ctrl+G"));
        items.Add(Item("New array…", async () => await NewArray(), "Ctrl+R"));
        items.Add(
            Item("Auto-detect arrays of objects in the selection", () => vm.AutoDetectCommand.Execute(null))
        );
        if (!objectHeader && field is { ElementCount: > 1 })
        {
            if (version != null)
            {
                var targets = DefinitionEdits
                    .ArrayTargets(version, field)
                    .Select(target =>
                    {
                        var dims = string.Join(
                            ", ",
                            target.Dimensions.Select(d =>
                                $"dim {d + 1} × {field.Repeat[d].Count} stride {field.Repeat[d].Stride}"
                            )
                        );
                        var label = target.Path.Replace('/', '.');
                        return Item(
                            $"{label} ({dims})",
                            async () =>
                            {
                                if (
                                    await Dialogs.AskName(
                                        HostWindow,
                                        "Map entire array",
                                        $"Member name in {label}",
                                        field.Name
                                    ) is
                                    { } n
                                )
                                    vm.MapArray(field.Column, target.Path, target.Dimensions, n);
                            }
                        );
                    })
                    .ToList();
                items.Add(
                    new MenuItem
                    {
                        Header = $"Map '{field.Name}' into existing object",
                        ItemsSource = targets,
                        IsEnabled = targets.Count > 0,
                    }
                );
                if (field.Group is { } source && version.FindGroup(source)?.IsArray == true)
                    items.Add(
                        Item(
                            $"Detach '{field.Name}' as parallel array…",
                            async () =>
                            {
                                if (
                                    await Dialogs.AskName(
                                        HostWindow,
                                        "Detach entire member",
                                        "Parallel array name",
                                        field.Name
                                    ) is
                                    { } n
                                )
                                    vm.DetachArray(field.Column, n);
                            }
                        )
                    );
            }
            items.Add(Item("Split array into single fields", () => vm.SplitRepeatCommand.Execute(null)));
            if (field is { Repeat.Count: 1 } && row is { IsHeader: false } && row.Index != field.Column)
                items.Add(
                    Item(
                        "Cut array before this element…",
                        async () =>
                        {
                            if (
                                await Dialogs.AskName(
                                    HostWindow,
                                    "Cut array",
                                    "Name of the second part",
                                    field.Name + "2"
                                ) is
                                { } n
                            )
                                vm.CutArrayHere(n);
                        }
                    )
                );
        }
        if (groupPath != null)
        {
            items.Add(
                Item(
                    $"Move out of '{groupPath.Replace('/', '.')}'",
                    () => vm.RemoveFromGroupCommand.Execute(null),
                    enabled: fields.Count > 0
                )
            );
            var label =
                version?.FindGroup(groupPath)?.IsArray == true
                    ? "Ungroup into parallel arrays"
                    : "Dissolve object";
            items.Add(Item($"{label} '{groupPath.Replace('/', '.')}'", () => vm.Dissolve(groupPath)));
        }
        items.Add(new Separator());
        items.Add(
            Item(
                "Insert empty row here",
                () => vm.InsertSlotCommand.Execute(null),
                "Ctrl+Insert",
                enabled: rows.Count == 1
            )
        );
        items.Add(
            Item(
                "Delete this row's definition",
                () => vm.DeleteSlotCommand.Execute(null),
                "Ctrl+Delete",
                enabled: rows.Count == 1
            )
        );
        items.Add(Item("Move up", () => vm.MoveUpCommand.Execute(null), "Alt+Up"));
        items.Add(Item("Move down", () => vm.MoveDownCommand.Execute(null), "Alt+Down"));
        items.Add(
            Item(
                "Delete field",
                () => vm.DeleteFieldCommand.Execute(null),
                enabled: !objectHeader && field != null && rows.Count == 1
            )
        );
        items.Add(
            Item(
                "Set as default column",
                () => vm.SetDefaultColumnCommand.Execute(null),
                enabled: row is { IsHeader: false, Name.Length: > 0 }
            )
        );
        if (sheet.AliasSources.Count > 0)
        {
            items.Add(new Separator());
            var leaves = rows.Where(r => !r.IsHeader).ToList();
            items.Add(
                Item(
                    "Mark as reviewed (the difference is fine)",
                    () => vm.MarkReviewed(columns),
                    enabled: leaves.Any(r => r.HasOpenDifference || r.HasUnknownMark)
                )
            );
            if (sheet.AliasSources.Contains("legacy"))
                items.Add(
                    Item(
                        "Mark legacy as unknown (revisit later)",
                        () => vm.MarkReviewed(columns, true, "legacy")
                    )
                );
            items.Add(
                Item(
                    "Clear reviewed / unknown marks",
                    () => vm.ClearReviewed(columns),
                    enabled: leaves.Any(r => r.HasReviewedMark)
                )
            );
            items.Add(Item("Mark every difference in this sheet as reviewed", () => vm.MarkReviewed(null)));
            foreach (var source in sheet.AliasSources)
            {
                var column = columns[0];
                var sub = new MenuItem { Header = $"{source} names" };
                var actions = new List<object>();
                actions.Add(Item($"Mark {source} as unknown", () => vm.MarkReviewed(columns, true, source)));
                actions.Add(
                    Item($"Mark {source} as reviewed", () => vm.MarkReviewed(columns, false, source))
                );
                if (source == "legacy")
                {
                    actions.Add(
                        Item(
                            "Insert multiple empty legacy rows…",
                            async () =>
                            {
                                var remaining = sheet.Rows.Count - column;
                                if (
                                    await Dialogs.AskName(
                                        HostWindow,
                                        "Insert legacy rows",
                                        $"How many blank rows at #{column}? (1–{remaining}) Names shift down. Names pushed beyond the last column are dropped.",
                                        Math.Min(remaining, Math.Max(2, columns.Count)).ToString()
                                    )
                                    is not { } input
                                )
                                    return;
                                if (int.TryParse(input, out var count) && count > 0 && count <= remaining)
                                    vm.ShiftAliasNames(source, column, count);
                                else
                                    vm.EditError = $"Enter a number between 1 and {remaining}.";
                            }
                        )
                    );
                    actions.Add(
                        Item("Set legacy from our Legacy export", () => vm.CopyToLegacy(columns, false))
                    );
                    actions.Add(
                        Item(
                            "Set legacy from EXDSchema names",
                            () => vm.CopyToLegacy(columns, true),
                            enabled: sheet.AliasSources.Contains("exdschema")
                        )
                    );
                    actions.Add(
                        Item(
                            "Edit legacy name…",
                            async () => await EditLegacy(column),
                            enabled: columns.Count == 1
                        )
                    );
                    actions.Add(
                        Item("Clear selected legacy names (no shift)", () => vm.SetLegacyNames(columns, null))
                    );
                }
                actions.AddRange(
                    new object[]
                    {
                        Item(
                            $"Insert an empty {source} row here (its names below move down)",
                            () => vm.ShiftAliasNames(source, column, +1)
                        ),
                        Item(
                            $"Remove the {source} name here (its names below move up)",
                            () => vm.ShiftAliasNames(source, column, -1)
                        ),
                        Item(
                            $"Use {source} names for the selection",
                            () =>
                            {
                                vm.SelectedAliasSource = source;
                                vm.UseAliasNameCommand.Execute(null);
                            }
                        ),
                    }
                );
                sub.ItemsSource = actions;
                items.Add(sub);
            }
        }
        return items;
    }

    // ---------- dialogs ----------

    private async Task EditProperties(
        SheetVersion version,
        string? path,
        FieldDefinition? field,
        int dimension
    )
    {
        if (_vm is not { } vm)
            return;
        var group = path == null ? null : version.FindGroup(path);
        var dim = field?.Repeat[dimension];
        var name = new TextBox { Text = group?.Name ?? field?.Name };
        var comment = new TextBox
        {
            Text = group?.Comment ?? field?.Comment,
            AcceptsReturn = true,
            Height = 75,
        };
        var panel = new StackPanel { Spacing = 5 };
        var window = Dialogs.Frame(group == null ? "Array properties" : "Object properties", panel);
        panel.Children.Add(Dialogs.Label("Name"));
        panel.Children.Add(name);
        var size = group?.Count ?? dim?.Count;
        var strides =
            group == null
                ? new[] { dim!.Stride }
                : version
                    .Fields.Where(f => DefinitionEdits.Under(f.Group, path!))
                    .SelectMany(f => f.Repeat.Where(r => r.Var == group.Var))
                    .Select(r => r.Stride)
                    .Distinct()
                    .ToArray();
        var count = new TextBox { Text = size?.ToString() };
        var stride = new TextBox
        {
            Text = strides.Length == 1 ? strides[0].ToString() : "",
            PlaceholderText = "Mixed (leave blank to keep each stride)",
        };
        if (size != null)
        {
            panel.Children.Add(Dialogs.Label("Element count"));
            panel.Children.Add(count);
            panel.Children.Add(Dialogs.Label("Column stride"));
            panel.Children.Add(stride);
            panel.Children.Add(
                Dialogs.Label(
                    "Changing count or stride remaps physical columns. Uncovered columns become unnamed.",
                    true
                )
            );
        }
        panel.Children.Add(Dialogs.Label("Comment"));
        panel.Children.Add(comment);
        var error = Dialogs.Label("");
        error.Foreground = Dialogs.Bad;
        panel.Children.Add(error);
        panel.Children.Add(
            Dialogs.Buttons(
                window,
                () =>
                {
                    int? n = null,
                        step = null;
                    if (size != null)
                    {
                        n = Dialogs.Int(count);
                        if (strides.Length == 1 || !string.IsNullOrWhiteSpace(stride.Text))
                            step = Dialogs.Int(stride, 0);
                    }
                    if (
                        vm.SetProperties(
                            path,
                            field?.Column ?? -1,
                            name.Text?.Trim() ?? "",
                            comment.Text,
                            n,
                            step,
                            dimension
                        )
                    )
                        return true;
                    error.Text = vm.EditError;
                    return false;
                },
                out _
            )
        );
        await window.ShowDialog<bool>(HostWindow);
    }

    private async Task NewObject()
    {
        if (_vm is not { CurrentLayout: { } layout } vm || vm.SelectedColumns.Count == 0)
            return;
        var columns = vm.SelectedColumns;
        var version = vm.ProbeVersion();
        var fields = columns
            .Select(c => DefinitionEdits.FieldAt(version, c))
            .OfType<FieldDefinition>()
            .Distinct()
            .ToList();
        var allArrays =
            fields.Count > 0
            && fields.All(f => f.ElementCount > 1)
            && columns.All(c => DefinitionEdits.FieldAt(version, c) != null);
        var free = allArrays
            ? fields.Select(f => f.Repeat.FirstOrDefault(r => r.Var == null)?.Count ?? 0).Distinct().ToList()
            : [];
        int? fromArrays = free.Count == 1 && free[0] > 0 ? free[0] : null;
        // the first object's columns: the selected columns, or each array's first element
        var firsts = allArrays ? fields.Select(f => f.Column).OrderBy(c => c).ToList() : columns.ToList();
        var span = firsts[^1] - firsts[0] + 1;
        var texts = allArrays
            ? fields.Select(f => f.Name).ToList()
            : firsts
                .Select(c =>
                    $"{c} {layout.Columns[c].Type.ToName()}"
                    + (DefinitionEdits.FieldAt(version, c) is { } f ? $" {f.Name}" : "")
                )
                .ToList();
        var container = DefinitionEdits.ObjectContainer(fields);
        var choice = await NewObjectDialog.Show(
            HostWindow,
            "",
            texts,
            fromArrays,
            span,
            (count, stride, contiguous) =>
                DefinitionEdits.CheckObjectArray(version, layout, firsts, count, stride, contiguous),
            (stride, contiguous) =>
                DefinitionEdits.DetectObjectArrayCount(version, layout, firsts, stride, contiguous),
            name => DefinitionEdits.CheckName(name) ?? DefinitionEdits.NameTaken(version, container, name)
        );
        if (choice == null)
            return;
        if (!choice.Array)
            vm.NewObject(columns, choice.Name);
        else if (allArrays)
            vm.NewObjectArrayFromArrays(columns, choice.Name);
        else
            vm.NewObjectArray(firsts, choice.Name, choice.Count, choice.Stride, choice.Contiguous);
    }

    private async Task NewArray()
    {
        if (_vm is not { CurrentLayout: { } layout } vm || vm.SelectedColumns.Count == 0)
            return;
        var columns = vm.SelectedColumns;
        var version = vm.ProbeVersion();
        var fields = columns
            .Select(c => DefinitionEdits.FieldAt(version, c))
            .OfType<FieldDefinition>()
            .Distinct()
            .ToList();
        var stack = fields.Any(f => f.ElementCount > 1);
        var start = columns[0];
        var first = DefinitionEdits.FieldAt(version, start);
        var name = DefinitionEdits.SuggestArrayName(version, start);
        // evenly spaced selection: that is the array; one column: as far as the type runs
        var stride = columns.Count > 1 ? columns[1] - columns[0] : 1;
        var count =
            columns.Count > 1
                ? columns.Count
                : Math.Max(2, DefinitionEdits.DetectArrayCount(version, layout, start, stride));
        var choice = await NewArrayDialog.Show(
            HostWindow,
            name,
            start,
            count,
            stride,
            stack,
            (c, s) => DefinitionEdits.CheckArray(version, layout, start, c, s),
            s => DefinitionEdits.DetectArrayCount(version, layout, start, s)
        );
        if (choice == null)
            return;
        if (stack)
            vm.StackArrays(columns, choice.Name);
        else
            vm.NewArray(start, choice.Count, choice.Stride, choice.Name);
    }

    private async Task ChooseConverter()
    {
        if (_vm is not { } vm || vm.SelectedColumns.Count == 0 || vm.CurrentVersion is not { } version)
            return;
        var columns = vm.SelectedColumns;
        var field = DefinitionEdits.FieldAt(version, columns[0]);
        if (field == null)
        {
            vm.Status = "Converter: name the column first.";
            return;
        }
        if (
            await ConverterDialog.Show(HostWindow, field.Converter, vm.KnownSheets, vm.FlatNames, vm.ValuesOf)
            is not { } text
        )
            return;
        // OK without a change is not an edit
        if (
            columns.Count == 1
            && ConverterText.TryParse(text, out var parsed, out _)
            && parsed.ToString() == field.Converter.ToString()
        )
        {
            vm.Status = "Converter: unchanged.";
            return;
        }
        vm.SetConverterText(columns, text);
    }

    // ---------- dragging rows ----------

    private static ColumnRowViewModel? RowAt(object? source) =>
        (source as Visual)?.FindAncestorOfType<DataGridRow>(includeSelf: true)?.DataContext
        as ColumnRowViewModel;

    private ColumnRowViewModel? _pressed;
    private Point _pressPoint;
    private bool _dragging;
    private bool _keptSelection;
    private ColumnRowViewModel? _dropTarget;

    private void OnGridPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var row = RowAt(e.Source);
        var point = e.GetCurrentPoint(ColumnsGrid);
        _pressed = null;
        if (row == null || (e.Source as Visual)?.FindAncestorOfType<TextBox>(includeSelf: true) != null)
            return;
        if (point.Properties.IsRightButtonPressed)
        {
            // right-click on a row outside the selection selects it (like a spreadsheet)
            if (!ColumnsGrid.SelectedItems.Contains(row))
                ColumnsGrid.SelectedItem = row;
            return;
        }
        if (!point.Properties.IsLeftButtonPressed || e.KeyModifiers != KeyModifiers.None)
            return;
        if (
            row.IsHeader
            && _vm?.Sheet is { } folding
            && (e.Source as Visual)
                ?.GetSelfAndVisualAncestors()
                .OfType<Border>()
                .FirstOrDefault(b => GlyphTag.Equals(b.Tag)) != null
        )
        {
            ToggleRow(folding, row);
            e.Handled = true;
            return;
        }
        _pressed = row;
        _pressPoint = point.Position;
        _dragging = false;
        // pressing on a row of a multiple selection keeps the selection, so it can be dragged
        _keptSelection = ColumnsGrid.SelectedItems.Contains(row) && ColumnsGrid.SelectedItems.Count > 1;
        if (_keptSelection)
            e.Handled = true;
    }

    private void OnGridPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_pressed == null)
            return;
        var point = e.GetCurrentPoint(ColumnsGrid);
        if (!point.Properties.IsLeftButtonPressed)
            return;
        if (!_dragging && Math.Abs(point.Position.Y - _pressPoint.Y) < 6)
            return;
        _dragging = true;
        var target = RowAt(ColumnsGrid.InputHitTest(point.Position));
        if (target != _dropTarget)
        {
            if (_dropTarget != null)
                _dropTarget.IsDropTarget = false;
            _dropTarget = target;
            if (target != null)
                target.IsDropTarget = true;
        }
        if (_vm != null && target != null)
            _vm.Status = target.IsHeader
                ? target.Type == "object"
                    ? $"Drop to put the fields into '{target.Name}'."
                    : $"Drop to add the columns to '{target.Name}' as its next element(s)."
                : $"Drop to move the definitions of {DraggedColumns().Count} column(s) to column {target.Index}.";
        e.Handled = true;
    }

    private List<int> DraggedColumns()
    {
        var rows = SelectedGridRows;
        return rows.Count > 0
            ? rows.SelectMany(r => r.Columns).Distinct().OrderBy(c => c).ToList()
            : _pressed?.Columns.ToList() ?? [];
    }

    private void OnGridPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        var pressed = _pressed;
        var dragging = _dragging;
        var target = _dropTarget;
        var columns = DraggedColumns();
        _pressed = null;
        _dragging = false;
        _dropTarget = null;
        if (target != null)
            target.IsDropTarget = false;
        if (pressed == null || _vm == null)
            return;
        if (!dragging)
        {
            // a click (no drag) on a row of a multiple selection selects just that row
            if (_keptSelection)
                ColumnsGrid.SelectedItem = pressed;
            return;
        }
        e.Handled = true;
        if (target == null || columns.Count == 0 || target.Columns.All(columns.Contains))
            return;
        // onto a header: into that object / array; onto a column: the block lands there
        var to = target.Index > columns[^1] ? target.Columns[^1] : target.Index;
        var shift =
            target.IsHeader ? 0
            : to > columns[^1] ? to - columns[^1]
            : to - columns[0];
        if (_vm.Drop(columns, target, to) && _vm.Sheet is { } sheet)
            SelectRows(
                columns
                    .Select(c => c + shift)
                    .Where(c => c >= 0 && c < sheet.Rows.Count)
                    .Select(c => sheet.Rows[c])
                    .ToList()
            );
    }
}
