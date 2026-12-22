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


using System.Collections.ObjectModel;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using System.Text.Json;
using WslContainerDesktop.Models;
using WslContainerDesktop.Services;

namespace WslContainerDesktop.ViewModels;

/// <summary>Observable row for one imported <c>devcontainer.json</c> workspace.</summary>
public partial class DevContainerRow : ObservableObject
{
    /// <summary>
    /// Returns the dev container name. List controls use this as each row's screen-reader name;
    /// without it Narrator announces the .NET type name instead.
    /// </summary>
    public override string ToString() => Name;

    /// <summary>Creates a row from the persisted Dev Container configuration.</summary>
    public DevContainerRow(DevContainerConfig config)
    {
        Config = config;
    }

    /// <summary>Notifies localized row labels without changing persisted values or output.</summary>
    public void RefreshLanguage()
    {
        StatusText = UiText.Translate(StatusText);
        OnPropertyChanged(nameof(ImageSummary));
        OnPropertyChanged(nameof(PortsSummary));
        OnPropertyChanged(nameof(WarningsSummary));
        OnPropertyChanged(nameof(LifecycleLog));
        OnPropertyChanged(nameof(SessionDisplay));
    }

    /// <summary>Parsed Dev Container configuration backing this row.</summary>
    public DevContainerConfig Config { get; }
    /// <summary>Display name from the Dev Container configuration.</summary>
    public string Name => Config.Name;
    /// <summary>Windows workspace folder that contains the Dev Container file.</summary>
    public string WorkspacePath => Config.WorkspacePath;
    /// <summary>Whether the workspace has an owning session.</summary>
    public bool HasAssignedSession => Config.SessionOwner?.IsValid == true;
    /// <summary>The owning session, or an indication that the workspace needs an assignment.</summary>
    public string SessionDisplay => HasAssignedSession
        ? UiText.Get("DevContainer_SessionLabel", "Session: {0}", Config.SessionOwner?.SessionName ??
            UiText.Get("WslEngine_Session_Default", "Default CLI session"))
        : UiText.Get("DevContainer_SessionNotAssigned", "Session not assigned");
    /// <summary>Short description of the image, build, or Compose service used by this container.</summary>
    public string ImageSummary => Config.Compose is not null
        ? UiText.Get("Workload_Text_Compose_0_30434f", "Compose: {0}", Config.Compose.Service)
        : Config.Build is not null
            ? UiText.Get("Workload_Text_Build_0_413948", "Build: {0}", Config.Build.Dockerfile ?? "Dockerfile")
            : Config.Image ?? UiText.Get("Workload_Text_no_image_dc74e6", "(no image)");
    /// <summary>Comma-separated list of forwarded ports requested by the configuration.</summary>
    public string PortsSummary => Config.ForwardPorts.Count == 0 ? UiText.Get("Workload_Text_No_forwarded_ports_b75594", "No forwarded ports") : string.Join(", ", Config.ForwardPorts);
    /// <summary>Lifecycle script phases present in the configuration.</summary>
    public string LifecycleSummary => string.Join(", ", new[]
    {
        Config.Lifecycle.Initialize.Count == 0 ? null : "initialize",
        Config.Lifecycle.OnCreate.Count == 0 ? null : "onCreate",
        Config.Lifecycle.UpdateContent.Count == 0 ? null : "updateContent",
        Config.Lifecycle.PostCreate.Count == 0 ? null : "postCreate",
        Config.Lifecycle.PostStart.Count == 0 ? null : "postStart",
        Config.Lifecycle.PostAttach.Count == 0 ? null : "postAttach",
    }.Where(s => s is not null));
    /// <summary>Count of import warnings, or a no-warning message.</summary>
    public string WarningsSummary => Config.Warnings.Count == 0 ? UiText.Get("Workload_Text_No_warnings_3a1134", "No warnings") : UiText.Get("Workload_Text_0_warning_s_d02ebe", "{0} warning(s)", Config.Warnings.Count);
    /// <summary>Last captured lifecycle command output for the row.</summary>
    public string LifecycleLog => string.IsNullOrWhiteSpace(Config.LifecycleLog) ? UiText.Get("Workload_Text_No_lifecycle_output_yet_4043c0", "No lifecycle output yet.") : Config.LifecycleLog;

