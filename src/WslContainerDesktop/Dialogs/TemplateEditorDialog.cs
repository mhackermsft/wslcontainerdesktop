// WSL Container Desktop - a WinUI 3 manager for WSL containers.
// Copyright (C) 2026 Michael Hacker
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program.  If not, see <https://www.gnu.org/licenses/>.

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WslContainerDesktop.Helpers;
using WslContainerDesktop.Models;

using WslContainerDesktop.Services;

namespace WslContainerDesktop.Dialogs;

/// <summary>
/// Authors a user template end-to-end in one dialog: metadata (name, category, description, glyph,
/// note) plus the payload — either the essential single-container run fields or a compose project
/// name + YAML. Used for New, Edit, and Duplicate. When editing/duplicating an existing template,
/// run-option fields the form doesn't surface (flags, labels, networks, …) are preserved so nothing
/// is silently dropped.
/// </summary>
public sealed class TemplateEditorDialog : ContentDialog
{
    private const string DefaultGlyph = "\uE7B8"; // generic package

    private readonly string _id;
    private readonly TemplateSource _source;
    private readonly StackTemplate? _sourceTemplate;
    private readonly bool _isDuplicate;
    private readonly RunContainerOptions _baseOptions;

    private readonly TextBox _nameBox;
    private readonly ComboBox _categoryBox;
    private readonly Dictionary<string, StackTemplate> _categoryTemplates;
    private readonly TextBox _descriptionBox;
    private readonly GridView _glyphGrid;
    private string _selectedGlyph;
    private readonly TextBox _noteBox;
    private readonly RadioButton _containerKind;
    private readonly RadioButton _composeKind;
    private readonly TextBlock _kindHeading;
    private readonly StackPanel _containerPanel;
    private readonly StackPanel _composePanel;

    private readonly TextBox _imageBox;
    private readonly TextBox _containerNameBox;
    private readonly TextBox _portsBox;
    private readonly TextBox _envBox;
    private readonly TextBox _volumesBox;

    private readonly TextBox _projectNameBox;
    private readonly TextBox _yamlBox;
    private readonly InfoBar _validationSummary;
    private Control? _invalidControl;

