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
using WslContainerDesktop.Models;
using WslContainerDesktop.Services;

namespace WslContainerDesktop.ViewModels;

/// <summary>Retains the inputs needed to render a template status in the current language.</summary>
public sealed class TemplateStatusMessage : ObservableObject
{
    private Func<string> _render = () => UiText.Get(
        "Workload_Text_Pick_a_template_to_get_started_e1abfd", "Pick a template to get started.");

    /// <summary>The current status, rendered without changing its original inputs.</summary>
    public string Text => _render();

    /// <summary>Shows an application-owned message that can be rendered again after a language change.</summary>
    public void Show(Func<string> render)
    {
        ArgumentNullException.ThrowIfNull(render);
        _render = render;
        OnPropertyChanged(nameof(Text));
    }

    /// <summary>Shows external text without translating or interpreting it.</summary>
    public void ShowRaw(string text) => Show(() => text);

    /// <summary>Notifies the view that the current message should be rendered in the new language.</summary>
    public void RefreshLanguage() => OnPropertyChanged(nameof(Text));

    /// <summary>Shows a successful single-container launch and its optional note.</summary>
    public void ShowContainerStarted(StackTemplate template, string? deploymentName)
    {
        var display = CaptureTemplate(template);
        Show(() => WithNote(deploymentName is null
            ? UiText.Get("Template_Status_ContainerStarted",
                "{0} started. See it in the Containers view.", display.Name)
            : UiText.Get("Template_Status_ContainerStartedAs",
                "{0} started as \"{1}\". See it in the Containers view.", display.Name, deploymentName),
            display.Note));
    }

    /// <summary>Shows a successful Compose launch and its optional note.</summary>
    public void ShowComposeLaunched(StackTemplate template)
    {
        var display = CaptureTemplate(template);
        Show(() => WithNote(UiText.Get("Template_Status_ComposeLaunched",
            "{0} launched. See it in the Containers view.", display.Name), display.Note));
    }

    /// <summary>Shows a Compose launch that reused an existing runtime.</summary>
    public void ShowComposeReused(StackTemplate template, string? runtimeName)
    {
        var display = CaptureTemplate(template);
        Show(() => WithNote(UiText.Get("Template_Status_ComposeReused",
            "{0} launched using the existing \"{1}\" runtime.", display.Name, runtimeName), display.Note));
    }

    /// <summary>Shows a successful model download, including whether GPU access was requested.</summary>
    public void ShowComposeModelReady(StackTemplate template, string model, bool usesGpu)
    {
        var display = CaptureTemplate(template);
        Show(() => WithNote(usesGpu
            ? UiText.Get("Template_Status_ComposeModelReadyGpu",
                "{0} is ready with {1} using your GPU.", display.Name, model)
            : UiText.Get("Template_Status_ComposeModelReady",
                "{0} is ready with {1}.", display.Name, model), display.Note));
    }

    /// <summary>Shows a Compose launch without a model, including whether GPU access was requested.</summary>
    public void ShowComposeWithoutModel(StackTemplate template, bool usesGpu)
    {
        var display = CaptureTemplate(template);
        Show(() => WithNote(usesGpu
            ? UiText.Get("Template_Status_ComposeWithoutModelGpu",
                "{0} launched without a model using your GPU. Add one from the web UI before chatting.", display.Name)
            : UiText.Get("Template_Status_ComposeWithoutModel",
                "{0} launched without a model. Add one from the web UI before chatting.", display.Name), display.Note));
    }

    /// <summary>Shows the exported template and file without translating user-authored values.</summary>
    public void ShowExportedTemplate(StackTemplate template, string fileName)
    {
        var display = CaptureTemplate(template);
        Show(() => UiText.Get("Workload_Text_Exported_0_to_1_4d3931",
            "Exported \"{0}\" to {1}.", display.Name, fileName));
    }

    /// <summary>Shows the file used to export all custom templates.</summary>
    public void ShowExportedAll(string fileName) =>
        Show(() => UiText.Get("Workload_Text_Exported_your_custom_templates_to_0_d8175b",
            "Exported your custom templates to {0}.", fileName));

    internal static string DeploymentLabel(string target, string session, bool isDefault) =>
        UiText.Get("Template_DeploymentSession", "{0} · {1}", target,
            isDefault ? UiText.Get("WslEngine_Session_Default", "Default CLI session") : session);

    internal static TemplateText CaptureTemplate(StackTemplate template) =>
        new(template.Source, template.Id, template.Name, template.Note);

    internal readonly record struct TemplateText(TemplateSource Source, string Id, string OriginalName, string? OriginalNote)
    {
        internal string Name => StackTemplate.LocalizeName(Source, Id, OriginalName);
        internal string? Note => StackTemplate.LocalizeNote(Source, Id, OriginalNote);
    }

    private static string WithNote(string message, string? note) =>
        string.IsNullOrWhiteSpace(note) ? message : $"{message} {note}";
}