    /// <summary>Generated status text indicating whether the backing container is running.</summary>
    [ObservableProperty]
    private string _statusText = UiText.Get("Workload_Text_Not_running_9e3856", "Not running");

    /// <summary>Generated full container id of the running instance, if found.</summary>
    [ObservableProperty]
    private string _containerId = string.Empty;
}

/// <summary>Lists known Dev Containers and drives their lifecycle.</summary>
/// <summary>Lists imported Dev Containers and starts, rebuilds, stops, removes, or opens terminals for them.</summary>
public partial class DevContainersViewModel(
    IDevContainerImporter importer,
    IDevContainerStore store,
    IDevContainerHostCommandPresenter hostCommandPresenter,
    DevContainerSessionCoordinator sessions,
    DialogService dialogs,
    ILogger<DevContainersViewModel> logger) : ObservableObject
{
    private int _busyOperations;
    private long _refreshGeneration;

    private void BeginBusyOperation()
    {
        Interlocked.Increment(ref _busyOperations);
        IsBusy = true;
    }

    private void EndBusyOperation()
    {
        IsBusy = Interlocked.Decrement(ref _busyOperations) > 0;
    }

    /// <summary>Generated busy flag used to serialize Dev Container operations.</summary>
    [ObservableProperty]
    private bool _isBusy;

    private Func<string> _statusMessage = () => UiText.Get("Workload_Text_Ready_5fa7aa", "Ready");

    /// <summary>Status text shown above the Dev Containers list.</summary>
    public string StatusMessage => _statusMessage();

    private void ShowStatus(Func<string> render)
    {
        _statusMessage = render;
        OnPropertyChanged(nameof(StatusMessage));
    }

    private enum Operation { Start, Rebuild, RebuildWithoutCache, Stop, Remove }

    private void ShowProgress(Operation operation, string name) => ShowStatus(() => operation switch
    {
        Operation.Start => UiText.Get("DevContainer_StatusStarting", "Starting \"{0}\"…", name),
        Operation.Rebuild => UiText.Get("DevContainer_StatusRebuilding", "Rebuilding \"{0}\"…", name),
        Operation.RebuildWithoutCache => UiText.Get("DevContainer_StatusRebuildingNoCache", "Rebuilding \"{0}\" without cache…", name),
        Operation.Stop => UiText.Get("Workload_Text_Stopping_0_a7625f", "Stopping \"{0}\"…", name),
        Operation.Remove => UiText.Get("Workload_Text_Removing_0_4bf34d", "Removing \"{0}\"…", name),
        _ => throw new ArgumentOutOfRangeException(nameof(operation), operation, null),
    });

    private void ShowCancelled(Operation operation, string name) => ShowStatus(() => operation switch
    {
        Operation.Start => UiText.Get("DevContainer_StatusStartCancelled", "Starting \"{0}\" was cancelled; refresh to check its actual state.", name),
        Operation.Rebuild => UiText.Get("DevContainer_StatusRebuildCancelled", "Rebuilding \"{0}\" was cancelled; refresh to check its actual state.", name),
        Operation.RebuildWithoutCache => UiText.Get("DevContainer_StatusRebuildNoCacheCancelled", "Rebuilding \"{0}\" without cache was cancelled; refresh to check its actual state.", name),
        Operation.Stop => UiText.Get("DevContainer_StatusStopCancelled", "Stopping \"{0}\" was cancelled; refresh to check its actual state.", name),
        Operation.Remove => UiText.Get("DevContainer_StatusRemoveCancelled", "Removing \"{0}\" was cancelled; refresh to check its actual state.", name),
        _ => throw new ArgumentOutOfRangeException(nameof(operation), operation, null),
    });

    private void ShowNotStarted(string name) =>
        ShowStatus(() => UiText.Get("DevContainer_StatusNotStarted", "No operation was started for \"{0}\".", name));

    private void ShowFailed(string name) =>
        ShowStatus(() => UiText.Get("Workload_Text_0_failed_47953d", "{0}: failed", name));

    private static string SuccessStatus(DevContainerOperationResult result) => result.Started switch
    {
        { UsesCompose: true } started => UiText.Get("DevContainer_StatusStartedCompose",
            "Started {0} using Compose service {1}.", started.WorkspaceName, started.TargetName),
        { UsesCompose: false } started => UiText.Get("DevContainer_StatusStartedContainer",
            "Started {0} as {1}.", started.WorkspaceName, started.TargetName),
        _ => result.Detail,
    };

    private static string FailureTitle(Operation operation) => operation == Operation.Start
        ? UiText.Get("Workload_Final_9cd854d29b", "Start failed")
        : UiText.Get("Workload_Text_Rebuild_failed_8da927", "Rebuild failed");

    /// <summary>Currently selected Dev Container row.</summary>
    [ObservableProperty]
    private DevContainerRow? _selected;

    /// <summary>Refreshes app-owned display text for the current language.</summary>
    public void RefreshLanguage()
    {
        OnPropertyChanged(nameof(StatusMessage));
        foreach (var row in DevContainers) row.RefreshLanguage();
    }

    /// <summary>Rows displayed by the Dev Containers page.</summary>
    public ObservableCollection<DevContainerRow> DevContainers { get; } = new();

    /// <summary>Reloads persisted Dev Container configs and matches them to current containers.</summary>
    [RelayCommand]
    public async Task RefreshAsync()
    {
        var generation = Interlocked.Increment(ref _refreshGeneration);
        BeginBusyOperation();
        ShowStatus(() => UiText.Get("Workload_Text_Loading_dev_containers_c83356", "Loading dev containers…"));
        try
        {
            var rows = new List<DevContainerRow>();
            foreach (var config in store.GetAll())
            {
                var row = new DevContainerRow(config);
                if (config.SessionOwner?.IsValid != true)
                    row.StatusText = UiText.Get("DevContainer_SessionNotAssigned", "Session not assigned");
                else
                {
                    try
                    {
                        var target = await sessions.ForOwnerAsync(config.SessionOwner);
                        var container = await DevContainerSupervisor.FindOwnedContainerAsync(target.Client, config);
                        await target.VerifyAsync();
                        UpdateStatus(row, container is null ? [] : [container]);
                    }
                    catch (Exception ex) when (SessionOperationTarget.IsSessionFailure(ex))
                    {
                        logger.LogWarning(ex, "Could not read the Dev Container session.");
                        row.StatusText = UiText.Get("DevContainer_StatusUnavailable", "Session status unavailable");
                    }
                }
                rows.Add(row);
            }

            if (generation != Volatile.Read(ref _refreshGeneration)) return;
            DevContainers.Clear();
            foreach (var row in rows) DevContainers.Add(row);
            var count = DevContainers.Count;
            ShowStatus(() => count == 0
                ? UiText.Get("Workload_Text_No_dev_containers_Open_a_workspace_3fac89", "No dev containers. Open a workspace folder to import one.")
                : UiText.Get("Workload_Text_0_dev_container_s_88a6a2", "{0} dev container(s)", count));
        }
        finally
        {
            EndBusyOperation();
        }
    }

    /// <summary>Imports a workspace folder containing <c>devcontainer.json</c> after showing a preview.</summary>
    public async Task ImportFolderAsync(string workspacePath)
    {
        if (IsBusy)
        {
            return;
        }

        BeginBusyOperation();
        try
        {
            var result = await importer.ImportAsync(workspacePath);
            if (!result.Success || result.Config is null)
            {
                await dialogs.ShowMessageAsync(UiText.Get("Workload_Text_Import_failed_0a26f4", "Import failed"), result.ErrorMessage ?? UiText.Get("Workload_Text_Could_not_import_devcontainer_json_492691", "Could not import devcontainer.json."));
                return;
            }

            var config = result.Config;
            var preview = BuildPreview(config, result.Warnings);
            var ok = await dialogs.ShowConfirmAsync(UiText.Get("Workload_Text_Import_Dev_Container_1af7e9", "Import Dev Container"), preview, UiText.Get("Workload_Text_Import_2cff9b", "Import"));
            if (!ok)
            {
                return;
            }

            store.Save(config);
            await RefreshAsync();
            var name = config.Name;
            ShowStatus(() => UiText.Get("Workload_Text_Imported_0_94041e", "Imported \"{0}\"", name));
        }
        finally
        {
            EndBusyOperation();
        }
    }

    /// <summary>Starts the selected Dev Container, asking before host-side lifecycle commands run.</summary>
    [RelayCommand]
    private async Task UpAsync(DevContainerRow? row)
    {
        row ??= Selected;
        if (row is null)
        {
            return;
        }

        await RunOperationAsync(row, (scope, config) => scope.Supervisor.UpAsync(config, ct: scope.Lifetime,
            approveHostCommandsAsync: hostCommandPresenter.ConfirmAsync), Operation.Start);
    }

    /// <summary>Rebuilds and starts the selected Dev Container.</summary>
    [RelayCommand]
    private async Task RebuildAsync(DevContainerRow? row)
    {
        row ??= Selected;
        if (row is null)
        {
            return;
        }

        await RunOperationAsync(row, (scope, config) => scope.Supervisor.UpAsync(config, rebuild: true, ct: scope.Lifetime,
            approveHostCommandsAsync: hostCommandPresenter.ConfirmAsync), Operation.Rebuild);
    }

    /// <summary>Rebuilds the selected Dev Container without using the image build cache.</summary>
    [RelayCommand]
    private async Task RebuildNoCacheAsync(DevContainerRow? row)
    {
        row ??= Selected;
        if (row is null)
        {
            return;
        }

        await RunOperationAsync(row, (scope, config) => scope.Supervisor.UpAsync(config, rebuild: true, noCache: true, ct: scope.Lifetime,
            approveHostCommandsAsync: hostCommandPresenter.ConfirmAsync), Operation.RebuildWithoutCache);
    }

    /// <summary>Stops the selected Dev Container.</summary>
    [RelayCommand]
    private async Task StopAsync(DevContainerRow? row)
    {
        row ??= Selected;
        if (row is null)
        {
            return;
        }

        if (IsBusy)
        {
            return;
        }

        BeginBusyOperation();
        var name = row.Name;
        ShowProgress(Operation.Stop, name);
        try
        {
            using var scope = await sessions.OpenAsync(row.Config, allowChoice: true, startDefault: false);
            if (scope is null) { ShowCancelled(Operation.Stop, name); return; }
            var config = await EnsureOwnedAsync(row.Config, scope, requireExisting: true);
            if (config is null) { ShowNotStarted(name); return; }
            await scope.Target.VerifyAsync();
            await scope.Supervisor.StopAsync(config, scope.Lifetime);
            await RefreshAsync();
            ShowStatus(() => UiText.Get("Workload_Text_Stopped_0_9ae09a", "Stopped \"{0}\"", name));
        }
        catch (OperationCanceledException)
        {
            ShowCancelled(Operation.Stop, name);
        }
        catch (Exception ex)
        {
            ShowFailed(name);
            await dialogs.ShowLocalizedMessageAsync(UiText.Get("Workload_Text_Stop_failed_68349a", "Stop failed"), ex.Message);
        }
        finally
        {
            EndBusyOperation();
        }
    }

    /// <summary>Stops, removes, and forgets the selected Dev Container.</summary>
    [RelayCommand]
    private async Task RemoveAsync(DevContainerRow? row)
    {
        row ??= Selected;
        if (row is null)
        {
            return;
        }

        if (IsBusy)
        {
            return;
        }

        BeginBusyOperation();
        var name = row.Name;
        ShowProgress(Operation.Remove, name);
        try
        {
            using var scope = await sessions.OpenAsync(row.Config, allowChoice: true, startDefault: false);
            if (scope is null) { ShowCancelled(Operation.Remove, name); return; }
            if (!await dialogs.ShowLocalizedConfirmAsync(() => (
                    UiText.Get("Workload_Text_Remove_dev_container_89dc8e", "Remove dev container"),
                    UiText.Get("DevContainer_RemoveConfirmation",
                        "Stop, remove, and forget \"{0}\" in session {1}?", row.Name, scope.Target.DisplayName),
                    UiText.Get("Workload_Text_Remove_c3812f", "Remove"),
                    UiText.Get("Workload_Text_Cancel_19766e", "Cancel"))))
            {
                ShowCancelled(Operation.Remove, name);
                return;
            }
            var config = await EnsureOwnedAsync(row.Config, scope, requireExisting: row.Config.SessionOwner?.IsValid != true);
            if (config is null) { ShowNotStarted(name); return; }
            await scope.Target.VerifyAsync();
            await scope.Supervisor.RemoveAsync(config, scope.Lifetime);
            await RefreshAsync();
            ShowStatus(() => UiText.Get("Workload_Text_Removed_0_7285c3", "Removed \"{0}\"", name));
        }
        catch (OperationCanceledException)
        {
            ShowCancelled(Operation.Remove, name);
        }
        catch (Exception ex)
        {
            ShowFailed(name);
            await dialogs.ShowLocalizedMessageAsync(UiText.Get("Workload_Final_7a91db72b7", "Remove failed"), ex.Message);
        }
        finally
        {
            EndBusyOperation();
        }
    }

    /// <summary>Opens a terminal into the running Dev Container.</summary>
    [RelayCommand]
    private async Task OpenTerminalAsync(DevContainerRow? row)
    {
        row ??= Selected;
        if (row is null || IsBusy) return;
        BeginBusyOperation();
        try
        {
            using var scope = await sessions.OpenAsync(row.Config, allowChoice: true, startDefault: false);
            if (scope is null) return;
            var config = await EnsureOwnedAsync(row.Config, scope, requireExisting: true);
            if (config is null) return;
            var container = await DevContainerSupervisor.FindOwnedContainerAsync(scope.Target.Client, config, scope.Lifetime);
            await scope.Target.VerifyAsync();
            if (container is null || !container.State.IsRunning())
                throw new InvalidOperationException(UiText.Get("DevContainer_NoOwnedContainer",
                    "No matching Dev Container was found in the chosen session. Nothing was changed."));
            await scope.Supervisor.OpenTerminalAsync(config, container.Id, scope.Lifetime);
        }
        catch (Exception ex) when (SessionOperationTarget.IsSessionFailure(ex))
        {
            logger.LogWarning(ex, "Could not open the Dev Container terminal.");
            await dialogs.ShowLocalizedMessageAsync(UiText.Get("Resource_Text_c4e6ed956953", "Operation failed"), ex.Message);
        }
        finally { EndBusyOperation(); }
    }

    private async Task RunOperationAsync(DevContainerRow row,
        Func<DevContainerSessionScope, DevContainerConfig, Task<DevContainerOperationResult>> operation,
        Operation action)
    {
        if (IsBusy)
        {
            return;
        }

        BeginBusyOperation();
        var name = row.Name;
        ShowProgress(action, name);
        try
        {
            using var scope = await sessions.OpenAsync(row.Config, allowChoice: true);
            if (scope is null) { ShowCancelled(action, name); return; }
            var config = await EnsureOwnedAsync(row.Config, scope, requireExisting: false);
            if (config is null) { ShowNotStarted(name); return; }
            await scope.Target.VerifyAsync();
            var result = await operation(scope, config);
            await RefreshAsync();
            if (result.Success)
                ShowStatus(() => SuccessStatus(result));
            else
                ShowFailed(name);
            if (!result.Success)
            {
                await dialogs.ShowLocalizedMessageAsync(FailureTitle(action), result.Detail);
            }

        }
        catch (OperationCanceledException)
        {
            ShowCancelled(action, name);
        }
        catch (Exception ex)
        {
            ShowFailed(name);
            await dialogs.ShowLocalizedMessageAsync(FailureTitle(action), ex.Message);
        }
        finally
        {
            EndBusyOperation();
        }
    }

    private async Task<DevContainerConfig?> EnsureOwnedAsync(DevContainerConfig original,
        DevContainerSessionScope scope, bool requireExisting)
    {
        await scope.Target.VerifyAsync();
        if (requireExisting &&
            await DevContainerSupervisor.FindOwnedContainerAsync(scope.Target.Client, original, scope.Lifetime) is null)
        {
            await dialogs.ShowLocalizedMessageAsync(UiText.Get("Resource_Text_c4e6ed956953", "Operation failed"),
                UiText.Get("DevContainer_NoOwnedContainer",
                    "No matching Dev Container was found in the chosen session. Nothing was changed."));
            return null;
        }
        var current = store.Get(original.Id);
        if (!ReferenceEquals(current, original))
            throw new InvalidOperationException(UiText.Get("SessionInventory_RefreshRequired",
                "The session, engine, or displayed resources changed. Refresh before taking this action."));
        if (original.SessionOwner?.IsValid == true) return original;
        var config = JsonSerializer.Deserialize<DevContainerConfig>(JsonSerializer.Serialize(original))!;
        config.SessionOwner = AutomationSessionOwner.Capture(scope.Target.Selection.ExecutablePath, scope.Target.Selection.Target);
        await scope.Target.VerifyAsync();
        scope.Lifetime.ThrowIfCancellationRequested();
        if (!store.TryReplace(original, config))
            throw new InvalidOperationException(UiText.Get("SessionInventory_RefreshRequired",
                "The session, engine, or displayed resources changed. Refresh before taking this action."));
        return config;
    }

    private static void UpdateStatus(DevContainerRow row, IReadOnlyList<ContainerInfo> containers)
    {
        string? name = null;
        if (row.Config.Compose is { } compose)
        {
            var service = compose.Project.Services.FirstOrDefault(s => string.Equals(s.Name, compose.Service, StringComparison.Ordinal));
            name = service is null
                ? null
                : string.IsNullOrWhiteSpace(service.Options.Name)
                    ? compose.Project.ContainerNameFor(service.Name)
                    : service.Options.Name!.Trim();
        }
        else
        {
            name = $"devcontainer-{row.Config.Id}";
        }

        var container = containers.FirstOrDefault(c => string.Equals(c.Name.TrimStart('/'), name, StringComparison.Ordinal));
        row.ContainerId = container?.Id ?? string.Empty;
        row.StatusText = container is null
            ? UiText.Get("Workload_Text_Not_running_9e3856", "Not running")
            : container.State == ContainerState.Running
                ? UiText.Get("Workload_Text_Running_f4ccae", "Running")
                : container.State.ToString();
    }

    private static string BuildPreview(DevContainerConfig config, IReadOnlyList<string> warnings)
    {
        var sb = new StringBuilder();
        sb.AppendLine(UiText.Get("Workload_Text_Name_0_c45829", "Name: {0}", config.Name));
        sb.AppendLine(UiText.Get("Workload_Text_Workspace_0_738edb", "Workspace: {0}", config.WorkspacePath));
        sb.AppendLine(config.Build is null ? UiText.Get("Workload_Text_Image_0_839493", "Image: {0}", config.Image) : UiText.Get("Workload_Text_Build_0_413948", "Build: {0}", config.Build.Context));
        sb.AppendLine(UiText.Get("Workload_Text_Workspace_folder_0_c8349c", "Workspace folder: {0}", config.WorkspaceFolder));
        sb.AppendLine(UiText.Get("Workload_Text_Ports_0_f9a220", "Ports: {0}", (config.ForwardPorts.Count == 0 ? UiText.Get("Workload_Final_140bedbf9c", "none") : string.Join(", ", config.ForwardPorts))));
        sb.AppendLine(UiText.Get("Workload_Text_Environment_variables_0_6d6b79", "Environment variables: {0}", config.ContainerEnv.Count));
        if (config.Features.Count > 0)
        {
            sb.AppendLine(UiText.Get("Workload_Text_Features_0_c0d50f", "Features: {0}", string.Join(", ", config.Features.Select(f => f.Id))));
        }
        if (!string.IsNullOrWhiteSpace(row(config.Lifecycle)))
        {
            sb.AppendLine(UiText.Get("Workload_Text_Lifecycle_ffd469", "Lifecycle: ") + row(config.Lifecycle));
        }
        if (config.Lifecycle.Initialize.Any(c => !string.IsNullOrWhiteSpace(c)))
        {
            sb.AppendLine(config.Compose is null
                ? UiText.Get("Workload_Text_Host_initializeCommand_scripts_require_separate_Windows_fa813f", "Host initializeCommand scripts require separate Windows host execution approval on every start or rebuild. Importing does not approve them.")
                : UiText.Get("Workload_Text_Host_initializeCommand_scripts_are_blocked_for_466c5e", "Host initializeCommand scripts are blocked for Compose dev containers."));
        }
        var capabilityLines = new List<string>();
        if (config.Compose is not null)
        {
            foreach (var service in config.Compose.Project.Services)
                AddCapabilityLines(capabilityLines,
                    UiText.Get("Compose_CapabilityServiceSource", "Service"), service.Name,
                    service.Options.AddedCapabilities, service.Options.DroppedCapabilities);
        }
        else if (config.RunOptions is not null)
        {
            AddCapabilityLines(capabilityLines,
                UiText.Get("DevContainer_CapabilitySource", "Dev container"), config.Name,
                config.RunOptions.AddedCapabilities, config.RunOptions.DroppedCapabilities);
        }
        foreach (var line in capabilityLines)
            sb.AppendLine(line);

        var otherWarnings = warnings.Where(warning => !IsCapabilityReviewWarning(warning)).ToList();
        if (otherWarnings.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine(UiText.Get("Workload_Text_Warnings_f11208", "Warnings:"));
            foreach (var warning in otherWarnings.Take(12))
            {
                sb.AppendLine("• " + UiText.TranslateLines(warning));
            }
            if (otherWarnings.Count > 12)
            {
                sb.AppendLine(UiText.Get("Workload_Text_and_0_more_7bbbe9", "• …and {0} more.", otherWarnings.Count - 12));
            }
        }

        return sb.ToString();

        static string row(DevContainerLifecycle lifecycle) => string.Join(", ", new[]
        {
            lifecycle.Initialize.Count == 0 ? null : "initializeCommand",
            lifecycle.OnCreate.Count == 0 ? null : "onCreateCommand",
            lifecycle.UpdateContent.Count == 0 ? null : "updateContentCommand",
            lifecycle.PostCreate.Count == 0 ? null : "postCreateCommand",
            lifecycle.PostStart.Count == 0 ? null : "postStartCommand",
            lifecycle.PostAttach.Count == 0 ? null : "postAttachCommand",
        }.Where(s => s is not null));
    }

    private static void AddCapabilityLines(List<string> lines, string sourceType, string sourceName,
        IReadOnlyList<string> added, IReadOnlyList<string> dropped)
    {
        if (added.Count > 0)
            lines.Add(UiText.Get("DevContainer_CapabilityPreviewAdd",
                "{0} '{1}' requests added Linux capabilities [{2}]. They will be passed to WSLC when the container is created or recreated; enterprise policy may reject additions.",
                sourceType, sourceName, string.Join(", ", added)));
        if (dropped.Count > 0)
            lines.Add(UiText.Get("DevContainer_CapabilityPreviewDrop",
                "{0} '{1}' requests dropped Linux capabilities [{2}]. They will be passed to WSLC when the container is created or recreated; enterprise policy may reject changes.",
                sourceType, sourceName, string.Join(", ", dropped)));
    }

    private static bool IsCapabilityReviewWarning(string warning) =>
        warning.Contains("Linux capabilities [", StringComparison.Ordinal) ||
        warning.Contains("Linux 功能 [", StringComparison.Ordinal) ||
        warning.Contains("devcontainer runArgs '--cap-", StringComparison.Ordinal) ||
        warning.Contains("Linux capabilities with 'capAdd'", StringComparison.Ordinal) ||
        warning.Contains("Linux capabilities with 'capDrop'", StringComparison.Ordinal) ||
        warning.Contains("“capAdd”请求", StringComparison.Ordinal) ||
        warning.Contains("“capDrop”请求", StringComparison.Ordinal);
}