    /// <summary>
    /// Creates the editor. Pass <paramref name="source"/> null for a brand-new template; otherwise the
    /// fields are prefilled. <paramref name="isDuplicate"/> makes a copy (fresh id, "(copy)" name),
    /// otherwise the same id is kept (edit in place). <paramref name="templates"/> seeds the category
    /// suggestions.
    /// </summary>
    public TemplateEditorDialog(
        IEnumerable<StackTemplate> templates,
        StackTemplate? source = null,
        bool isDuplicate = false)
    {
        var editing = source is not null && !isDuplicate;
        _id = editing ? source!.Id : $"user-{Guid.NewGuid():N}"[..13];
        _source = TemplateSource.User;
        _sourceTemplate = source;
        _isDuplicate = isDuplicate;
        _baseOptions = source?.RunOptions?.Clone() ?? new RunContainerOptions();

        Title = source is null
            ? UiText.Get("Workload_Text_New_template_30d87e", "New template")
            : (isDuplicate ? UiText.Get("Workload_Text_Duplicate_0_3afa7b", "Duplicate {0}", source.DisplayName) : UiText.Get("Workload_Text_Edit_0_fdd9d5", "Edit {0}", source.DisplayName));
        PrimaryButtonText = UiText.Get("Workload_Text_Save_1509f5", "Save");
        CloseButtonText = UiText.Get("Workload_Text_Cancel_19766e", "Cancel");
        DefaultButton = ContentDialogButton.Primary;
        Resources["ContentDialogMaxWidth"] = 780.0;
        Resources["ContentDialogMinWidth"] = 660.0;

        var defaultName = source is null
            ? string.Empty
            : (isDuplicate ? UiText.Get("Workload_Text_0_copy_c24257", "{0} (copy)", source.Name) : source.Name);

        _nameBox = new TextBox { Header = UiText.Get("Workload_Text_Name_dcd1d5", "Name"), Text = defaultName, PlaceholderText = UiText.Get("Workload_Text_e_g_My_PostgreSQL_bb660a", "e.g. My PostgreSQL") };

        _categoryBox = new ComboBox
        {
            Header = UiText.Get("Workload_Text_Category_292c06", "Category"),
            IsEditable = true,
            DisplayMemberPath = nameof(LocalizedOption.DisplayName),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            PlaceholderText = UiText.Get("Workload_Text_e_g_Databases_da64e7", "e.g. Databases"),
        };
        _categoryTemplates = templates.GroupBy(template => template.Category, StringComparer.Ordinal)
            .ToDictionary(group => group.Key,
                group => group.FirstOrDefault(template => template.Source == TemplateSource.BuiltIn) ?? group.First(),
                StringComparer.Ordinal);
        foreach (var (category, template) in _categoryTemplates.OrderBy(pair => pair.Key))
        {
            _categoryBox.Items.Add(new LocalizedOption(category, template.DisplayCategory));
        }

        _descriptionBox = new TextBox
        {
            Header = UiText.Get("Workload_Text_Description_526e00", "Description"),
            Text = source?.Description ?? string.Empty,
            PlaceholderText = UiText.Get("Workload_Text_Short_one_line_summary_shown_on_a55f71", "Short one-line summary shown on the card"),
        };

        _selectedGlyph = NormalizeGlyph(source?.Glyph);
        _glyphGrid = BuildGlyphPicker(_selectedGlyph);
        _glyphGrid.SelectionChanged += (_, _) =>
        {
            if (_glyphGrid.SelectedItem is GridViewItem { Tag: TemplateIconPalette.Choice choice })
            {
                _selectedGlyph = choice.Glyph;
            }
        };

        _noteBox = new TextBox
        {
            Header = UiText.Get("Workload_Text_Note_optional_f9b73e", "Note (optional)"),
            Text = source?.Note ?? string.Empty,
            PlaceholderText = UiText.Get("Workload_Text_e_g_default_credentials_shown_after_ecb42d", "e.g. default credentials, shown after launch"),
        };

        _containerKind = new RadioButton { Content = UiText.Get("Workload_Text_Single_container_faa72c", "Single container"), GroupName = "kind" };
        _composeKind = new RadioButton { Content = UiText.Get("Workload_Text_Compose_stack_2c23f1", "Compose stack"), GroupName = "kind" };
        var isCompose = source?.Kind == StackTemplateKind.Compose;
        _containerKind.IsChecked = !isCompose;
        _composeKind.IsChecked = isCompose;
        _containerKind.Checked += (_, _) => UpdatePanels();
        _composeKind.Checked += (_, _) => UpdatePanels();

        // Container payload fields.
        _imageBox = new TextBox
        {
            Header = UiText.Get("Workload_Final_1aa4cb0bcc", "Image"),
            Text = _baseOptions.Image,
            PlaceholderText = UiText.Get("Workload_Text_e_g_postgres_16_0a25a7", "e.g. postgres:16"),
        };
        _containerNameBox = new TextBox
        {
            Header = UiText.Get("Workload_Text_Container_name_optional_f0ba06", "Container name (optional)"),
            Text = _baseOptions.Name ?? string.Empty,
            PlaceholderText = UiText.Get("Workload_Text_e_g_my_postgres_8c1cd3", "e.g. my-postgres"),
        };
        _portsBox = MakeMultiline(UiText.Get("Workload_Text_Ports_one_per_line_host_container_c09caa", "Ports (one per line, host:container)"), _baseOptions.PortMappings, "5432:5432");
        _envBox = MakeMultiline(UiText.Get("Workload_Text_Environment_one_per_line_KEY_VALUE_bfc3bb", "Environment (one per line, KEY=VALUE)"), _baseOptions.EnvironmentVariables, "POSTGRES_PASSWORD=secret");
        _volumesBox = MakeMultiline(UiText.Get("Workload_Text_Volumes_one_per_line_source_destination_4707bc", "Volumes (one per line, source:destination)"), _baseOptions.Volumes, "pgdata:/var/lib/postgresql/data");

        _containerPanel = new StackPanel
        {
            Spacing = 10,
            Children = { _imageBox, _containerNameBox, _portsBox, _envBox, _volumesBox },
        };

        // Compose payload fields.
        _projectNameBox = new TextBox
        {
            Header = UiText.Get("Workload_Text_Project_name_optional_16ad4a", "Project name (optional)"),
            Text = source?.ComposeProjectName ?? string.Empty,
            PlaceholderText = UiText.Get("Workload_Text_e_g_my_stack_defd5e", "e.g. my-stack"),
        };
        _yamlBox = new TextBox
        {
            Header = UiText.Get("Workload_Text_Compose_YAML_bed00b", "Compose YAML"),
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            FontSize = 12,
            Height = 260,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        _yamlBox.Text = NormalizeToCrLf(source?.ComposeYaml ?? string.Empty);
        ScrollViewer.SetHorizontalScrollBarVisibility(_yamlBox, ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(_yamlBox, ScrollBarVisibility.Auto);
        _composePanel = new StackPanel
        {
            Spacing = 10,
            Children = { _projectNameBox, _yamlBox },
        };

        // Set the editable category after adding choices so WinUI doesn't clear it.
        var initialCategory = _categoryBox.Items.OfType<LocalizedOption>()
            .FirstOrDefault(option => option.Value == source?.Category);
        if (initialCategory is not null)
        {
            _categoryBox.Text = initialCategory.DisplayName;
            _categoryBox.SelectedItem = initialCategory;
        }
        else
        {
            _categoryBox.Text = source?.Category ?? string.Empty;
        }

        var kindRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 16,
            Children = { _containerKind, _composeKind },
        };
        _kindHeading = new TextBlock { Text = UiText.Get("Workload_Text_Type_baaddf", "Type"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };

        var body = new StackPanel
        {
            Spacing = 12,
            MinWidth = 620,
            Children =
            {
                _nameBox,
                _categoryBox,
                _descriptionBox,
                _glyphGrid,
                _noteBox,
                _kindHeading,
                kindRow,
                _containerPanel,
                _composePanel,
            },
        };

        var scroll = new ScrollViewer
        {
            Content = body,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MaxHeight = 560,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        _validationSummary = new InfoBar
        {
            IsOpen = false,
            IsClosable = false,
            Severity = InfoBarSeverity.Error,
        };
        var content = new Grid
        {
            RowDefinitions =
            {
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = new GridLength(1, GridUnitType.Star) },
            },
            Children = { _validationSummary, scroll },
        };
        Grid.SetRow(scroll, 1);
        Content = content;

        UpdatePanels();
        _nameBox.TextChanged += (_, _) => ClearValidationError(_nameBox);
        _categoryBox.SelectionChanged += (_, _) => ClearValidationError(_categoryBox);
        _categoryBox.TextSubmitted += (_, _) => ClearValidationError(_categoryBox);
        _imageBox.TextChanged += (_, _) => ClearValidationError(_imageBox);
        _yamlBox.TextChanged += (_, _) => ClearValidationError(_yamlBox);
        PrimaryButtonClick += OnPrimary;
        Opened += (_, _) => UiText.LanguageChanged += OnLanguageChanged;
        Closed += (_, _) => UiText.LanguageChanged -= OnLanguageChanged;
    }

    /// <summary>The assembled template, valid only after the dialog returns Primary.</summary>
    public StackTemplate? Result { get; private set; }

    private void OnLanguageChanged(object? sender, EventArgs e) => RefreshLanguage();

    private void RefreshLanguage()
    {
        Title = _sourceTemplate is null
            ? UiText.Get("Workload_Text_New_template_30d87e", "New template")
            : _isDuplicate
                ? UiText.Get("Workload_Text_Duplicate_0_3afa7b", "Duplicate {0}", _sourceTemplate.DisplayName)
                : UiText.Get("Workload_Text_Edit_0_fdd9d5", "Edit {0}", _sourceTemplate.DisplayName);
        PrimaryButtonText = UiText.Get("Workload_Text_Save_1509f5", "Save");
        CloseButtonText = UiText.Get("Workload_Text_Cancel_19766e", "Cancel");
        _nameBox.Header = UiText.Get("Workload_Text_Name_dcd1d5", "Name");
        _nameBox.PlaceholderText = UiText.Get("Workload_Text_e_g_My_PostgreSQL_bb660a", "e.g. My PostgreSQL");
        _categoryBox.Header = UiText.Get("Workload_Text_Category_292c06", "Category");
        _categoryBox.PlaceholderText = UiText.Get("Workload_Text_e_g_Databases_da64e7", "e.g. Databases");
        var selectedCategory = _categoryBox.SelectedItem as LocalizedOption;
        var categoryText = _categoryBox.Text;
        var selectionMatchesText = selectedCategory is not null &&
            string.Equals(categoryText, selectedCategory.DisplayName, StringComparison.Ordinal);
        foreach (var option in _categoryBox.Items.OfType<LocalizedOption>())
            option.DisplayName = _categoryTemplates[option.Value].DisplayCategory;
        if (selectionMatchesText && selectedCategory is not null)
        {
            _categoryBox.Text = selectedCategory.DisplayName;
            _categoryBox.SelectedItem = selectedCategory;
        }
        else if (_categoryBox.Text != categoryText)
        {
            _categoryBox.Text = categoryText;
        }
        _descriptionBox.Header = UiText.Get("Workload_Text_Description_526e00", "Description");
        _descriptionBox.PlaceholderText = UiText.Get("Workload_Text_Short_one_line_summary_shown_on_a55f71", "Short one-line summary shown on the card");
        _glyphGrid.Header = UiText.Get("Workload_Text_Icon_glyph_5a4a54", "Icon glyph");
        foreach (var item in _glyphGrid.Items.OfType<GridViewItem>())
        {
            if (item.Tag is TemplateIconPalette.Choice choice)
                AutomationProperties.SetName(item, choice.AccessibleName);
        }
        _noteBox.Header = UiText.Get("Workload_Text_Note_optional_f9b73e", "Note (optional)");
        _noteBox.PlaceholderText = UiText.Get("Workload_Text_e_g_default_credentials_shown_after_ecb42d", "e.g. default credentials, shown after launch");
        _kindHeading.Text = UiText.Get("Workload_Text_Type_baaddf", "Type");
        _containerKind.Content = UiText.Get("Workload_Text_Single_container_faa72c", "Single container");
        _composeKind.Content = UiText.Get("Workload_Text_Compose_stack_2c23f1", "Compose stack");
        _imageBox.Header = UiText.Get("Workload_Final_1aa4cb0bcc", "Image");
        _imageBox.PlaceholderText = UiText.Get("Workload_Text_e_g_postgres_16_0a25a7", "e.g. postgres:16");
        _containerNameBox.Header = UiText.Get("Workload_Text_Container_name_optional_f0ba06", "Container name (optional)");
        _containerNameBox.PlaceholderText = UiText.Get("Workload_Text_e_g_my_postgres_8c1cd3", "e.g. my-postgres");
        _portsBox.Header = UiText.Get("Workload_Text_Ports_one_per_line_host_container_c09caa", "Ports (one per line, host:container)");
        _envBox.Header = UiText.Get("Workload_Text_Environment_one_per_line_KEY_VALUE_bfc3bb", "Environment (one per line, KEY=VALUE)");
        _volumesBox.Header = UiText.Get("Workload_Text_Volumes_one_per_line_source_destination_4707bc", "Volumes (one per line, source:destination)");
        _projectNameBox.Header = UiText.Get("Workload_Text_Project_name_optional_16ad4a", "Project name (optional)");
        _projectNameBox.PlaceholderText = UiText.Get("Workload_Text_e_g_my_stack_defd5e", "e.g. my-stack");
        _yamlBox.Header = UiText.Get("Workload_Text_Compose_YAML_bed00b", "Compose YAML");
        if (_invalidControl == _nameBox)
            ApplyValidationMessage(_nameBox, UiText.Get("Template_Error_NameRequired", "Enter a template name."));
        else if (_invalidControl == _categoryBox)
            ApplyValidationMessage(_categoryBox, UiText.Get("Template_Error_CategoryRequired", "Enter or select a category."));
        else if (_invalidControl == _imageBox)
            ApplyValidationMessage(_imageBox, UiText.Get("Template_Error_ImageRequired", "Enter an image."));
        else if (_invalidControl == _yamlBox)
            ApplyValidationMessage(_yamlBox, UiText.Get("Template_Error_ComposeRequired", "Enter Compose YAML."));
    }

    private static TextBox MakeMultiline(string header, IEnumerable<string> lines, string placeholder)
    {
        var box = new TextBox
        {
            Header = header,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            FontSize = 12,
            MinHeight = 64,
            PlaceholderText = placeholder,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        box.Text = string.Join("\r\n", lines);
        return box;
    }

    private void UpdatePanels()
    {
        var compose = _composeKind.IsChecked == true;
        _composePanel.Visibility = compose ? Visibility.Visible : Visibility.Collapsed;
        _containerPanel.Visibility = compose ? Visibility.Collapsed : Visibility.Visible;
        if ((compose && _invalidControl == _imageBox) || (!compose && _invalidControl == _yamlBox))
            ClearValidationError();
    }

    private void OnPrimary(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var name = _nameBox.Text?.Trim() ?? string.Empty;
        var categoryText = (_categoryBox.Text ?? string.Empty).Trim();
        var category = _categoryBox.SelectedItem is LocalizedOption selected &&
            string.Equals(categoryText, selected.DisplayName, StringComparison.Ordinal)
            ? selected.Value
            : categoryText;
        var compose = _composeKind.IsChecked == true;
        ClearValidationError();

        if (string.IsNullOrWhiteSpace(name))
        {
            args.Cancel = true;
            ShowValidationError(_nameBox, UiText.Get("Template_Error_NameRequired", "Enter a template name."));
            return;
        }

        if (string.IsNullOrWhiteSpace(category))
        {
            args.Cancel = true;
            ShowValidationError(_categoryBox, UiText.Get("Template_Error_CategoryRequired", "Enter or select a category."));
            return;
        }

        if (compose)
        {
            var yaml = NormalizeToLf(_yamlBox.Text ?? string.Empty);
            if (string.IsNullOrWhiteSpace(yaml))
            {
                args.Cancel = true;
                ShowValidationError(_yamlBox, UiText.Get("Template_Error_ComposeRequired", "Enter Compose YAML."));
                return;
            }

            Result = new StackTemplate
            {
                Id = _id,
                Name = name,
                Category = category,
                Description = _descriptionBox.Text?.Trim() ?? string.Empty,
                Glyph = _selectedGlyph,
                Note = EmptyToNull(_noteBox.Text),
                Kind = StackTemplateKind.Compose,
                ComposeYaml = yaml,
                ComposeProjectName = EmptyToNull(_projectNameBox.Text),
                Source = _source,
            };
            return;
        }

        var image = _imageBox.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(image))
        {
            args.Cancel = true;
            ShowValidationError(_imageBox, UiText.Get("Template_Error_ImageRequired", "Enter an image."));
            return;
        }

        // Preserve unexposed run-option fields by mutating the cloned base.
        _baseOptions.Image = image;
        _baseOptions.Name = EmptyToNull(_containerNameBox.Text);
        _baseOptions.PortMappings = SplitLines(_portsBox.Text);
        _baseOptions.EnvironmentVariables = SplitLines(_envBox.Text);
        _baseOptions.Volumes = SplitLines(_volumesBox.Text);

        Result = new StackTemplate
        {
            Id = _id,
            Name = name,
            Category = category,
            Description = _descriptionBox.Text?.Trim() ?? string.Empty,
            Glyph = _selectedGlyph,
            Note = EmptyToNull(_noteBox.Text),
            Kind = StackTemplateKind.SingleContainer,
            RunOptions = _baseOptions,
            Source = _source,
        };
    }

    private void ShowValidationError(Control control, string message)
    {
        _invalidControl = control;
        ApplyValidationMessage(control, message);
        _validationSummary.IsOpen = true;
        control.Focus(FocusState.Programmatic);
        control.DispatcherQueue.TryEnqueue(() =>
        {
            if (_invalidControl == control && control.IsLoaded)
                control.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 1, AnimationDesired = false });
        });
    }

