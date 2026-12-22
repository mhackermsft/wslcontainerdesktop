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

using CommunityToolkit.Mvvm.ComponentModel;

using WslContainerDesktop.Services;

namespace WslContainerDesktop.Models;

/// <summary>Whether a template launches a single container or imports a multi-service compose stack.</summary>
public enum StackTemplateKind
{
    /// <summary>Represents the single container option.</summary>
    SingleContainer,
    /// <summary>Represents the compose option.</summary>
    Compose,
}

/// <summary>Where a template came from, which governs whether it can be edited or deleted.</summary>
public enum TemplateSource
{
    /// <summary>Shipped in the app (code-baked). Can be hidden but never edited or deleted.</summary>
    BuiltIn,

    /// <summary>Authored by the user in-app. Can be edited, duplicated, and deleted.</summary>
    User,

    /// <summary>Brought in via Import. Can be edited, duplicated, and deleted.</summary>
    Imported,
}

/// <summary>
/// A curated, one-click template from the gallery. Single-container templates prefill the Run
/// dialog with <see cref="RunOptions"/>; compose templates import <see cref="ComposeYaml"/> as a
/// new Compose project. Templates are static, bundled data (see <c>TemplateCatalog</c>).
/// </summary>
public sealed partial class StackTemplate : ObservableObject
{
    /// <summary>
    /// Returns the template name. List controls use this as each row's screen-reader name;
    /// without it Narrator announces the .NET type name instead.
    /// </summary>
    public override string ToString() => DisplayName;

    /// <summary>Gets or sets the id.</summary>
    public required string Id { get; set; }

    /// <summary>Display name, e.g. "PostgreSQL".</summary>
    public required string Name { get; set; }

    /// <summary>Grouping shown as a section header, e.g. "Databases".</summary>
    public required string Category { get; set; }

    /// <summary>Short one-line description shown on the card.</summary>
    public required string Description { get; set; }

    /// <summary>Segoe MDL2 glyph for the card icon.</summary>
    public string Glyph { get; set; } = "\uE7B8"; // generic package

    /// <summary>Gets or sets the kind.</summary>
    public StackTemplateKind Kind { get; set; } = StackTemplateKind.SingleContainer;

    /// <summary>Prefilled run options for <see cref="StackTemplateKind.SingleContainer"/> templates.</summary>
    public RunContainerOptions? RunOptions { get; set; }

    /// <summary>Raw docker-compose YAML for <see cref="StackTemplateKind.Compose"/> templates.</summary>
    public string? ComposeYaml { get; set; }

    /// <summary>Default project name suggested when importing a compose template.</summary>
    public string? ComposeProjectName { get; set; }

    /// <summary>Optional note surfaced to the user (e.g. default credentials) before launching.</summary>
    public string? Note { get; set; }

    /// <summary>Built-in labels are localized; user-authored text remains unchanged.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string DisplayName => LocalizeName(Source, Id, Name);

    /// <summary>Localized built-in category without changing its persisted identity.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string DisplayCategory => Source != TemplateSource.BuiltIn ? Category : Category switch
    {
        "Databases" => UiText.Get("Common_Text0323", "Databases"),
        "Web & tools" => UiText.Get("Common_Text0332", "Web & tools"),
        "Developer" => UiText.Get("Common_Text0342", "Developer"),
        "Stacks" => UiText.Get("Common_Text0385", "Stacks"),
        _ => Category,
    };

    /// <summary>Localized built-in description, preserving descriptions written by the user.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string DisplayDescription => Source == TemplateSource.BuiltIn && Id == "azuresqldb"
        ? UiText.Get("Template_AzureSqlDb_Description", Description)
        : Source == TemplateSource.BuiltIn ? UiText.Translate(Description) : Description;

    /// <summary>Localized built-in notes; credentials, commands and user notes stay intact.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? DisplayNote => LocalizeNote(Source, Id, Note);

    internal static string LocalizeName(TemplateSource source, string id, string name) =>
        source == TemplateSource.BuiltIn && id == "azuresqldb" ? UiText.Get("Template_AzureSqlDb_Name", name)
        : source == TemplateSource.BuiltIn ? UiText.Translate(name) : name;

    internal static string? LocalizeNote(TemplateSource source, string id, string? note) =>
        source == TemplateSource.BuiltIn && id == "azuresqldb" && note is not null ? UiText.Get("Template_AzureSqlDb_Note", note)
        : source == TemplateSource.BuiltIn && note is not null ? UiText.Translate(note) : note;

    /// <summary>
    /// Where this template came from. Built-ins are code-baked (hide-only); User/Imported templates
    /// live in <c>user-templates.json</c> and can be edited, duplicated, and deleted. Mutable so the
    /// stores can normalize it on load/save.
    /// </summary>
    public TemplateSource Source { get; set; } = TemplateSource.BuiltIn;

