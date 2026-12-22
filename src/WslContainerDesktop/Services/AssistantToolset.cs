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

using System.ComponentModel;
using System.Text.Json;
using WslContainerDesktop.Models;

namespace WslContainerDesktop.Services;

/// <summary>
/// Defines the controlled tools the AI assistant may call to inspect or mutate WSL containers,
/// Compose projects, registries, and k3s resources. Each tool is resolved to a permission category
/// and an immutable execution delegate so the approval UI shows exactly what will run.
/// </summary>
/// <remarks>
/// This class is the safety boundary between model output and app services: it validates JSON
/// arguments, withholds disabled or unavailable tools, sanitizes all returned text, and rechecks
/// mutable targets after approval before running state-changing operations.
/// </remarks>
public sealed partial class AssistantToolset(
    IWslcService wslc,
    IKubernetesService kubernetes,
    ITemplateCatalog templates,
    IComposeProjectStore composeStore,
    ComposeProjectSupervisor composeSupervisor,
    ISettingsService settings,
    IRegistryCatalogService registryCatalog,
    IWslcCapabilitiesService? engineCapabilities = null,
    IHealthObservationSource? healthObservations = null,
    IAppHealthObservationSource? appHealthObservations = null,
    WslcSessionContext? sessionContext = null,
    IAssistantSessionResolver? sessionResolver = null,
    WslcSessionSelection? operationDestination = null) : IAssistantToolset
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    /// <inheritdoc/>
    public async Task<IReadOnlyList<AiToolDefinition>> GetDefinitionsAsync(CancellationToken ct)
    {
        var definitions = new List<AiToolDefinition>
        {
            Tool("list_containers", "List containers, including stopped containers."),
            Tool("inspect_container", "Inspect a container by id or name."),
            Tool("get_container_logs", "Get recent logs for a container."),
            Tool("list_images", "List local images."),
            Tool("list_volumes", "List volumes."),
            Tool("list_networks", "List networks."),
            Tool("engine_status", "Check WSL container engine availability and version."),
            Tool("engine_system_info", "Read sanitized wslc system info: versions, settings path, sessions and platform versions."),
            Tool("engine_capabilities", "Read Supported/Unsupported/Unknown engine evidence. Unknown is not permission; never infer flags from versions."),
            Tool("get_health_observations", "Read cached native/app health and staleness. No probes or auto-heal."),
            Tool("get_volume_usage", "Scan mount users including stopped containers. Not disk usage or deletion permission."),
            Tool("k8s_status", "Read cluster state. Missing tools do not prove absence."),
            Tool("list_compose_projects", "List saved compose projects."),
            Tool("run_container", "Run one standalone container. Use Compose for multi-container apps."),
            Tool("pull_image", "Pull a container image reference."),
            Tool("start_container", "Start a container by id or name."),
            Tool("stop_container", "Stop a container by id or name."),
            Tool("restart_container", "Restart a container by id or name."),
            Tool("stop_all_containers", "Stop resolved running targets. Use name filters OR scope=\"all\", never both."),
            Tool("deploy_template", "Deploy a template by ID or name. Compose templates need explicit approval. IDs: " + TemplateList()),
            Tool("deploy_compose", "Deploy multi-container YAML as one project with shared networks and service DNS, not separate runs. Needs explicit approval. Read per-instance outcomes: partial/blocked/stale/cancelled is not success, and must not be retried automatically."),
            Tool("create_volume", "Create a named volume."),
            Tool("create_network", "Create a named network."),
        };

        // Operating a saved project is meaningless with none saved, and every definition sent costs
        // budget the conversation needs. Definitions are rebuilt each turn, so these appear as soon
        // as a project exists.
        // Bringing a project down removes its containers, so it is withheld with the other
        // destructive tools. The read-only listing stays available either way.
        if (SavedComposeProjectCount() > 0)
        {
            definitions.AddRange([
                Tool("start_compose_project", "Bring one saved project up via the supervisor."),
                Tool("stop_compose_project", "Stop one saved project via the supervisor."),
                Tool("restart_compose_project", "Restart one saved project via the supervisor."),
            ]);
            if (settings.AiAssistantAllowDestructive)
            {
                definitions.Add(Tool("down_compose_project",
                    "Remove one saved project's containers via the supervisor; volumes are retained."));
            }
        }

        // Withhold what the assistant is not permitted to do. Sending a tool it can only be refused
        // for wastes budget twice: once on the definition, and again on the round trip that ends in
        // "that is turned off". Turning the capability on brings them back on the next turn.
        if (settings.AiAssistantAllowDestructive)
        {
            definitions.AddRange([
                Tool("remove_container", "Remove a container by id or name."),
                Tool("remove_all_containers", "Remove resolved targets. Use name filters OR scope=\"all\". onlyRunning defaults true."),
                Tool("remove_volume", "Remove a named volume."),
                Tool("remove_network", "Remove a named network."),
            ]);
        }

        var browsableRegistries = settings.Registries.Where(registryCatalog.CanBrowse).ToList();
        if (browsableRegistries.Count > 0)
        {
            var names = string.Join(", ", browsableRegistries.Select(r => string.IsNullOrWhiteSpace(r.Name) ? r.Host : r.Name));
            definitions.Add(Tool("list_registry_repositories",
                "List repositories in a configured remote registry. Browsable: " + names + ". Docker Hub's global catalog is not browsable."));
            definitions.Add(Tool("list_registry_tags",
                "List available tags of a repository in a configured remote registry, so you can see which versions exist. Browsable: " + names + "."));
        }

        try
        {
            var status = await kubernetes.ObserveStatusAsync(ct).ConfigureAwait(false);
            if (status.IsInstalled)
            {
                definitions.AddRange([
                    Tool("list_k8s_resources", "List k3s resources by kind: pods, deployments, services, ingresses, pvc, configmaps, secrets, jobs, cronjobs, namespaces."),
                    Tool("get_k8s_logs", "Get recent logs for a pod."),
                    Tool("apply_yaml", "Apply a Kubernetes YAML manifest."),
                    Tool("scale_deployment", "Scale a Kubernetes deployment."),
                    Tool("restart_deployment", "Restart a Kubernetes deployment."),
                    Tool("cluster_start", "Start k3s."),
                    Tool("cluster_stop", "Stop k3s."),
                ]);
                if (settings.AiAssistantAllowDestructive)
                {
                    definitions.Add(Tool("delete_resource",
                        "Delete a Kubernetes resource. Namespace may be empty for a cluster-scoped resource."));
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (IsEvidenceFailure(ex))
        {
            // Keep k8s_status available to report unavailable evidence; do not expose speculative actions.
        }

        return definitions;
    }

    /// <inheritdoc/>
    public async Task<AssistantResolvedToolCall> ResolveAsync(AiToolCall call, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var args = ValidateArgs(call);
        if (sessionResolver is not null && IsSessionScoped(call.Name))
            return await sessionResolver.ResolveAsync(this, call, ct).ConfigureAwait(false);
        var scoped = sessionContext is not null && IsSessionScoped(call.Name);
        using var selection = scoped ? sessionContext!.LockSelection() : null;
        var snapshot = scoped ? sessionContext!.CaptureSnapshot() : (WslcSessionContext.SelectionSnapshot?)null;
        var executable = scoped ? settings.WslcPath : null;
        var resolved = call.Name switch
        {
            "list_containers" => Resolved(call, AssistantPermissionCategory.ReadOnly, "List containers", "", token => ListContainersAsync(token)),
            "inspect_container" => Resolved(call, AssistantPermissionCategory.ReadOnly, $"Inspect {StringArg(args, "id")}", call.ArgumentsJson, token => InspectContainerAsync(StringArg(args, "id"), token)),
            "get_container_logs" => Resolved(call, AssistantPermissionCategory.ReadOnly, $"Get logs for {StringArg(args, "id")}", call.ArgumentsJson, token => GetContainerLogsAsync(StringArg(args, "id"), IntArg(args, "tail", 200), token)),
            "list_images" => Resolved(call, AssistantPermissionCategory.ReadOnly, "List images", "", token => ListImagesAsync(token)),
            "list_volumes" => Resolved(call, AssistantPermissionCategory.ReadOnly, "List volumes", "", token => ListVolumesAsync(token)),
            "list_networks" => Resolved(call, AssistantPermissionCategory.ReadOnly, "List networks", "", token => ListNetworksAsync(token)),
            "engine_status" => Resolved(call, AssistantPermissionCategory.ReadOnly, "Check engine status", "", token => EngineStatusAsync(token)),
            "engine_system_info" => Resolved(call, AssistantPermissionCategory.ReadOnly, "Read engine system info", "", token => EngineSystemInfoAsync(token)),
            "engine_capabilities" => Resolved(call, AssistantPermissionCategory.ReadOnly, "Read engine capabilities", "", token => AiCapabilityGuidance.GetAsync(engineCapabilities, token)),
            "get_health_observations" => Resolved(call, AssistantPermissionCategory.ReadOnly, "Read cached native health", "", _ => Task.FromResult(GetHealthObservations())),
            "get_volume_usage" => Resolved(call, AssistantPermissionCategory.ReadOnly, "Read volume usage", "", GetVolumeUsageAsync),
            "list_compose_projects" => Resolved(call, AssistantPermissionCategory.ReadOnly, "List compose projects", "", _ => Task.FromResult(ListComposeProjects())),
            "start_compose_project" or "stop_compose_project" or "restart_compose_project" or "down_compose_project" =>
                await ResolveComposeLifecycleAsync(call, StringArg(args, "projectName"), ct).ConfigureAwait(false),
            "run_container" => await ResolveRunContainerAsync(call, args, ct).ConfigureAwait(false),
            "pull_image" => Resolved(call, AssistantPermissionCategory.CreateRun, $"Pull image {StringArg(args, "reference")}", call.ArgumentsJson, token => PullImageAsync(StringArg(args, "reference"), token)),
            "start_container" or "stop_container" or "restart_container" or "remove_container" =>
                await ResolveContainerAsync(call, StringArg(args, "id"), ct).ConfigureAwait(false),
            "stop_all_containers" => await ResolveStopAllAsync(call, OptionalStringArg(args, "namePrefix"), OptionalStringArg(args, "nameContains"), ct).ConfigureAwait(false),
            "remove_all_containers" => await ResolveRemoveAllAsync(call, BoolArg(args, "onlyRunning", true), OptionalStringArg(args, "namePrefix"), OptionalStringArg(args, "nameContains"), ct).ConfigureAwait(false),
            "deploy_template" => await ResolveDeployTemplateAsync(call, StringArg(args, "idOrName"), ct).ConfigureAwait(false),
            "deploy_compose" => await ResolveDeployComposeAsync(call, args, ct).ConfigureAwait(false),
            "create_volume" => Resolved(call, AssistantPermissionCategory.CreateRun, $"Create volume {StringArg(args, "name")}", call.ArgumentsJson, token => CreateVolumeAsync(StringArg(args, "name"), token)),
            "remove_volume" => Resolved(call, AssistantPermissionCategory.Destructive, $"Remove volume {StringArg(args, "name")}", call.ArgumentsJson, token => RemoveVolumeAsync(StringArg(args, "name"), token)),
            "create_network" => Resolved(call, AssistantPermissionCategory.CreateRun, $"Create network {StringArg(args, "name")}", call.ArgumentsJson, token => CreateNetworkAsync(StringArg(args, "name"), token)),
            "remove_network" => Resolved(call, AssistantPermissionCategory.Destructive, $"Remove network {StringArg(args, "name")}", call.ArgumentsJson, token => RemoveNetworkAsync(StringArg(args, "name"), token)),
            "list_registry_repositories" => Resolved(call, AssistantPermissionCategory.ReadOnly, $"List repositories in registry {StringArg(args, "registry")}", call.ArgumentsJson, token => ListRegistryRepositoriesAsync(StringArg(args, "registry"), token)),
            "list_registry_tags" => Resolved(call, AssistantPermissionCategory.ReadOnly, $"List tags of {StringArg(args, "repository")} in registry {StringArg(args, "registry")}", call.ArgumentsJson, token => ListRegistryTagsAsync(StringArg(args, "registry"), StringArg(args, "repository"), token)),
            "k8s_status" => Resolved(call, AssistantPermissionCategory.ReadOnly, "Get k3s status", "", K8sStatusAsync),
            "list_k8s_resources" => Resolved(call, AssistantPermissionCategory.ReadOnly, $"List k3s {StringArg(args, "kind")}", call.ArgumentsJson, token => ListK8sResourcesAsync(StringArg(args, "kind"), OptionalStringArg(args, "namespace"), token)),
            "get_k8s_logs" => Resolved(call, AssistantPermissionCategory.ReadOnly, $"Get k3s pod logs for {StringArg(args, "name")}", call.ArgumentsJson, token => GetK8sLogsAsync(OptionalStringArg(args, "namespace") ?? "default", StringArg(args, "name"), IntArg(args, "tail", 200), token)),
            "apply_yaml" => Resolved(call, AssistantPermissionCategory.Kubernetes, "Apply Kubernetes YAML", call.ArgumentsJson, token => ApplyYamlAsync(StringArg(args, "yaml"), token)),
            "scale_deployment" => Resolved(call, AssistantPermissionCategory.Kubernetes, $"Scale deployment {StringArg(args, "name")} to {IntArg(args, "replicas", 1)}", call.ArgumentsJson, token => ScaleDeploymentAsync(OptionalStringArg(args, "namespace") ?? "default", StringArg(args, "name"), IntArg(args, "replicas", 1), token)),
            "restart_deployment" => Resolved(call, AssistantPermissionCategory.Kubernetes, $"Restart deployment {StringArg(args, "name")}", call.ArgumentsJson, token => RestartDeploymentAsync(OptionalStringArg(args, "namespace") ?? "default", StringArg(args, "name"), token)),
            "delete_resource" => Resolved(call, AssistantPermissionCategory.Kubernetes, $"Delete {StringArg(args, "kind")} {StringArg(args, "name")}", call.ArgumentsJson, token => DeleteResourceAsync(StringArg(args, "kind"), OptionalStringArg(args, "namespace") ?? string.Empty, StringArg(args, "name"), token)),
            "cluster_start" => Resolved(call, AssistantPermissionCategory.Kubernetes, "Start k3s", "", ClusterStartAsync),
            "cluster_stop" => Resolved(call, AssistantPermissionCategory.Kubernetes, "Stop k3s", "", ClusterStopAsync),
            _ => throw new InvalidOperationException($"Tool '{call.Name}' is not allowed."),
        };
        if (snapshot is not { } captured || sessionContext is null)
            return resolved;
        var sessionLabel = captured.Target.Name ?? UiText.Get("WslEngine_Session_Default", "Default CLI session");
        return resolved with
        {
            Summary = AiTextSanitizer.Sanitize(UiText.Get("Assistant_SessionScope",
                "{0}\nSession: {1}", resolved.Summary, sessionLabel)),
            ExecuteAsync = async token =>
            {
                using var executionSelection = sessionContext.LockSelection();
                if (!sessionContext.TryApply(captured, static () => { }))
                    return UiText.Get("Assistant_SessionChanged",
                        "The session changed after approval; no action was started. Review again.");
                if (!string.Equals(executable, settings.WslcPath, StringComparison.OrdinalIgnoreCase))
                    return UiText.Get("Assistant_ExecutableChanged",
                        "The WSLC executable changed after approval; no action was started. Review again.");
                return await resolved.ExecuteAsync(token).ConfigureAwait(false);
            },
        };
    }

    internal static bool IsSessionScoped(string tool) => tool is
        "list_containers" or "inspect_container" or "get_container_logs" or "list_images" or
        "list_volumes" or "list_networks" or "get_health_observations" or "get_volume_usage" or
        "run_container" or "pull_image" or "start_container" or "stop_container" or
        "restart_container" or "remove_container" or "stop_all_containers" or "remove_all_containers" or
        "create_volume" or "remove_volume" or "create_network" or "remove_network" or
        "deploy_template" or "deploy_compose" or "start_compose_project" or "stop_compose_project" or
        "restart_compose_project" or "down_compose_project";

    internal AssistantToolset ForSession(IWslcService client, WslcSessionContext context,
        ComposeProjectSupervisor supervisor, bool useManagementHealth, WslcSessionSelection destination) =>
        new(client, kubernetes, templates, composeStore, supervisor, settings, registryCatalog,
            engineCapabilities, useManagementHealth ? healthObservations : null,
            useManagementHealth ? appHealthObservations : null, context, operationDestination: destination);

    /// <summary>Lists all containers as sanitized JSON for the assistant.</summary>
    [Description("Read-only: list containers, including stopped containers.")]
    public async Task<string> ListContainersAsync(CancellationToken ct)
    {
        var containers = await wslc.ListContainersAsync(all: true, ct, includeSize: true).ConfigureAwait(false);
        return JsonSerializer.Serialize(containers, JsonOptions);
    }

    /// <summary>Inspects one container and returns bounded, sanitized CLI output.</summary>
    [Description("Read-only: inspect a container by id or name.")]
    public async Task<string> InspectContainerAsync(string id, CancellationToken ct)
    {
        var result = await wslc.InspectContainerAsync(RequireValue(id, "container"), ct).ConfigureAwait(false);
        return Summarize(result);
    }

    /// <summary>Reads a bounded tail of container logs for diagnostic questions.</summary>
    [Description("Read-only: get recent container logs.")]
    public async Task<string> GetContainerLogsAsync(string id, int tail, CancellationToken ct)
    {
        var result = await wslc.GetLogsAsync(RequireValue(id, "container"), Math.Clamp(tail, 1, 1000), ct).ConfigureAwait(false);
        return Summarize(result);
    }

    /// <summary>Lists local container images as JSON.</summary>
    [Description("Read-only: list local images.")]
    public async Task<string> ListImagesAsync(CancellationToken ct) =>
        JsonSerializer.Serialize(await wslc.ListImagesAsync(ct).ConfigureAwait(false), JsonOptions);

    /// <summary>Lists local container volumes as JSON.</summary>
    [Description("Read-only: list volumes.")]
    public async Task<string> ListVolumesAsync(CancellationToken ct) =>
        JsonSerializer.Serialize(await wslc.ListVolumesAsync(ct).ConfigureAwait(false), JsonOptions);

    /// <summary>Lists local container networks as JSON.</summary>
    [Description("Read-only: list networks.")]
    public async Task<string> ListNetworksAsync(CancellationToken ct) =>
        JsonSerializer.Serialize(await wslc.ListNetworksAsync(ct).ConfigureAwait(false), JsonOptions);

    /// <summary>Reports whether the configured <c>wslc</c> engine is reachable and which version it reports.</summary>
    [Description("Read-only: get engine status.")]
    public async Task<string> EngineStatusAsync(CancellationToken ct)
    {
        var available = await wslc.IsEngineAvailableAsync(ct).ConfigureAwait(false);
        var version = available ? await wslc.GetVersionAsync(ct).ConfigureAwait(false) : null;
        return available ? $"Engine is available. {Summarize(version!)}" : "Engine is not available.";
    }

    /// <summary>Returns the engine's sanitized system information for troubleshooting.</summary>
    [Description("Read-only: get sanitized wslc system info.")]
    public async Task<string> EngineSystemInfoAsync(CancellationToken ct) =>
        JsonSerializer.Serialize((await wslc.GetSystemInfoAsync(ct).ConfigureAwait(false)).Sanitized(), JsonOptions);

    /// <summary>Lists saved Compose project names and service names for assistant selection.</summary>
    [Description("Read-only: list saved compose projects.")]
    public string ListComposeProjects() =>
        JsonSerializer.Serialize(composeStore.GetAll().Select(p => new
        {
            p.Name,
            Services = p.Services.Select(s => s.Name).ToList(),
        }), JsonOptions);

    /// <summary>Runs a standalone container after validating options and resolving name or port conflicts.</summary>
    [Description("State-changing: run a new container from structured options.")]
    public async Task<string> RunContainerAsync(RunContainerOptions options, CancellationToken ct)
    {
        ValidateRunOptions(options);
        var adjustment = await new DeploymentConflictResolver(wslc).ResolveAsync(options, ct).ConfigureAwait(false);
        return await RunContainerAsync(options, adjustment, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Runs options whose conflicts were already resolved at approval time, so what executes is
    /// exactly what the user approved and what the activity log recorded.
    /// </summary>
    private async Task<string> RunContainerAsync(
        RunContainerOptions options, DeploymentAdjustment adjustment, CancellationToken ct)
    {
        ValidateRunOptions(options);
        var result = Summarize(await new DeploymentConflictResolver(wslc)
            .RunResolvedAsync(options, adjustment, ct).ConfigureAwait(false));
        return adjustment.Adjusted ? adjustment.Summary + "\n" + result : result;
    }

    /// <summary>Pulls an image reference through <c>wslc</c> and returns sanitized output.</summary>
    [Description("State-changing: pull an image reference.")]
    public async Task<string> PullImageAsync(string reference, CancellationToken ct) =>
        Summarize(await wslc.PullImageAsync(RequireValue(reference, "image"), ct).ConfigureAwait(false));

    /// <summary>Starts one container selected by id or name.</summary>
    [Description("State-changing: start a container.")]
    public async Task<string> StartContainerAsync(string id, CancellationToken ct) =>
        Summarize(await wslc.StartContainerAsync(RequireValue(id, "container"), ct).ConfigureAwait(false));

    /// <summary>Stops one container selected by id or name.</summary>
    [Description("State-changing: stop a container.")]
    public async Task<string> StopContainerAsync(string id, CancellationToken ct) =>
        Summarize(await wslc.StopContainerAsync(RequireValue(id, "container"), ct).ConfigureAwait(false));

    /// <summary>Restarts one container selected by id or name.</summary>
    [Description("State-changing: restart a container.")]
    public async Task<string> RestartContainerAsync(string id, CancellationToken ct) =>
        Summarize(await wslc.RestartContainerAsync(RequireValue(id, "container"), ct).ConfigureAwait(false));

    /// <summary>Removes one container selected by id or name after destructive-tool permission is enabled.</summary>
    [Description("High-risk: remove a container.")]
    public async Task<string> RemoveContainerAsync(string id, CancellationToken ct) =>
        Summarize(await wslc.RemoveContainerAsync(RequireValue(id, "container"), force: true, ct).ConfigureAwait(false));

    private static bool MatchesNameFilter(string? name, string? namePrefix, string? nameContains)
    {
        var containerName = name ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(namePrefix) &&
            !containerName.StartsWith(namePrefix.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(nameContains) &&
            containerName.IndexOf(nameContains.Trim(), StringComparison.OrdinalIgnoreCase) < 0)
        {
            return false;
        }

        return true;
    }

    private static string ResolveComposeProjectName(string? requested, string? parsed)
    {
        var candidate = !string.IsNullOrWhiteSpace(requested) ? requested : parsed;
        if (string.IsNullOrWhiteSpace(candidate))
        {
            return "ai-compose";
        }

        var sanitized = new string(candidate.Trim().ToLowerInvariant()
            .Select(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_' ? ch : '-').ToArray()).Trim('-');
        return string.IsNullOrWhiteSpace(sanitized) ? "ai-compose" : sanitized;
    }

    /// <summary>Creates sample options for a simple Nginx container exposed on host port 8080.</summary>
    public static RunContainerOptions CreateNginxHelloWorldOptions() => new()
    {
        Image = "nginx:alpine",
        Name = "ai-nginx",
        PortMappings = { "8080:80" },
    };

    /// <summary>Creates sample options for the standard <c>hello-world</c> image.</summary>
    public static RunContainerOptions CreateHelloWorldOptions() => new()
    {
        Image = "hello-world:latest",
        Name = "hello-world",
    };

    /// <summary>Converts command output to bounded, sanitized text safe to return to an AI conversation.</summary>
    public static string Summarize(CommandResult result)
    {
        var text = result.Success ? result.StandardOutput : result.ErrorText;
        text = string.IsNullOrWhiteSpace(text) ? (result.Success ? "Succeeded." : "Failed.") : text.Trim();
        return AiTextSanitizer.Sanitize(text, 4000);
    }

    /// <summary>Creates a named volume and returns sanitized CLI output.</summary>
    public async Task<string> CreateVolumeAsync(string name, CancellationToken ct) =>
        Summarize(await wslc.CreateVolumeAsync(RequireValue(name, "volume"), ct: ct).ConfigureAwait(false));

    /// <summary>Removes a named volume after destructive-tool permission is enabled.</summary>
    public async Task<string> RemoveVolumeAsync(string name, CancellationToken ct) =>
        Summarize(await wslc.RemoveVolumeAsync(RequireValue(name, "volume"), ct).ConfigureAwait(false));

    /// <summary>Creates a named container network and returns sanitized CLI output.</summary>
    public async Task<string> CreateNetworkAsync(string name, CancellationToken ct) =>
        Summarize(await wslc.CreateNetworkAsync(RequireValue(name, "network"), ct: ct).ConfigureAwait(false));

    /// <summary>Removes a named container network after destructive-tool permission is enabled.</summary>
    public async Task<string> RemoveNetworkAsync(string name, CancellationToken ct) =>
        Summarize(await wslc.RemoveNetworkAsync(RequireValue(name, "network"), ct).ConfigureAwait(false));

    /// <summary>Lists repositories from a configured browsable registry.</summary>
    [Description("Read-only: list repositories available in a configured remote registry.")]
    public async Task<string> ListRegistryRepositoriesAsync(string registry, CancellationToken ct)
    {
        var (entry, error) = ResolveBrowsableRegistry(registry);
        if (entry is null)
        {
            return error!;
        }

        var result = await registryCatalog.ListRepositoriesAsync(entry, ct).ConfigureAwait(false);
        return DescribeCatalogResult(result, $"repositories in registry '{DisplayName(entry)}'");
    }

    /// <summary>Lists tags for one repository in a configured browsable registry.</summary>
    [Description("Read-only: list the tags/versions of a repository in a configured remote registry.")]
    public async Task<string> ListRegistryTagsAsync(string registry, string repository, CancellationToken ct)
    {
        var (entry, error) = ResolveBrowsableRegistry(registry);
        if (entry is null)
        {
            return error!;
        }

        var repo = RequireValue(repository, "repository");
        var result = await registryCatalog.ListTagsAsync(entry, repo, ct).ConfigureAwait(false);
        return DescribeCatalogResult(result, $"tags of '{repo}' in registry '{DisplayName(entry)}'");
    }

    private (RegistryEntry? Entry, string? Error) ResolveBrowsableRegistry(string registry)
    {
        var browsable = settings.Registries.Where(registryCatalog.CanBrowse).ToList();
        if (browsable.Count == 0)
        {
            return (null, JsonSerializer.Serialize(new
            {
                error = "No browsable registries are configured. Add an Azure Container Registry or a private Docker Registry v2 host on the Registries page (Docker Hub's global catalog cannot be browsed)."
            }, JsonOptions));
        }

        var query = registry?.Trim() ?? string.Empty;
        RegistryEntry? match = null;
        if (query.Length > 0)
        {
            match = browsable.FirstOrDefault(r =>
                string.Equals(r.Name, query, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(r.Host, query, StringComparison.OrdinalIgnoreCase));
        }
        else if (browsable.Count == 1)
        {
            match = browsable[0];
        }

        if (match is null)
        {
            return (null, JsonSerializer.Serialize(new
            {
                error = query.Length > 0
                    ? $"No browsable registry matches '{query}'."
                    : "Multiple registries are configured; specify which one to browse.",
                available = browsable.Select(DisplayName).ToArray()
            }, JsonOptions));
        }

        return (match, null);
    }

    private string DescribeCatalogResult(CatalogResult result, string what)
    {
        if (result.IsOk)
        {
            return JsonSerializer.Serialize(new { count = result.Items.Count, items = result.Items }, JsonOptions);
        }

        return JsonSerializer.Serialize(new { error = result.Message ?? $"Could not list {what}." }, JsonOptions);
    }

    private static string DisplayName(RegistryEntry entry) =>
        string.IsNullOrWhiteSpace(entry.Name) ? entry.Host : entry.Name;

    /// <summary>Returns observed k3s cluster state without starting speculative probes.</summary>
    public async Task<string> K8sStatusAsync(CancellationToken ct)
    {
        try
        {
            var status = await kubernetes.GetStatusAsync(ct).ConfigureAwait(false);
            return JsonSerializer.Serialize(new { state = status.State.ToString(), observedAt = DateTimeOffset.UtcNow,
                evidence = status.State == ClusterState.Unknown ? "unknown" : "observed",
                hostProblem = status.HostProblem.ToString(),
                detail = status });
        }
        catch (Exception ex) when (IsEvidenceFailure(ex))
        {
            return JsonSerializer.Serialize(new { state = "Unknown", evidence = "unavailable",
                message = "Cluster evidence is unavailable, not proof the cluster is absent. No speculative cluster actions." });
        }
    }

    /// <summary>Lists one supported kind of k3s resource, optionally within a namespace.</summary>
    public async Task<string> ListK8sResourcesAsync(string kind, string? ns, CancellationToken ct)
    {
        var normalized = RequireValue(kind, "kind").ToLowerInvariant();
        object resources = normalized switch
        {
            "pod" or "pods" => await kubernetes.GetPodsAsync(ns, ct).ConfigureAwait(false),
            "deployment" or "deployments" => await kubernetes.GetDeploymentsAsync(ns, ct).ConfigureAwait(false),
            "service" or "services" => await kubernetes.GetServicesAsync(ns, ct).ConfigureAwait(false),
            "ingress" or "ingresses" => await kubernetes.GetIngressesAsync(ns, ct).ConfigureAwait(false),
            "pvc" or "pvcs" or "persistentvolumeclaims" => await kubernetes.GetPvcsAsync(ns, ct).ConfigureAwait(false),
            "configmap" or "configmaps" => await kubernetes.GetConfigMapsAsync(ns, ct).ConfigureAwait(false),
            "secret" or "secrets" => await kubernetes.GetSecretsAsync(ns, ct).ConfigureAwait(false),
            "job" or "jobs" => await kubernetes.GetJobsAsync(ns, ct).ConfigureAwait(false),
            "cronjob" or "cronjobs" => await kubernetes.GetCronJobsAsync(ns, ct).ConfigureAwait(false),
            "namespace" or "namespaces" => await kubernetes.GetNamespacesAsync(ct).ConfigureAwait(false),
            _ => throw new InvalidOperationException($"Unsupported k3s resource kind '{kind}'."),
        };
        return JsonSerializer.Serialize(resources, JsonOptions);
    }

    /// <summary>Reads a bounded tail of logs for one k3s pod.</summary>
    public async Task<string> GetK8sLogsAsync(string ns, string name, int tail, CancellationToken ct) =>
        Summarize(await kubernetes.GetPodLogsAsync(ns, RequireValue(name, "pod"), Math.Clamp(tail, 1, 1000), ct).ConfigureAwait(false));

    /// <summary>Applies a Kubernetes manifest through the app's Kubernetes service.</summary>
    public async Task<string> ApplyYamlAsync(string yaml, CancellationToken ct) =>
        Summarize(await kubernetes.ApplyManifestAsync(RequireValue(yaml, "yaml"), ct).ConfigureAwait(false));

    /// <summary>Scales one k3s deployment to a bounded replica count.</summary>
    public async Task<string> ScaleDeploymentAsync(string ns, string name, int replicas, CancellationToken ct) =>
        Summarize(await kubernetes.ScaleDeploymentAsync(ns, RequireValue(name, "deployment"), Math.Clamp(replicas, 0, 100), ct).ConfigureAwait(false));

    /// <summary>Requests a rollout restart for one k3s deployment.</summary>
    public async Task<string> RestartDeploymentAsync(string ns, string name, CancellationToken ct) =>
        Summarize(await kubernetes.RestartDeploymentAsync(ns, RequireValue(name, "deployment"), ct).ConfigureAwait(false));

    /// <summary>Deletes one Kubernetes resource after the assistant's Kubernetes permission gate approves it.</summary>
    public async Task<string> DeleteResourceAsync(string kind, string ns, string name, CancellationToken ct) =>
        Summarize(await kubernetes.DeleteResourceAsync(RequireValue(kind, "kind"), ns, RequireValue(name, "resource"), ct).ConfigureAwait(false));

    /// <summary>Starts the app-managed k3s service inside WSL.</summary>
    public async Task<string> ClusterStartAsync(CancellationToken ct) =>
        Summarize(await kubernetes.StartAsync(ct).ConfigureAwait(false));

    /// <summary>Stops the app-managed k3s service inside WSL.</summary>
    public async Task<string> ClusterStopAsync(CancellationToken ct) =>
        Summarize(await kubernetes.StopAsync(ct).ConfigureAwait(false));

    private string TemplateList() => string.Join(", ", templates.Templates.Select(t => t.Id).Take(40));

    /// <summary>Saved projects, tolerating an unreadable store rather than failing the whole turn.</summary>
    private int SavedComposeProjectCount()
    {
        try
        {
            return composeStore.GetAll().Count;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Unknown means "offer them": withholding a tool the user may need is worse than the bytes.
            return 1;
        }
    }

    private static AiToolDefinition Tool(string name, string description) => new()
    {
        Name = name,
        Description = description,
        JsonSchemaParameters = ArgumentSchema(name),
    };

    private static string ObjectSchema(params (string Name, string Type, string Description)[] properties)
    {
        var props = string.Join(",", properties.Select(p => $"\"{p.Name}\":{{\"type\":\"{p.Type}\",\"description\":{JsonSerializer.Serialize(string.IsNullOrEmpty(p.Description) ? FieldDescription(p.Name) : p.Description)}{(p.Name == "tail" ? ",\"minimum\":1,\"maximum\":1000" : p.Name == "replicas" ? ",\"minimum\":0,\"maximum\":100" : "")}}}"));
        var required = string.Join(",", properties.Where(p => !p.Name.Equals("namespace", StringComparison.OrdinalIgnoreCase) && !p.Name.Equals("tail", StringComparison.OrdinalIgnoreCase)).Select(p => JsonSerializer.Serialize(p.Name)));
        return $$"""{"type":"object","properties":{ {{props}} },"required":[{{required}}],"additionalProperties":false}""";
    }

    private static string FieldDescription(string name) => name switch
    {
        "id" => "Container id or name",
        "tail" => "Number of log lines (1-1000); defaults to 200",
        "reference" => "Image reference, e.g. nginx:alpine",
        "idOrName" => "Template id or name, e.g. wordpress",
        "registry" => "Configured registry name or host",
        "repository" => "Repository/image name within the registry, e.g. team/myapp",
        "namespace" => "Optional namespace; defaults depend on the resource operation",
        "replicas" => "Replica count (0-100)",
        "kind" => "pods/deployments/services/ingresses/pvc/configmaps/secrets/jobs/cronjobs/namespaces; singular aliases accepted",
        "yaml" => "Complete Kubernetes YAML manifest",
        _ => "Resource name",
    };

    private static string DeployComposeSchema() =>
        "{\"type\":\"object\",\"properties\":{" +
        "\"yaml\":{\"type\":\"string\",\"description\":\"Complete Compose YAML, not shell. Shared explicit review required; blocked settings cannot be ignored. Echoed YAML is withheld.\"}," +
        "\"projectName\":{\"type\":\"string\",\"description\":\"Optional project name; defaults to the compose 'name' or 'ai-compose'.\"}" +
        "},\"required\":[\"yaml\"],\"additionalProperties\":false}";

    private static string BulkContainerSchema(bool includeOnlyRunning)
    {
        var onlyRunning = includeOnlyRunning
            ? "\"onlyRunning\":{\"type\":\"boolean\",\"description\":\"If true (default) only running containers are affected; if false, stopped containers too.\"},"
            : string.Empty;
        return "{\"type\":\"object\",\"properties\":{" +
               onlyRunning +
               "\"scope\":{\"type\":\"string\",\"enum\":[\"all\"],\"description\":\"Explicit all-container intent. Cannot be combined with filters.\"}," +
               "\"namePrefix\":{\"type\":\"string\",\"minLength\":1,\"description\":\"Only affect containers whose name starts with this nonblank value.\"}," +
               "\"nameContains\":{\"type\":\"string\",\"minLength\":1,\"description\":\"Only affect containers whose name contains this nonblank substring.\"}" +
               "},\"required\":[],\"additionalProperties\":false," +
               "\"oneOf\":[{\"required\":[\"scope\"],\"not\":{\"anyOf\":[{\"required\":[\"namePrefix\"]},{\"required\":[\"nameContains\"]}]}}," +
               "{\"not\":{\"required\":[\"scope\"]},\"anyOf\":[{\"required\":[\"namePrefix\"]},{\"required\":[\"nameContains\"]}]}]}";
    }

    private static string RunContainerSchema() => """
        {
          "type": "object",
          "properties": {
            "image": { "type": "string", "description": "Image reference" },
            "name": { "type": "string" },
            "command": { "type": "string" },
            "entrypoint": { "type": "string" },
            "ports": { "type": "array", "items": { "type": "string" }, "description": "host:container[/proto]" },
            "environment": { "type": "array", "items": { "type": "string" }, "description": "KEY=VALUE" },
            "volumes": { "type": "array", "items": { "type": "string" }, "description": "source:destination" },
            "labels": { "type": "array", "items": { "type": "string" }, "description": "KEY=VALUE" },
            "networks": { "type": "array", "items": { "type": "string" }, "description": "first is primary" },
            "aliases": { "type": "array", "items": { "type": "string" }, "description": "hostname aliases" },
            "dns": { "type": "array", "items": { "type": "string" } },
            "dnsSearch": { "type": "array", "items": { "type": "string" } },
            "dnsOptions": { "type": "array", "items": { "type": "string" } },
            "tmpfs": { "type": "array", "items": { "type": "string" } },
            "ulimits": { "type": "array", "items": { "type": "string" }, "description": "name=soft[:hard]" },
            "gpus": { "type": "boolean", "description": "request all GPUs" },
            "removeOnExit": { "type": "boolean" },
            "user": { "type": "string" },
            "workingDir": { "type": "string" },
            "hostname": { "type": "string" },
            "domainname": { "type": "string" },
            "cpuLimit": { "type": "string", "description": "CPU limit, e.g. 1.5" },
            "memoryLimit": { "type": "string", "description": "Memory limit, e.g. 512M" },
            "shmSize": { "type": "string", "description": "/dev/shm size, e.g. 64M" },
            "stopSignal": { "type": "string" }
          },
          "required": ["image"],
          "additionalProperties": false
        }
        """;

    private async Task<AssistantResolvedToolCall> ResolveRunContainerAsync(
        AiToolCall call, JsonElement args, CancellationToken ct)
    {
        var options = new RunContainerOptions
        {
            Image = StringArg(args, "image"),
            Name = OptionalStringArg(args, "name"),
            Command = OptionalStringArg(args, "command"),
            Entrypoint = OptionalStringArg(args, "entrypoint"),
            AllGpus = BoolArg(args, "gpus", false),
            RemoveOnExit = BoolArg(args, "removeOnExit", false),
            User = OptionalStringArg(args, "user"),
            WorkingDir = OptionalStringArg(args, "workingDir"),
            Hostname = OptionalStringArg(args, "hostname"),
            Domainname = OptionalStringArg(args, "domainname"),
            CpuLimit = OptionalStringArg(args, "cpuLimit"),
            MemoryLimit = OptionalStringArg(args, "memoryLimit"),
            ShmSize = OptionalStringArg(args, "shmSize"),
            StopSignal = OptionalStringArg(args, "stopSignal"),
        };
        AddStringArray(args, "ports", options.PortMappings);
        AddStringArray(args, "environment", options.EnvironmentVariables);
        AddStringArray(args, "volumes", options.Volumes);
        AddStringArray(args, "networks", options.Networks);
        AddStringArray(args, "aliases", options.Aliases);
        AddStringArray(args, "dns", options.Dns);
        AddStringArray(args, "dnsSearch", options.DnsSearch);
        AddStringArray(args, "dnsOptions", options.DnsOptions);
        AddStringArray(args, "tmpfs", options.Tmpfs);
        AddStringArray(args, "ulimits", options.Ulimits);
        AddKeyValueArray(args, "labels", options.Labels);

        // Resolve conflicts BEFORE building the approval summary, so the user approves and the
        // activity log records the deployment that actually runs. Doing it inside the executor
        // meant approving "sqlserver, port 1433" and silently getting "sqlserver-2, port 1434".
        var adjustment = await new DeploymentConflictResolver(wslc).ResolveAsync(options, ct).ConfigureAwait(false);
        var summary = adjustment.Adjusted
            ? $"Run container {options.Image} as {options.Name}"
            : $"Run container {options.Image}";
        var details = adjustment.Adjusted
            ? adjustment.Summary + "\n" + JsonSerializer.Serialize(options, JsonOptions)
            : JsonSerializer.Serialize(options, JsonOptions);

        return Resolved(call, AssistantPermissionCategory.CreateRun, summary, details, token =>
            RunContainerAsync(options, adjustment, token));
    }

    private async Task<AssistantResolvedToolCall> ResolveStopAllAsync(AiToolCall call, string? namePrefix, string? nameContains, CancellationToken ct)
    {
        return await ResolveBulkAsync(call, true, namePrefix, nameContains, ct).ConfigureAwait(false);
    }

    private async Task<AssistantResolvedToolCall> ResolveRemoveAllAsync(AiToolCall call, bool onlyRunning, string? namePrefix, string? nameContains, CancellationToken ct)
    {
        return await ResolveBulkAsync(call, onlyRunning, namePrefix, nameContains, ct).ConfigureAwait(false);
    }

    private async Task<AssistantResolvedToolCall> ResolveBulkAsync(
        AiToolCall call, bool onlyRunning, string? namePrefix, string? nameContains, CancellationToken ct)
    {
        var inventory = await wslc.ListContainersAsync(all: true, ct).ConfigureAwait(false);
        var targets = inventory.Where(c => !onlyRunning || c.State.IsRunning())
            .Where(c => MatchesNameFilter(c.Name, namePrefix, nameContains))
            .Select(CaptureTarget).ToArray();
        if (targets.Select(t => t.Id).Distinct(StringComparer.Ordinal).Count() != targets.Length)
            throw new InvalidOperationException("Container inventory has ambiguous IDs; no action was prepared.");
        var remove = call.Name == "remove_all_containers";
        return Resolved(call, remove ? AssistantPermissionCategory.Destructive : AssistantPermissionCategory.Lifecycle,
            DescribeBulkScope(remove ? "Remove" : "Stop", onlyRunning ? "running containers" : "containers", namePrefix, nameContains),
            BulkTargetDetails(targets), token => ExecuteTargetsAsync(call.Name, targets, onlyRunning, token));
    }

    private async Task<AssistantResolvedToolCall> ResolveContainerAsync(AiToolCall call, string id, CancellationToken ct)
    {
        var inventory = await wslc.ListContainersAsync(all: true, ct).ConfigureAwait(false);
        var resolvedId = ContainerIdentity.ResolveId(inventory.Select(c => c.Id), id);
        // The engine reports names both bare and with Docker's leading slash - its own conflict
        // messages say "/sqlserver" - so accept either form rather than failing to find the target.
        var wanted = (id ?? string.Empty).Trim().TrimStart('/');
        var matches = inventory.Where(c => string.Equals(c.Id, resolvedId, StringComparison.Ordinal) ||
            string.Equals((c.Name ?? string.Empty).TrimStart('/'), wanted, StringComparison.Ordinal)).ToArray();
        if (matches.Length != 1)
            throw new InvalidOperationException("Container target is missing or ambiguous; no action was prepared.");
        var target = CaptureTarget(matches[0]);
        return Resolved(call, call.Name == "remove_container" ? AssistantPermissionCategory.Destructive : AssistantPermissionCategory.Lifecycle,
            $"{call.Name}: {target.Name} ({target.Id})", BulkTargetDetails([target]),
            token => ExecuteTargetsAsync(call.Name, [target], call.Name == "stop_container", token));
    }

    // Copy values, never retain mutable inventory rows or re-run name filters after approval.
    private sealed record ContainerTarget(string Id, string Name, string Image, long CreatedAt, bool CreatedAtKnown);
    private sealed record TargetOutcome(string Id, string Name, string Status, string Detail);

    private static ContainerTarget CaptureTarget(ContainerInfo container)
    {
        if (string.IsNullOrWhiteSpace(container.Id))
            throw new InvalidOperationException("Container has no stable ID; no action was prepared.");
        return new(container.Id, container.Name, container.Image, container.CreatedAt, container.CreatedAtKnown);
    }

    private async Task<string> ExecuteTargetsAsync(string tool, ContainerTarget[] targets, bool onlyRunning, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var outcomes = new List<TargetOutcome>();
        var cancelled = false;
        for (var index = 0; index < targets.Length; index++)
        {
            var target = targets[index];
            var mutationStarted = false;
            try
            {
                ct.ThrowIfCancellationRequested();
                var inventory = await wslc.ListContainersAsync(all: true, ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                var matches = inventory.Where(c => string.Equals(c.Id, target.Id, StringComparison.Ordinal)).ToArray();
                if (matches.Length != 1 || CaptureTarget(matches[0]) != target ||
                    (onlyRunning && !matches[0].State.IsRunning()))
                {
                    outcomes.Add(new(target.Id, target.Name, "skipped", "Target missing, ambiguous, identity changed, or no longer running; fresh approval required."));
                    continue;
                }

                ct.ThrowIfCancellationRequested();
                mutationStarted = true;
                var result = tool switch
                {
                    "start_container" => await wslc.StartContainerAsync(target.Id, ct).ConfigureAwait(false),
                    "restart_container" => await wslc.RestartContainerAsync(target.Id, ct).ConfigureAwait(false),
                    "stop_container" or "stop_all_containers" => await wslc.StopContainerAsync(target.Id, ct).ConfigureAwait(false),
                    "remove_container" or "remove_all_containers" => await wslc.RemoveContainerAsync(target.Id, force: true, ct).ConfigureAwait(false),
                    _ => throw new InvalidOperationException("Unsupported container mutation."),
                };
                outcomes.Add(new(target.Id, target.Name, result.Success ? "succeeded" : "failed", Summarize(result)));
            }
            catch (OperationCanceledException)
            {
                if (outcomes.Count == 0 && !mutationStarted)
                    throw;
                cancelled = true;
                outcomes.Add(new(target.Id, target.Name, mutationStarted ? "unknown" : "not_run",
                    mutationStarted ? "Cancelled during mutation; outcome unknown. Inspect before any retry." : "Cancelled before mutation."));
                for (var remaining = index + 1; remaining < targets.Length; remaining++)
                    outcomes.Add(new(targets[remaining].Id, targets[remaining].Name, "not_run", "Cancelled; not attempted."));
                break;
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or
                System.ComponentModel.Win32Exception or JsonException or TimeoutException)
            {
                // Preserve completed outcomes and stop: an exception is not evidence that a mutation failed atomically.
                outcomes.Add(new(target.Id, target.Name, mutationStarted ? "unknown" : "not_run",
                    $"Execution stopped: {ex.Message}. No automatic retry."));
                for (var remaining = index + 1; remaining < targets.Length; remaining++)
                    outcomes.Add(new(targets[remaining].Id, targets[remaining].Name, "not_run", "Stopped after an execution or inventory error."));
                break;
            }
        }
        var status = cancelled ? "cancelled" : outcomes.Count == 0 ? "no_targets" :
            outcomes.All(o => o.Status == "succeeded") ? "succeeded" :
            outcomes.Any(o => o.Status == "succeeded") ? "partial" : "failed";
        return AiTextSanitizer.Sanitize(JsonSerializer.Serialize(new { status, outcomes }, JsonOptions));
    }

    private static string DescribeBulkScope(string verb, string scope, string? namePrefix, string? nameContains)
    {
        if (!string.IsNullOrWhiteSpace(namePrefix))
        {
            return $"{verb} {scope} named \"{namePrefix.Trim()}*\"" +
                (nameContains is null ? "" : $" containing \"{nameContains.Trim()}\"");
        }

        if (!string.IsNullOrWhiteSpace(nameContains))
        {
            return $"{verb} {scope} containing \"{nameContains.Trim()}\"";
        }

        return $"{verb} all {scope}";
    }

    private static string BulkTargetDetails(IReadOnlyList<ContainerTarget> targets) =>
        targets.Count == 0
            ? "No matching containers."
            : "Targets:\n" + string.Join(Environment.NewLine, targets.Select(t =>
                $"{t.Name} (ID: {t.Id}, image: {t.Image}, created: {DescribeCreated(t)})"));

    /// <summary>
    /// The creation time for display. The engine reports Unix seconds, and this text is read by a
    /// person — in the approval prompt and afterwards in the activity timeline — so a raw epoch
    /// tells them nothing about the container they are being asked to approve an action on.
    /// Never throws: this only describes an action, and must not be able to fail one.
    /// </summary>
    private static string DescribeCreated(ContainerTarget target)
    {
        if (!target.CreatedAtKnown)
            return "unknown";
        try
        {
            return DateTimeOffset.FromUnixTimeSeconds(target.CreatedAt).ToLocalTime()
                .ToString("g", System.Globalization.CultureInfo.CurrentCulture);
        }
        catch (ArgumentOutOfRangeException)
        {
            return "unknown";
        }
    }

    private static AssistantResolvedToolCall Resolved(
        AiToolCall call,
        AssistantPermissionCategory category,
        string summary,
        string details,
        Func<CancellationToken, Task<string>> execute) =>
        new(call, category, AiTextSanitizer.Sanitize(summary), AiTextSanitizer.Sanitize(details),
            async token => AiTextSanitizer.Sanitize(await execute(token).ConfigureAwait(false)));

    private static string ArgumentSchema(string tool) => tool switch
    {
        "list_containers" or "list_images" or "list_volumes" or "list_networks" or "engine_status" or
            "engine_system_info" or
            "engine_capabilities" or "get_health_observations" or "get_volume_usage" or
            "list_compose_projects" or "k8s_status" or "cluster_start" or "cluster_stop" =>
            """{"type":"object","properties":{},"additionalProperties":false}""",
        "inspect_container" or "start_container" or "stop_container" or "restart_container" or "remove_container" =>
            ObjectSchema(("id", "string", "")),
        "get_container_logs" => ObjectSchema(("id", "string", ""), ("tail", "integer", "")),
        "pull_image" => ObjectSchema(("reference", "string", "")),
        "deploy_template" => ObjectSchema(("idOrName", "string", "Existing template ID/name; catalog changes invalidate approval.")),
        "start_compose_project" or "stop_compose_project" or "restart_compose_project" or "down_compose_project" =>
            ObjectSchema(("projectName", "string", "Exact name from list_compose_projects; no scope expansion.")),
        "create_volume" or "remove_volume" or "create_network" or "remove_network" => ObjectSchema(("name", "string", "")),
        "list_registry_repositories" => ObjectSchema(("registry", "string", "")),
        "list_registry_tags" => ObjectSchema(("registry", "string", ""), ("repository", "string", "")),
        "list_k8s_resources" => ObjectSchema(("kind", "string", ""), ("namespace", "string", "")),
        "get_k8s_logs" => ObjectSchema(("namespace", "string", ""), ("name", "string", ""), ("tail", "integer", "")),
        "apply_yaml" => ObjectSchema(("yaml", "string", "")),
        "scale_deployment" => ObjectSchema(("namespace", "string", ""), ("name", "string", ""), ("replicas", "integer", "")),
        "restart_deployment" => ObjectSchema(("namespace", "string", ""), ("name", "string", "")),
        "delete_resource" => ObjectSchema(("kind", "string", ""), ("namespace", "string", ""), ("name", "string", "")),
        "run_container" => RunContainerSchema(),
        "deploy_compose" => DeployComposeSchema(),
        "stop_all_containers" => BulkContainerSchema(false),
        "remove_all_containers" => BulkContainerSchema(true),
        _ => throw new InvalidOperationException($"Tool '{tool}' is not allowed."),
    };

    private static JsonElement ValidateArgs(AiToolCall call)
    {
        using var schemaDocument = JsonDocument.Parse(ArgumentSchema(call.Name));
        JsonElement args;
        try
        {
            using var doc = JsonDocument.Parse(call.ArgumentsJson);
            args = doc.RootElement.Clone();
        }
        catch (JsonException ex)
        {
            throw new AssistantArgumentException("Invalid tool arguments: a valid JSON object is required.", ex);
        }

        if (args.ValueKind != JsonValueKind.Object)
            throw new AssistantArgumentException("Invalid tool arguments: a JSON object is required.");
        var schema = schemaDocument.RootElement;
        var properties = schema.GetProperty("properties");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in args.EnumerateObject())
        {
            if (!seen.Add(field.Name) || !properties.TryGetProperty(field.Name, out var property))
            {
                // Name the fields that would have worked. A bare "unsupported field" tells the model
                // nothing it can act on, so it tends to retry the same shape; listing the schema
                // lets it correct itself on the next step instead of dead-ending the turn.
                var accepted = properties.EnumerateObject().Select(p => p.Name).ToArray();
                throw new AssistantArgumentException(
                    $"Invalid tool arguments: unsupported or duplicate field '{field.Name}'. " +
                    (accepted.Length == 0
                        ? $"'{call.Name}' takes no arguments."
                        : $"'{call.Name}' accepts only: {string.Join(", ", accepted)}. Call it again using just those fields."));
            }
            var valid = property.GetProperty("type").GetString() switch
            {
                "string" => field.Value.ValueKind == JsonValueKind.String &&
                    (!string.IsNullOrWhiteSpace(field.Value.GetString()) ||
                        (call.Name == "delete_resource" && field.Name == "namespace" && field.Value.GetString() == "")),
                "boolean" => field.Value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                "integer" => field.Value.ValueKind == JsonValueKind.Number && field.Value.TryGetInt32(out var number) &&
                    (!property.TryGetProperty("minimum", out var min) || number >= min.GetInt32()) &&
                    (!property.TryGetProperty("maximum", out var max) || number <= max.GetInt32()),
                "array" => field.Value.ValueKind == JsonValueKind.Array &&
                    field.Value.EnumerateArray().All(item => item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString())),
                _ => false,
            };
            if (!valid)
            {
                var expected = property.GetProperty("type").GetString();
                throw new AssistantArgumentException(
                    $"Invalid tool arguments: field '{field.Name}' must be a non-empty {expected} within range. " +
                    $"Call '{call.Name}' again with a corrected '{field.Name}'.");
            }
        }
        if (schema.TryGetProperty("required", out var required))
            foreach (var field in required.EnumerateArray())
                if (!seen.Contains(field.GetString()!))
                    throw new AssistantArgumentException(
                        $"Invalid tool arguments: required field '{field.GetString()}' is missing. " +
                        $"'{call.Name}' requires: {string.Join(", ", required.EnumerateArray().Select(r => r.GetString()))}.");

        if (call.Name is "stop_all_containers" or "remove_all_containers")
        {
            var hasScope = seen.Contains("scope");
            var hasFilter = seen.Contains("namePrefix") || seen.Contains("nameContains");
            if (hasScope == hasFilter || (hasScope && args.GetProperty("scope").GetString() != "all"))
                throw new InvalidOperationException("Invalid bulk scope: specify nonblank name filters OR scope=\"all\", never both.");
        }
        if (seen.Contains("kind") && !SupportedResourceKinds.Contains(StringArg(args, "kind").ToLowerInvariant()))
            throw new AssistantArgumentException("Invalid tool arguments: unsupported Kubernetes resource kind.");
        if (call.Name == "run_container")
            ValidateRunArguments(args);
        return args;
    }

    private static readonly HashSet<string> SupportedResourceKinds = new(StringComparer.Ordinal)
    {
        "pod", "pods", "deployment", "deployments", "service", "services", "ingress", "ingresses",
        "pvc", "pvcs", "persistentvolumeclaims", "configmap", "configmaps", "secret", "secrets",
        "job", "jobs", "cronjob", "cronjobs", "namespace", "namespaces",
    };

    private static void ValidateRunArguments(JsonElement args)
    {
        foreach (var name in new[] { "environment", "labels" })
        {
            if (!args.TryGetProperty(name, out var items))
                continue;
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in items.EnumerateArray())
            {
                var text = item.GetString()!;
                var separator = text.IndexOf('=');
                if (separator <= 0 || string.IsNullOrWhiteSpace(text[..separator]) || !keys.Add(text[..separator].Trim()))
                    throw new AssistantArgumentException($"Invalid tool arguments: '{name}' requires unique nonblank KEY=VALUE entries.");
            }
        }
        if (args.TryGetProperty("cpuLimit", out var cpu) &&
            (!decimal.TryParse(cpu.GetString(), System.Globalization.NumberStyles.AllowDecimalPoint,
                System.Globalization.CultureInfo.InvariantCulture, out var value) || value <= 0))
            throw new AssistantArgumentException("Invalid tool arguments: cpuLimit must be a positive decimal.");
    }

    private static string StringArg(JsonElement args, string name)
    {
        var value = OptionalStringArg(args, name);
        return RequireValue(value ?? string.Empty, name);
    }

    private static string? OptionalStringArg(JsonElement args, string name) =>
        args.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static int IntArg(JsonElement args, string name, int fallback) =>
        args.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var n)
            ? n
            : fallback;

    private static bool BoolArg(JsonElement args, string name, bool fallback) =>
        args.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean()
            : fallback;

    private static void AddStringArray(JsonElement args, string name, List<string> target)
    {
        if (!args.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
            {
                target.Add(item.GetString()!);
            }
        }
    }

    private static void AddKeyValueArray(JsonElement args, string name, Dictionary<string, string> target)
    {
        if (!args.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            var raw = item.GetString();
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            var separator = raw.IndexOf('=');
            var key = separator >= 0 ? raw[..separator].Trim() : raw.Trim();
            var val = separator >= 0 ? raw[(separator + 1)..].Trim() : string.Empty;
            if (!string.IsNullOrEmpty(key))
            {
                target[key] = val;
            }
        }
    }

    private static void ValidateRunOptions(RunContainerOptions options)
    {
        if (options is null || string.IsNullOrWhiteSpace(options.Image))
        {
            throw new InvalidOperationException("A container image is required.");
        }
    }

    private static string RequireValue(string value, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidOperationException($"A {name} value is required.");
        }

        return value.Trim();
    }

}