    private void ApplyValidationMessage(Control control, string message)
    {
        if (control is TextBox textBox)
            textBox.Description = message;
        else if (control is ComboBox comboBox)
            comboBox.Description = message;
        AutomationProperties.SetHelpText(control, message);
        _validationSummary.Message = message;
    }

    private void ClearValidationError(Control? control = null)
    {
        if (_invalidControl is null || (control is not null && _invalidControl != control))
            return;
        if (_invalidControl is TextBox textBox)
            textBox.Description = null;
        else if (_invalidControl is ComboBox comboBox)
            comboBox.Description = null;
        _invalidControl.ClearValue(AutomationProperties.HelpTextProperty);
        _invalidControl = null;
        _validationSummary.IsOpen = false;
        _validationSummary.Message = string.Empty;
    }

    private static List<string> SplitLines(string? text) =>
        (text ?? string.Empty)
            .Replace("\r\n", "\n")
            .Replace('\r', '\n')
            .Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.Length > 0)
            .ToList();

    private static string? EmptyToNull(string? text) =>
        string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static string NormalizeGlyph(string? text)
    {
        var glyph = (text ?? string.Empty).Trim();
        return glyph.Length == 0 ? DefaultGlyph : glyph;
    }

    /// <summary>
    /// A curated palette of Segoe Fluent / MDL2 glyphs so authors pick an icon visually instead of
    /// hunting Unicode codepoints. The template's current glyph is always included (and preselected)
    /// even if it isn't in the palette, so editing never loses a hand-picked icon.
    /// </summary>
    private static GridView BuildGlyphPicker(string selectedGlyph)
    {
        var grid = new GridView
        {
            Header = UiText.Get("Workload_Text_Icon_glyph_5a4a54", "Icon glyph"),
            SelectionMode = ListViewSelectionMode.Single,
            IsItemClickEnabled = false,
            Height = 148,
            Padding = new Thickness(2),
        };
        ScrollViewer.SetVerticalScrollBarVisibility(grid, ScrollBarVisibility.Auto);
        ScrollViewer.SetHorizontalScrollBarVisibility(grid, ScrollBarVisibility.Disabled);

        GridViewItem? preselect = null;
        foreach (var choice in TemplateIconPalette.WithSelected(selectedGlyph))
        {
            var item = new GridViewItem
            {
                Content = new FontIcon
                {
                    Glyph = choice.Glyph,
                    FontSize = 22,
                    Width = 40,
                    Height = 40,
                },
                Tag = choice,
            };
            AutomationProperties.SetName(item, choice.AccessibleName);
            grid.Items.Add(item);
            if (choice.Glyph == selectedGlyph)
            {
                preselect = item;
            }
        }

        grid.SelectedItem = preselect;
        return grid;
    }

    private static string NormalizeToCrLf(string text) =>
        text.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "\r\n");

    private static string NormalizeToLf(string text) =>
        text.Replace("\r\n", "\n").Replace('\r', '\n');
}