    /// <summary>True when the user owns this template (authored or imported) and may edit/delete it.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsUserManaged => Source is TemplateSource.User or TemplateSource.Imported;

    /// <summary>Short human-readable badge for the template's source, shown on the card.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string SourceLabel => Source switch
    {
        TemplateSource.User => UiText.Get("Common_Text0423", "Custom"),
        TemplateSource.Imported => UiText.Get("Common_Text0424", "Imported"),
        _ => UiText.Get("Common_Text0425", "Built-in"),
    };

    /// <summary>Human-readable badge summarizing the template kind, shown on the card.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string KindLabel => Kind == StackTemplateKind.Compose ? UiText.Get("Common_Text0426", "Compose stack") : UiText.Get("Common_Text0238", "Container");

    /// <summary>
    /// True while this template is being launched, so the card can show a spinner and disable its
    /// buttons. Not part of the static catalog data — set transiently by the Templates view model.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusyCard))]
    [NotifyPropertyChangedFor(nameof(CanLaunch))]
    [NotifyPropertyChangedFor(nameof(LaunchAccessibleName))]
    [property: System.Text.Json.Serialization.JsonIgnore]
    private bool _isLaunching;

    /// <summary>
    /// True while this template is being removed (torn down). Set transiently by the Templates view
    /// model so the card can show a spinner and disable its buttons.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusyCard))]
    [NotifyPropertyChangedFor(nameof(CanLaunch))]
    [property: System.Text.Json.Serialization.JsonIgnore]
    private bool _isRemoving;

    /// <summary>
    /// True when this template currently has running/created resources (its container or compose
    /// project exists). Recomputed from the live engine snapshot; drives the "Deployed" badge and the
    /// Remove button. Not part of the static catalog data.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanLaunch))]
    [property: System.Text.Json.Serialization.JsonIgnore]
    private bool _isDeployed;

    /// <summary>
    /// How many separate deployments of this template exist. Repeat launches step aside onto
    /// <c>name-2</c>, <c>name-3</c> instead of disturbing what is running, so a card can stand for
    /// several deployments and needs to say so rather than implying a single one.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DeploymentSummary))]
    [NotifyPropertyChangedFor(nameof(HasMultipleDeployments))]
    [property: System.Text.Json.Serialization.JsonIgnore]
    private int _deploymentCount;

    /// <summary>Gets a value indicating whether this value has multiple deployments.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasMultipleDeployments => DeploymentCount > 1;

    /// <summary>Badge text; empty for the ordinary single-deployment case.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string DeploymentSummary => DeploymentCount > 1 ? UiText.Get("Common_Text0427", "{0} deployments", DeploymentCount) : string.Empty;

    /// <summary>
    /// True when the user has hidden this template from the gallery. Recomputed from the visibility
    /// store; drives filtering and the "Show hidden" dimmed presentation. Not persisted on the
    /// template itself (the hidden-Id set lives in <c>template-visibility.json</c>).
    /// </summary>
    [ObservableProperty]
    [property: System.Text.Json.Serialization.JsonIgnore]
    [NotifyPropertyChangedFor(nameof(CardOpacity))]
    private bool _isHidden;

    /// <summary>Dims the card while it is hidden (only visible when "Show hidden" is on).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public double CardOpacity => IsHidden ? 0.5 : 1.0;

    /// <summary>True while the card is launching or removing — used to disable all card actions.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsBusyCard => IsLaunching || IsRemoving;

    /// <summary>
    /// True when the Launch button should be enabled: whenever the card is not busy. A template that
    /// is already deployed can be launched again — the repeat steps aside onto its own name, ports
    /// and volumes rather than disturbing the deployment already running.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool CanLaunch => !IsBusyCard;

    /// <summary>Names the template and launch state for assistive technology.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string LaunchAccessibleName => IsLaunching
        ? UiText.Get("Template_LaunchingAccessibleName", "Launching {0}", DisplayName)
        : UiText.Get("Template_LaunchAccessibleName", "Launch {0}", DisplayName);

    /// <summary>Updates display labels while preserving template data and deployment state.</summary>
    public void RefreshLanguage()
    {
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(DisplayCategory));
        OnPropertyChanged(nameof(DisplayDescription));
        OnPropertyChanged(nameof(DisplayNote));
        OnPropertyChanged(nameof(KindLabel));
        OnPropertyChanged(nameof(SourceLabel));
        OnPropertyChanged(nameof(DeploymentSummary));
        OnPropertyChanged(nameof(LaunchAccessibleName));
    }
}
