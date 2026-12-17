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

using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using WslContainerDesktop.Models;

namespace WslContainerDesktop.Services;

/// <summary>Per-service outcome of a compose <c>up</c>.</summary>
public sealed record ComposeServiceResult(string Service, bool Success, string Detail, string? Warning = null)
{
    /// <summary>Replica ordinal for the service; one means the primary instance.</summary>
    public int InstanceIndex { get; init; } = 1;

    /// <summary>Stable key used in plans and results, including a <c>#N</c> suffix for replicas.</summary>
    public string InstanceKey => InstanceIndex == 1 ? Service : $"{Service}#{InstanceIndex}";

    /// <summary>Container id affected by the action, when known and safe for internal callers.</summary>
    public string? ContainerId { get; init; }

    /// <summary>Planned or completed action for this service instance.</summary>
    public ComposeServiceAction Action { get; init; }

    /// <summary>High-level outcome used by review and assistant summaries.</summary>
    public ComposeInstanceOutcome? Outcome { get; init; }
}

/// <summary>High-level lifecycle outcomes for one Compose service instance.</summary>
public enum ComposeInstanceOutcome { Started, Reused, Skipped, Failed, Cancelled, Stopped, Removed }

/// <summary>Aggregate result of bringing a compose project up.</summary>
public sealed class ComposeUpResult
{
    /// <summary>Per-service instance results in execution order.</summary>
    public IReadOnlyList<ComposeServiceResult> Services { get; init; } = Array.Empty<ComposeServiceResult>();
    /// <summary>Plan that was applied or rejected, useful for UI refresh and review details.</summary>
    public ComposeReconciliationPlan? Plan { get; init; }
    /// <summary>True when the operation stopped because cancellation was observed.</summary>
    public bool IsCancelled { get; init; }

    /// <summary>True when the operation was not cancelled and every service result succeeded.</summary>
    public bool AllSucceeded => !IsCancelled && Services.All(s => s.Success);

    /// <summary>Number of successful results that created, started, restarted or reused running work.</summary>
    public int Started => Services.Count(s => s.Success && s.Action is
        ComposeServiceAction.Start or ComposeServiceAction.Create or ComposeServiceAction.Recreate or ComposeServiceAction.Restart);

    /// <summary>Warnings annotated with service instance keys for display.</summary>
    public IReadOnlyList<string> Warnings => Services.Where(s => s.Warning is not null)
        .Select(s => $"{s.InstanceKey}: {s.Warning}").ToList();
}

/// <summary>
/// The desktop app's compose orchestration layer ("desktop-as-daemon"). It runs each service as a
/// labelled <c>wslc</c> container in <c>depends_on</c> order, gates <c>service_healthy</c>
/// dependencies on a health probe, and enrolls services with a health check into the existing
/// <see cref="HealthWatchdog"/> so their restart policy is enforced while the app runs.
///
/// <para><b>Requires the app to be running:</b> restart and app-owned health enforcement is performed
/// in-process (there is no background daemon), so it pauses when the app is closed and resumes via
/// <see cref="ReconcileAsync"/> on the next launch.</para>
/// </summary>
public sealed partial class ComposeProjectSupervisor
{
    private readonly IWslcService _wslc;
    private readonly IComposeProjectStore _store;
    private readonly ISettingsService _settings;
    private readonly ILogger<ComposeProjectSupervisor> _logger;
    private readonly IAppHealthObservationSource _health;
    private readonly StatusMonitor _monitor;
    private readonly RestartSuppressionState? _suppression;
    private readonly IWslcCapabilitiesService _capabilities;
    private readonly ComposeNetworkOrchestrator _networks;
    private readonly IComposeReviewPresenter? _reviewPresenter;
    private readonly IWslPolicyService _policy;
    private readonly TimeProvider _reviewClock;
    private readonly string? _stagingRoot;
    private readonly WslcSessionContext? _sessionContext;
    private readonly LegacyPolicyOwnershipStore? _legacyOwners;
    private readonly SemaphoreSlim _lifecycleGate;
    private readonly Func<IReadOnlyList<ContainerInfo>>? _scopedContainers;
    private readonly RegistryAuthRefresher? _authRefresher;
    /// <summary>Warnings from startup reconciliation, shown so users know what needs manual review.</summary>
    public IReadOnlyList<string> ReconciliationWarnings { get; private set; } = Array.Empty<string>();
    /// <summary>Raised after startup reconciliation updates its warnings.</summary>
    public event EventHandler? ReconciliationChanged;

    /// <summary>How long to wait for a <c>service_healthy</c> dependency before starting dependents.</summary>
    private static readonly TimeSpan HealthyWaitTimeout = TimeSpan.FromSeconds(90);

    /// <summary>Creates the Compose supervisor and wires engine, store, watchdog and review collaborators.</summary>
    public ComposeProjectSupervisor(
        IWslcService wslc,
        IComposeProjectStore store,
        ISettingsService settings,
        ILogger<ComposeProjectSupervisor> logger,
        IWslcCapabilitiesService capabilities,
        IAppHealthObservationSource health,
        StatusMonitor monitor,
        RestartSuppressionState? suppression = null,
        IComposeReviewPresenter? reviewPresenter = null,
        TimeProvider? reviewClock = null,
        IWslPolicyService? policy = null,
        string? stagingRoot = null,
        WslcSessionContext? sessionContext = null,
        LegacyPolicyOwnershipStore? legacyOwners = null,
        SemaphoreSlim? lifecycleGate = null,
        Func<IReadOnlyList<ContainerInfo>>? scopedContainers = null,
        RegistryAuthRefresher? authRefresher = null)
    {
        _stagingRoot = stagingRoot;
        _sessionContext = sessionContext;
        _legacyOwners = legacyOwners;
        _lifecycleGate = lifecycleGate ?? new SemaphoreSlim(1, 1);
        _scopedContainers = scopedContainers;
        _authRefresher = authRefresher;
        _wslc = wslc;
        _store = store;
        _settings = settings;
        _logger = logger;
        _capabilities = capabilities;
        _health = health;
        _monitor = monitor;
        _suppression = suppression;
        _reviewPresenter = reviewPresenter;
        _reviewClock = reviewClock ?? TimeProvider.System;
        _policy = policy ?? AllowAllWslPolicyService.Instance;
        _networks = new ComposeNetworkOrchestrator(wslc, logger, suppression, CurrentAutomationOwner);
    }

    internal ComposeProjectSupervisor ForSession(IWslcService client, WslcSessionContext context,
        IAppHealthObservationSource health, Func<IReadOnlyList<ContainerInfo>> observedContainers) =>
        new(client, _store, _settings, _logger, _capabilities, health, _monitor, _suppression,
            _reviewPresenter, _reviewClock, _policy, _stagingRoot, context, _legacyOwners,
            _lifecycleGate, observedContainers, _authRefresher);

    /// <summary>Fallback policy used in tests/older wiring when no enterprise WSL policy service is registered.</summary>
    private sealed class AllowAllWslPolicyService : IWslPolicyService
    {
        /// <summary>Singleton fallback instance because this service has no mutable state.</summary>
        public static readonly AllowAllWslPolicyService Instance = new();

        /// <inheritdoc/>
        public WslPolicySnapshot GetPolicy() =>
            new(true, true, new WslRegistryAllowlist(WslRegistryAllowlistState.Unrestricted, []));
    }

    /// <summary>
    /// Applies a resolved project non-disruptively: keeps unchanged running instances, starts
    /// stopped instances and selectively recreates changes, with dependency readiness gates.
    /// </summary>
    public Task<ComposeUpResult> UpAsync(ComposeProject project, CancellationToken ct = default) =>
        UpAsync(project, new ComposeOperationRequest(), ct);

    /// <summary>Applies a project using an explicit operation request, usually including profile or replica choices.</summary>
    public Task<ComposeUpResult> UpAsync(ComposeProject project, ComposeOperationRequest request,
        CancellationToken ct = default) => UpAsync(project, request, null, ct);

    /// <summary>Reviews and creates a project only if no saved project has claimed its name.</summary>
    public async Task<ComposeUpResult> UpNewAsync(ComposeProject project, CancellationToken ct = default)
    {
        var review = await PrepareReviewAsync(project, new ComposeOperationRequest(), ct, requireNew: true).ConfigureAwait(false);
        var confirmed = _reviewPresenter is not null &&
            await _reviewPresenter.ConfirmAsync(review.Preview, ct).ConfigureAwait(false);
        var result = (await ApplyReviewedAsync(review, confirmed, false, ct).ConfigureAwait(false)).ToUpResult();
        if (result.AllSucceeded)
            ClearReconciliationWarningsForProject(project.Name);
        return result;
    }

    /// <summary>Checkpoints successful actions before fallible local completion or later services.
    /// The observer must not re-enter lifecycle operations; errors abort after local completion.</summary>
    internal async Task<ComposeUpResult> UpAsync(ComposeProject project, ComposeOperationRequest request,
        Action<ComposeServiceResult>? onServiceSucceeded, CancellationToken ct)
    {
        if (request.Operation != ComposeLifecycleOperation.Up)
            throw new ArgumentException("Up requires an Up operation.", nameof(request));
        var review = await PrepareReviewAsync(project, request, ct).ConfigureAwait(false);
        var confirmed = _reviewPresenter is not null &&
            await _reviewPresenter.ConfirmAsync(review.Preview, ct).ConfigureAwait(false);
        var result = (await ApplyReviewedAsync(review, confirmed, false, onServiceSucceeded, ct).ConfigureAwait(false)).ToUpResult();
        if (result.AllSucceeded)
            ClearReconciliationWarningsForProject(project.Name);
        return result;
    }

    /// <summary>Per-instance decision about native network startup, health ownership and compatibility warnings.</summary>
    private sealed record NetworkStartupPlan(bool Native, string? Warning,
        ComposePolicyOwner HealthOwner = ComposePolicyOwner.None, WslcCapabilitySupport? NetworkSupport = null);

    /// <summary>Determines whether a service can use native create/connect/start and who owns health checks.</summary>
    private async Task<NetworkStartupPlan> PreflightNetworkAsync(
        ComposeProject project, ComposeService service, CancellationToken ct)
    {
        var desired = service.Options.Clone();
        PrepareNetworkOptions(project, service, desired);
        var endpoints = desired.GetNetworkAttachments();
        foreach (var endpoint in endpoints)
        {
            endpoint.AddEndpointArguments(new List<string>());
        }

        string? warning = null;
        var capabilities = await _capabilities.GetAsync(ct).ConfigureAwait(false);
        var native = ComposeNetworkOrchestrator.SelectNative(desired, capabilities, out warning);
        var desiredHealth = service.Options.Health ?? service.Health?.DesiredHealth;
        var owner = service.Health is null ? ComposePolicyOwner.Engine : ComposePolicyOwner.Application;
        if (desiredHealth is not null)
        {
            var health = NativeHealthPolicy.Select(desiredHealth, capabilities, forCreate: native);
            owner = desiredHealth.IsDisabled ? ComposePolicyOwner.None :
                health.Native ? ComposePolicyOwner.Engine : ComposePolicyOwner.Application;
            warning = string.Join(" ", new[] { warning, health.Diagnostic }.Where(s => !string.IsNullOrWhiteSpace(s)));
        }
        return new(native, warning, owner, endpoints.Count > 1 ? WslcCapabilitySupport.Supported : null);
    }

    /// <summary>Container names whose restart policy the engine owns, so the app must not enroll them.</summary>
    private static HashSet<string> EngineOwnedNames(ComposeProject project, ComposeServicePlan entry) =>
        NativeRestartOf(project, entry) is null ? [] : [entry.ContainerName];

    /// <summary>The native restart value the instance's container has: new containers use the plan, existing ones their saved record.</summary>
    private static string? NativeRestartOf(ComposeProject project, ComposeServicePlan entry) =>
        entry.Action is ComposeServiceAction.Create or ComposeServiceAction.Recreate
            ? entry.NativeRestartPolicy
            : entry.NativeRestartPolicy ??
                (project.AppliedServices.TryGetValue(entry.InstanceKey, out var applied) ? applied.NativeRestartPolicy : null);

    /// <summary>
    /// Chooses the single restart owner for one instance. A new container uses native <c>--restart</c> when the
    /// engine supports it; an existing container keeps the owner it was created with, so no project is silently migrated.
    /// </summary>
    private async Task<(ComposePolicyOwner Owner, string? Native, string? Diagnostic)> DecideRestartAsync(
        ComposeProject project, ComposeServicePlan entry, bool nativeNetworks, CancellationToken ct)
    {
        var service = entry.Service;
        if (service.Restart == RestartPolicyKind.No)
            return (ComposePolicyOwner.None, null, null);
        if (entry.Action is not (ComposeServiceAction.Create or ComposeServiceAction.Recreate))
        {
            var existing = project.AppliedServices.TryGetValue(entry.InstanceKey, out var applied)
                ? applied.NativeRestartPolicy : null;
            return existing is null ? (ComposePolicyOwner.Application, null, null) : (ComposePolicyOwner.Engine, existing, null);
        }

        var capabilities = await _capabilities.GetAsync(ct).ConfigureAwait(false);
        var appAutoHeal = service.Health is { MaxRestarts: > 0 } && service.Health.DesiredHealth?.IsDisabled != true;
        var selection = NativeRestartPolicy.Select(service.Restart, service.RestartMaxRetries, capabilities,
            forCreate: nativeNetworks, appAutoHeal);
        return (selection.Native ? ComposePolicyOwner.Engine : ComposePolicyOwner.Application, selection.Argument, selection.Diagnostic);
    }

    /// <summary>Executes an already-reviewed up plan, checkpointing successful work as each instance completes.</summary>
    private async Task<ComposeUpResult> UpCoreAsync(ComposeProject project, long maximumStopVersion, CancellationToken ct,
        ComposeOperationRequest request, ComposeReconciliationPlan plan, Action<ComposeServiceResult>? onServiceSucceeded)
    {
        if (!plan.CanApply)
            return RejectedPlan(plan);
        var networkPlans = plan.Services.Where(entry => entry.Action != ComposeServiceAction.Remove &&
            !(entry.ContainerId is null && entry.Action == ComposeServiceAction.Keep)).ToDictionary(
                entry => entry.InstanceKey, entry => new NetworkStartupPlan(
                    entry.Backend == ComposeExecutionBackend.NativeCreateConnectStart,
                    entry.CompatibilityWarning, entry.HealthOwner, entry.NetworkSupport), StringComparer.Ordinal);

        // Finish the complete selected graph's fallible preparation before stopping any workload.
        // Backend/selection came from the freshly revalidated review. Image acquisition is the
        // explicitly reviewed conditional work; it may resolve a pull to destructive recreation.
        plan = await PrepareImagesAsync(project, plan, request, ct).ConfigureAwait(false);
        if (!plan.CanApply) return RejectedPlan(plan);
        var prepared = new Dictionary<string, RunContainerOptions>(StringComparer.Ordinal);
        foreach (var entry in plan.Services.Where(p => p.Action is ComposeServiceAction.Create or ComposeServiceAction.Recreate))
            prepared.Add(entry.InstanceKey, await PrepareRunAsync(project, entry, ct).ConfigureAwait(false));
        await ProvisionResourcesAsync(ResourcesForPlan(project, plan), ct).ConfigureAwait(false);
        _store.Save(project);

        var results = new List<ComposeServiceResult>();
        var startedContainers = new Dictionary<string, (string? Id, DateTimeOffset StartedAt)>(StringComparer.Ordinal);

        foreach (var entry in plan.Services)
        {
            var completionErrors = new List<Exception>();
            try
            {
                ct.ThrowIfCancellationRequested();
                var service = entry.Service;
                if (entry.Action == ComposeServiceAction.Remove)
                {
                    results.Add(await RemoveExcessAsync(project, entry, ct).ConfigureAwait(false));
                    continue;
                }
                if (entry.ContainerId is null && entry.Action == ComposeServiceAction.Keep)
                {
                    var absent = ProjectWithServices(project, [entry.Service]);
                    RemoveHealthChecks(absent);
                    RemoveRestartPolicies(absent);
                    project.AppliedServices.Remove(entry.InstanceKey);
                    _store.Save(project);
                    results.Add(new(service.Name, true, "Instance is already absent.")
                        { InstanceIndex = entry.InstanceIndex, Action = entry.Action, Outcome = ComposeInstanceOutcome.Skipped });
                    continue;
                }
                // Unchanged running dependents are retained even when another instance fails.
                if (entry.Action != ComposeServiceAction.Keep &&
                    !await DependenciesReadyAsync(project, entry, plan, startedContainers, ct).ConfigureAwait(false))
                {
                    results.Add(new(service.Name, false, "Not all required dependency instances satisfied readiness/completion.")
                        { InstanceIndex = entry.InstanceIndex, Action = ComposeServiceAction.Blocked, ContainerId = entry.ContainerId });
                    continue;
                }
                var result = entry.Action switch
                {
                    ComposeServiceAction.Keep => await ReuseExistingAsync(project, entry,
                        networkPlans[entry.InstanceKey].Warning, maximumStopVersion, ct).ConfigureAwait(false),
                    ComposeServiceAction.Start or ComposeServiceAction.Restart =>
                        await StartExistingAsync(project, entry, maximumStopVersion, ct).ConfigureAwait(false),
                    _ => await StartServiceAsync(project, service, maximumStopVersion, ct,
                        networkPlans[entry.InstanceKey], prepared[entry.InstanceKey], entry.ContainerId).ConfigureAwait(false),
                };
                result = result with { Action = entry.Action, InstanceIndex = entry.InstanceIndex };
                results.Add(result);
                if (result.Success)
                {
                    Complete(() => onServiceSucceeded?.Invoke(result));
                    startedContainers[entry.InstanceKey] = (result.ContainerId,
                        entry.Action == ComposeServiceAction.Keep ? DateTimeOffset.MinValue : DateTimeOffset.UtcNow);
                    var readyProject = ProjectWithServices(project, [service]);
                    Complete(() => SeedHealthChecks(readyProject));
                    Complete(() => SeedRestartPolicies(readyProject, EngineOwnedNames(project, entry)));
                    Complete(() => RecordApplied(project, entry, result.ContainerId!));
                    Complete(() =>
                    {
                        _monitor.RequestRefresh();
                        if (_scopedContainers is not null)
                            _monitor.RequestAutomationRefresh();
                    });
                }
            }
            catch (OperationCanceledException)
            {
                return CancelledResult(plan, results);
            }
            catch (Exception ex)
            {
                RecordFailedOutcome(results, entry, ex);
            }
            // Completion errors must abort siblings, not become recoverable per-instance failures.
            if (completionErrors.Count == 1)
                ExceptionDispatchInfo.Capture(completionErrors[0]).Throw();
            if (completionErrors.Count > 1)
                throw new AggregateException($"Could not finalize instance '{entry.InstanceKey}'.", completionErrors);

            void Complete(Action action)
            {
                try { action(); }
                catch (Exception ex) { completionErrors.Add(ex); }
            }
        }

        return new ComposeUpResult { Services = results, Plan = plan };
    }

    // Deliberate local policy: every replica must satisfy completion, not just the first exited
    // container observed by Docker Compose v2.39.4's isServiceCompleted. One early success must
    // never release a dependent while another replica is still running or has failed.
    private async Task<bool> DependenciesReadyAsync(ComposeProject project, ComposeServicePlan entry,
        ComposeReconciliationPlan plan, Dictionary<string, (string? Id, DateTimeOffset StartedAt)> started,
        CancellationToken ct, bool selectedOnly = false)
    {
        foreach (var dependency in ComposeReconciliationPlanner.Dependencies(entry.Service))
        {
            if (selectedOnly && !plan.Services.Any(p => p.Service.Name == dependency.ServiceName)) continue;
            var instances = plan.Services.Where(p => p.Service.Name == dependency.ServiceName &&
                p.Action != ComposeServiceAction.Remove &&
                !(p.Action == ComposeServiceAction.Keep && p.ContainerId is null)).ToList();
            var satisfied = instances.Count > 0;
            foreach (var instance in instances)
            {
                if (!started.TryGetValue(instance.InstanceKey, out var identity)) { satisfied = false; break; }
                satisfied = dependency.Condition switch
                {
                    DependencyCondition.ServiceHealthy => await WaitForHealthyAsync(project, instance.Service,
                        identity.Id, identity.StartedAt, ct).ConfigureAwait(false),
                    DependencyCondition.ServiceCompletedSuccessfully => await WaitForCompletedAsync(project,
                        instance.Service, identity.Id, ct).ConfigureAwait(false),
                    _ => true,
                };
                if (!satisfied) break;
            }
            if (!satisfied && dependency.Required) return false;
        }
        return true;
    }

    /// <summary>Projects cancellation into per-service results without hiding work that already completed.</summary>
    private static ComposeUpResult CancelledResult(ComposeReconciliationPlan plan, List<ComposeServiceResult> results) => new()
    {
        Plan = plan, IsCancelled = true,
        Services = results.Concat(plan.Services.Where(p => results.All(r => r.InstanceKey != p.InstanceKey))
            .Select(p => new ComposeServiceResult(p.Service.Name, false,
                "Cancelled or not attempted. An in-flight engine operation may have committed; refresh before retrying.")
                { InstanceIndex = p.InstanceIndex, Action = ComposeServiceAction.Blocked, ContainerId = p.ContainerId,
                    Outcome = ComposeInstanceOutcome.Cancelled })).ToArray(),
    };

    /// <summary>Replaces any partial result for an instance with a failure that preserves known container identity.</summary>
    private static void RecordFailedOutcome(List<ComposeServiceResult> results, ComposeServicePlan entry, Exception error)
    {
        var completed = results.FirstOrDefault(r => r.InstanceKey == entry.InstanceKey);
        results.RemoveAll(r => r.InstanceKey == entry.InstanceKey);
        results.Add(new(entry.Service.Name, false,
            completed?.Success == true ? $"Engine action completed, but follow-up failed: {error.Message}" : error.Message)
        {
            InstanceIndex = entry.InstanceIndex, Action = entry.Action,
            ContainerId = completed?.ContainerId ?? entry.ContainerId,
        });
    }

    /// <summary>Stops and removes an instance that is no longer desired by the plan.</summary>
    private async Task<ComposeServiceResult> RemoveExcessAsync(ComposeProject project, ComposeServicePlan entry, CancellationToken ct)
    {
        try
        {
            await RequireCurrentAsync(project, entry, ct).ConfigureAwait(false);
            _suppression?.Suppress(entry.ContainerName, CurrentAutomationOwner());
            if (project.AppliedServices.TryGetValue(entry.InstanceKey, out var saved))
            {
                saved.ManuallyStopped = true;
                _store.Save(project);
            }
            else RecordApplied(project, entry, entry.ContainerId!, manuallyStopped: true);
            SuspendSupervision(project, entry.Service);
            var stop = await _wslc.StopContainerAsync(entry.ContainerId!, entry.Service.StopGracePeriodSeconds,
                entry.Service.Options.StopSignal, ct).ConfigureAwait(false);
            if (!stop.Success) throw new InvalidOperationException(Summarize(stop));
            var remove = await _wslc.RemoveContainerAsync(entry.ContainerId!, force: true, ct).ConfigureAwait(false);
            if (!remove.Success) throw new InvalidOperationException(Summarize(remove));
            project.AppliedServices.Remove(entry.InstanceKey);
            _store.Save(project);
            _monitor.RequestRefresh();
            return new(entry.Service.Name, true, entry.Reason)
                { InstanceIndex = entry.InstanceIndex, Action = entry.Action, ContainerId = entry.ContainerId };
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            return new(entry.Service.Name, false, ex.Message)
                { InstanceIndex = entry.InstanceIndex, Action = entry.Action, ContainerId = entry.ContainerId };
        }
    }

    /// <summary>
    /// Profile predicate for enrolling selected service snapshots; selection itself belongs to the planner.
    /// </summary>
    private static bool IsServiceActive(ComposeProject project, ComposeService service) =>
        service.Profiles.Count == 0 ||
        project.ActiveProfiles.Contains("*", StringComparer.Ordinal) ||
        service.Profiles.Any(p => project.ActiveProfiles.Contains(p, StringComparer.Ordinal));

    /// <summary>
    /// Creates the project's declared networks and volumes before its services start. External
    /// resources must already exist. Only networks created by this project receive ownership labels.
    /// </summary>
    private async Task ProvisionResourcesAsync(ComposeProject project, CancellationToken ct)
    {
        var networkNames = (await _wslc.ListNetworksAsync(ct).ConfigureAwait(false))
            .Select(network => network.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var network in project.Networks.Where(n => !string.IsNullOrWhiteSpace(n.Name)))
        {
            if (networkNames.Contains(network.Name))
            {
                continue;
            }

            if (network.External)
            {
                throw new InvalidOperationException($"Required external network '{network.Name}' is missing.");
            }

            var labels = new Dictionary<string, string>(network.Labels, StringComparer.Ordinal)
            {
                [ComposeProject.ProjectLabel] = project.Name,
            };
            var created = await _wslc.CreateNetworkAsync(network.Name, network.Driver, network.DriverOpts, labels,
                network.Subnet, network.Gateway, network.IpRange, ct, network.Internal)
                .ConfigureAwait(false);
            if (created.Success)
            {
                networkNames.Add(network.Name);
                continue;
            }

            // A concurrent deployment can create the resource after the inventory read.
            networkNames = (await _wslc.ListNetworksAsync(ct).ConfigureAwait(false))
                .Select(existing => existing.Name).ToHashSet(StringComparer.Ordinal);
            if (!networkNames.Contains(network.Name))
                throw new InvalidOperationException($"Create network '{network.Name}': {created.ErrorText}");
            var raced = await _wslc.InspectNetworkAsync(network.Name, ct).ConfigureAwait(false);
            if (!raced.Success || !ResourceIsOwned(raced.StandardOutput, project.Name))
                throw new InvalidOperationException(
                    $"Network '{network.Name}' appeared during creation, but its ownership could not be verified.");
        }

        var volumeNames = (await _wslc.ListVolumesAsync(ct).ConfigureAwait(false))
            .Select(volume => volume.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var volume in project.Volumes.Where(v => !string.IsNullOrWhiteSpace(v.Name)))
        {
            if (volumeNames.Contains(volume.Name)) continue;
            if (volume.External)
                throw new InvalidOperationException($"Required external volume '{volume.Name}' is missing.");
            var labels = new Dictionary<string, string>(volume.Labels, StringComparer.Ordinal)
            {
                [ComposeProject.ProjectLabel] = project.Name,
            };
            var created = await _wslc.CreateVolumeAsync(volume.Name, volume.Driver, volume.DriverOpts, labels, ct).ConfigureAwait(false);
            if (created.Success)
            {
                volumeNames.Add(volume.Name);
                continue;
            }

            // A concurrent deployment can create the resource after the inventory read.
            volumeNames = (await _wslc.ListVolumesAsync(ct).ConfigureAwait(false))
                .Select(existing => existing.Name).ToHashSet(StringComparer.Ordinal);
            if (!volumeNames.Contains(volume.Name))
                throw new InvalidOperationException($"Create volume '{volume.Name}': {created.ErrorText}");
            var raced = await _wslc.InspectVolumeAsync(volume.Name, ct).ConfigureAwait(false);
            if (!raced.Success || !ResourceIsOwned(raced.StandardOutput, project.Name))
                throw new InvalidOperationException(
                    $"Volume '{volume.Name}' appeared during creation, but its ownership could not be verified.");
        }
    }

    /// <summary>
    /// Brings the project down: stops and removes every container the app created for it, and
    /// unregisters its health/restart policies. Leaves the stored project definition intact.
    /// When <paramref name="removeVolumes"/> is <c>true</c>, also removes the project-created
    /// volumes (like <c>docker compose down --volumes</c>); external volumes are always preserved.
    /// </summary>
    public async Task DownAsync(string projectName, bool removeVolumes = false, CancellationToken ct = default)
    {
        await _lifecycleGate.WaitAsync(ct).ConfigureAwait(false);
        using var selection = _sessionContext?.LockSelection();
        try
        {
            await DownCoreAsync(projectName, removeVolumes, ct).ConfigureAwait(false);
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    internal async Task DownRequiredAsync(string projectName, bool removeVolumes, CancellationToken ct)
    {
        await _lifecycleGate.WaitAsync(ct).ConfigureAwait(false);
        using var selection = _sessionContext?.LockSelection();
        try { await DownCoreAsync(projectName, removeVolumes, ct, requireProject: true).ConfigureAwait(false); }
        finally { _lifecycleGate.Release(); }
    }

    /// <summary>Removes a project and its saved definition under one lifecycle lock.</summary>
    public async Task DownAndDeleteAsync(string projectName, bool removeVolumes, CancellationToken ct = default)
    {
        await _lifecycleGate.WaitAsync(ct).ConfigureAwait(false);
        using var selection = _sessionContext?.LockSelection();
        try
        {
            var project = _store.Get(projectName) ??
                throw new InvalidOperationException(UiText.Get("Deployment_ProjectMissing",
                    "The deployed project could not be found in saved projects. Refresh before retrying."));
            RequireProjectOwner(project);
            await DownCoreAsync(projectName, removeVolumes, ct).ConfigureAwait(false);
            if (!_store.TryDelete(project))
                throw new InvalidOperationException(UiText.Get("Deployment_ProjectChanged",
                    "The saved project changed during removal. Its definition was kept; refresh before retrying."));
            CleanStaging(projectName);
        }
        finally { _lifecycleGate.Release(); }
    }

    private async Task DownCoreAsync(string projectName, bool removeVolumes, CancellationToken ct, bool requireProject = false)
    {
        var project = _store.Get(projectName);
        if (project is null)
        {
            if (requireProject)
                throw new InvalidOperationException(UiText.Get("Deployment_ProjectMissing",
                    "The deployed project could not be found in saved projects. Refresh before retrying."));
            return;
        }
        RequireProjectOwner(project);

        var result = await ExistingCoreAsync(project,
            new ComposeOperationRequest
            {
                Operation = ComposeLifecycleOperation.Down,
                RemoveAnonymousVolumes = removeVolumes,
            }, long.MaxValue, ct).ConfigureAwait(false);
        if (!result.AllSucceeded)
            throw new InvalidOperationException(string.Join("; ", result.Services.Where(s => !s.Success).Select(s => s.Detail)));

        // Remove project-created networks (like `docker compose down`). Volumes are preserved
        // unless the caller requested their removal (like `docker compose down --volumes`).
        // Failures are collected rather than thrown immediately: aborting here would silently skip
        // an explicitly requested volume deletion further down.
        var failures = new List<string>();
        var networkNames = (await _wslc.ListNetworksAsync(ct).ConfigureAwait(false))
            .Select(network => network.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var network in project.Networks.Where(n => !n.External && !string.IsNullOrWhiteSpace(n.Name)))
        {
            if (!networkNames.Contains(network.Name)) continue;
            var inspect = await _wslc.InspectNetworkAsync(network.Name, ct).ConfigureAwait(false);
            if (!inspect.Success)
            {
                failures.Add($"Inspect network '{network.Name}': {inspect.ErrorText}");
                continue;
            }

            if (!ResourceIsOwned(inspect.StandardOutput, project.Name))
            {
                _logger.LogWarning("Preserving network {Network}: project ownership could not be verified.", network.Name);
                continue;
            }

            // Endpoints left on a project-owned network block its removal. They belong to containers
            // this project attached but may not own, so detach them from this network only: the
            // containers themselves are untouched and keep every other network they are on.
            foreach (var endpoint in NetworkEndpointIds(inspect.StandardOutput))
            {
                var disconnected = await _wslc.DisconnectNetworkAsync(network.Name, endpoint, ct).ConfigureAwait(false);
                if (!disconnected.Success)
                {
                    failures.Add($"Disconnect from network '{network.Name}': {disconnected.ErrorText}");
                }
            }

            var removed = await _wslc.RemoveNetworkAsync(network.Name, ct).ConfigureAwait(false);
            if (!removed.Success)
            {
                failures.Add($"Remove network '{network.Name}': {removed.ErrorText}");
            }
        }

        if (removeVolumes)
        {
            var volumeNames = (await _wslc.ListVolumesAsync(ct).ConfigureAwait(false))
                .Select(volume => volume.Name).ToHashSet(StringComparer.Ordinal);
            foreach (var volume in project.Volumes.Where(v => !v.External && !string.IsNullOrWhiteSpace(v.Name)))
            {
                if (!volumeNames.Contains(volume.Name)) continue;
                var inspect = await _wslc.InspectVolumeAsync(volume.Name, ct).ConfigureAwait(false);
                if (!inspect.Success)
                {
                    failures.Add($"Inspect volume '{volume.Name}': {inspect.ErrorText}");
                    continue;
                }
                if (!ResourceIsOwned(inspect.StandardOutput, project.Name))
                {
                    _logger.LogWarning("Preserving volume {Volume}: project ownership could not be verified.", volume.Name);
                    continue;
                }
                var removed = await _wslc.RemoveVolumeAsync(volume.Name, ct).ConfigureAwait(false);
                if (!removed.Success)
                {
                    failures.Add($"Remove volume '{volume.Name}': {removed.ErrorText}");
                }
            }
        }

        if (failures.Count > 0)
        {
            throw new InvalidOperationException(string.Join("; ", failures));
        }
    }

    /// <summary>
    /// Restarts existing containers without applying edited configuration, rebuilding images,
    /// recreating containers, or removing shared resources.
    /// </summary>
    public Task<ComposeUpResult> RestartAsync(string projectName, CancellationToken ct = default) =>
        OperateAsync(projectName, new ComposeOperationRequest { Operation = ComposeLifecycleOperation.Restart }, ct);

    /// <summary>
    /// Startup reconciliation: re-enrolls health/restart policies for stored projects whose
    /// containers still exist, so supervision resumes after the app is relaunched. Never throws.
    /// </summary>
    public async Task ReconcileAsync(CancellationToken ct = default)
    {
        await _lifecycleGate.WaitAsync(ct).ConfigureAwait(false);
        using var selection = _sessionContext?.LockSelection();
        var warnings = new List<string>();
        ComposeProject[] projects = [];
        try
        {
            var target = _sessionContext?.Capture() ?? WslcSessionTarget.Default;
            var executable = _settings.WslcPath;
            projects = _store.GetAll()
                .Where(project => !project.ImportedOnly && project.SessionOwner?.Matches(executable, target) == true).ToArray();
            if (projects.Length == 0)
            {
                return;
            }

            var containers = await _wslc.ListContainersAsync(all: true, ct).ConfigureAwait(false);
            foreach (var storedProject in projects)
            {
                var project = SnapshotProject(storedProject);
                var validatedProject = new Lazy<ComposeProject>(() =>
                {
                    ComposeConfigContent.Validate(project);
                    return project;
                });
                var ready = new List<ComposeService>();
                var engineOwned = new HashSet<string>(StringComparer.Ordinal);
                var appliedProject = ExistingProject(project);
                var services = ComposeReconciliationPlanner.ExpandInstances(appliedProject,
                    new() { Operation = ComposeLifecycleOperation.Restart }, appliedProject.Services, containers);
                foreach (var desired in services)
                {
                    var service = project.AppliedServices.TryGetValue(ComposeReconciliationPlanner.InstanceKey(desired), out var applied)
                        ? ComposeReconciliationPlanner.ForInstance(applied.Service, applied.InstanceIndex) : desired;
                    var existing = FindByName(containers, ResolveContainerName(project, service));
                    if (existing is null)
                    {
                        var absent = ProjectWithServices(project, [service]);
                        RemoveHealthChecks(absent);
                        RemoveRestartPolicies(absent);
                        continue;
                    }

                    try
                    {
                        var state = await _networks.InspectAsync(existing.Id, ct).ConfigureAwait(false);
                        if (!ComposeReconciliationPlanner.IsOwnedInstance(state, project, service))
                        {
                            var unsafeService = ProjectWithServices(project, [service]);
                            RemoveHealthChecks(unsafeService);
                            RemoveRestartPolicies(unsafeService);
                            throw new InvalidOperationException("Container ownership does not match the saved project.");
                        }
                        if (applied is not null &&
                            (ContainerIdentity.ResolveId(containers.Select(c => c.Id), applied.ContainerId) != existing.Id ||
                             ContainerIdentity.ResolveId([state.Id], applied.ContainerId) != state.Id))
                        {
                            var replacedService = ProjectWithServices(project, [service]);
                            RemoveHealthChecks(replacedService);
                            RemoveRestartPolicies(replacedService);
                            throw new InvalidOperationException("The saved applied instance was replaced outside Compose; apply the project to reconcile it.");
                        }
                        if (applied?.ManuallyStopped == true)
                        {
                            if (_suppression?.IsCommittedSuppressed(ResolveContainerName(project, service), CurrentAutomationOwner()) == false)
                                _suppression.Suppress(ResolveContainerName(project, service), CurrentAutomationOwner());
                            var stoppedService = ProjectWithServices(project, [service]);
                            RemoveHealthChecks(stoppedService);
                            RemoveRestartPolicies(stoppedService);
                            continue;
                        }
                        if (applied is null && ComposeReconciliationPlanner.InstanceIndex(service) >
                            ComposeReconciliationPlanner.DesiredReplicas(project, service, new()))
                        {
                            var untracked = ProjectWithServices(project, [service]);
                            RemoveHealthChecks(untracked);
                            RemoveRestartPolicies(untracked);
                            throw new InvalidOperationException("An untracked owned instance exceeds the desired replica count; apply explicitly to reconcile it.");
                        }
                        if (applied is null && state.Labels.TryGetValue(ComposeProject.ConfigHashLabel, out var fingerprint) &&
                            fingerprint != ComposeReconciliationPlanner.FingerprintValidated(validatedProject.Value, service))
                            throw new InvalidOperationException("Existing configuration differs from the desired project; apply it explicitly.");

                        var options = service.Options.Clone();
                        PrepareNetworkOptions(appliedProject, service, options);
                        if (options.GetNetworkAttachments().Count > 1)
                        {
                            var capabilities = await _capabilities.GetAsync(ct).ConfigureAwait(false);
                            ComposeNetworkOrchestrator.SelectNative(options, capabilities, out var warning);
                            if (warning is not null)
                            {
                                warnings.Add($"{project.Name}/{service.Name}: {warning}");
                            }

                            await _networks.ReconcileAsync(existing.Id, options, capabilities, ct).ConfigureAwait(false);
                        }

                        ready.Add(service);
                        if (applied?.NativeRestartPolicy is not null)
                        {
                            engineOwned.Add(ResolveContainerName(project, service));
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        var unsafeService = ProjectWithServices(project, [service]);
                        RemoveHealthChecks(unsafeService);
                        RemoveRestartPolicies(unsafeService);
                        warnings.Add($"{project.Name}/{service.Name}: {ex.Message}");
                        _logger.LogWarning(ex, "Compose reconciliation failed for {Project}/{Service}", project.Name, service.Name);
                    }
                }

                var readyProject = ProjectWithServices(project, ready);
                SeedHealthChecks(readyProject);
                SeedRestartPolicies(readyProject, engineOwned);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            foreach (var project in projects)
            {
                var unsafeProject = ProjectWithServices(project, project.Services);
                RemoveHealthChecks(unsafeProject);
                RemoveRestartPolicies(unsafeProject);
            }
            warnings.Add(ex.Message);
            _logger.LogDebug(ex, "Compose reconcile on startup failed.");
        }
        finally
        {
            ReconciliationWarnings = warnings;
            _lifecycleGate.Release();
            ReconciliationChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>How many times to stage-and-verify a config/secret bind before giving up. Each retry
    /// stages the file at a fresh unique path to bust wslc's per-path 9P negative cache. Kept small:
    /// a single fresh-path retry clears a one-off race, and each abandoned path leaks a wslc mount
    /// slot, so more retries would work against the very limit they guard.</summary>
    private const int MaxStagedMountAttempts = 2;

    /// <summary>Creates or recreates one service container and verifies ownership before returning success.</summary>
    private async Task<ComposeServiceResult> StartServiceAsync(ComposeProject project, ComposeService service,
        long maximumStopVersion, CancellationToken ct, NetworkStartupPlan networkPlan,
        RunContainerOptions prepared, string? expectedId)
    {
        var name = ResolveContainerName(project, service);
        bool nativeNetworks;
        string? networkWarning = null;
        Action? restoreSupervision = null;
        var oldRemoved = false;

        try
        {
            nativeNetworks = networkPlan.Native;
            networkWarning = networkPlan.Warning;
            var containers = await _wslc.ListContainersAsync(all: true, ct).ConfigureAwait(false);
            var existing = FindByName(containers, name);
            if (expectedId is null ? existing is not null :
                existing is null || ContainerIdentity.ResolveId(containers.Select(c => c.Id), expectedId) != existing.Id)
                throw new InvalidOperationException($"Container '{name}' changed since preflight; apply again.");
            if (existing is not null)
            {
                var state = await _networks.InspectAsync(existing.Id, ct).ConfigureAwait(false);
                if (!ComposeReconciliationPlanner.IsOwnedInstance(state, project, service) || expectedId is null ||
                    ContainerIdentity.ResolveId([state.Id], expectedId) != state.Id)
                {
                    return new ComposeServiceResult(service.Name, false,
                        $"Container '{name}' is not owned by this project and will not be replaced.");
                }

                ct.ThrowIfCancellationRequested();
                restoreSupervision = SuspendSupervision(project, service);
                var previous = project.AppliedServices.TryGetValue(ComposeReconciliationPlanner.InstanceKey(service), out var applied)
                    ? applied.Service : service;
                var stop = await _wslc.StopContainerAsync(
                    state.Id, previous.StopGracePeriodSeconds, previous.Options.StopSignal, ct)
                    .ConfigureAwait(false);
                if (!stop.Success)
                    return new(service.Name, false, Summarize(stop));
                var removed = await _wslc.RemoveContainerAsync(state.Id, force: true, ct).ConfigureAwait(false);
                if (!removed.Success)
                {
                    return new ComposeServiceResult(service.Name, false, removed.ErrorText);
                }
                oldRemoved = true;
                project.AppliedServices.Remove(ComposeReconciliationPlanner.InstanceKey(service));
                _store.Save(project);
            }
            else
            {
                ct.ThrowIfCancellationRequested();
                RemoveHealthChecks(ProjectWithServices(project, [service]));
                RemoveRestartPolicies(ProjectWithServices(project, [service]));
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new ComposeServiceResult(service.Name, false, ex.Message);
        }
        finally
        {
            if (!oldRemoved) restoreSupervision?.Invoke();
        }

        var operation = Guid.NewGuid().ToString("N");
        prepared.Labels[ApplyOperationLabel] = operation;
        var launched = false;
        ComposeServiceResult? outcome = null;
        try
        {
            string containerId;
            if (nativeNetworks)
            {
                containerId = await _networks.CreateAndStartAsync(prepared, ct, maximumStopVersion).ConfigureAwait(false);
            }
            else
            {
                var run = await _wslc.RunContainerAsync(prepared, ct, maximumStopVersion).ConfigureAwait(false);
                if (!run.Success)
                    return outcome = new(service.Name, false, Summarize(run), networkWarning);
                // Complete observation of an acknowledged run even if cancellation arrives now.
                using var observation = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                var state = await _networks.InspectAsync(name, observation.Token).ConfigureAwait(false);
                if (!ComposeReconciliationPlanner.IsOwnedInstance(state, project, service) || !state.HasLabel(ApplyOperationLabel, operation))
                    throw new InvalidOperationException("Started container ownership could not be verified.");
                containerId = state.Id;
            }
            launched = true;
            await ApplyExtraHostsAsync(name, service, ct).ConfigureAwait(false);
            return outcome = new(service.Name, true, $"Started as {name}", networkWarning) { ContainerId = containerId };
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { return outcome = new(service.Name, false, ex.Message); }
        finally
        {
            if (!launched && !nativeNetworks)
            {
                // An exception thrown here would replace the result above and hide the real reason
                // the run failed, so a cleanup failure is logged and reported alongside it instead.
                try
                {
                    await CleanupPartialRunAsync(name, operation).ConfigureAwait(false);
                }
                catch (Exception cleanupError) when (cleanupError is not OperationCanceledException)
                {
                    _logger.LogError(cleanupError, "Cleanup after a failed Compose run of {Name} failed. Original failure: {Detail}",
                        name, outcome?.Detail);
                }
            }
        }
    }

    /// <summary>The host source of a "<c>source:/target:ro</c>" bind string.</summary>
    private static string SourceOf(string volume)
    {
        var boundary = volume.IndexOf(":/", StringComparison.Ordinal);
        return boundary > 0 ? volume[..boundary] : volume;
    }

    /// <summary>True when any staged source is confirmed (from inside the wslc VM) to mount as a
    /// directory — a raced/poisoned bind that must be re-staged fresh. A probe that can't run
    /// (<see cref="BindMountProbeResult.ProbeUnavailable"/>) is treated as "not raced" so the real
    /// run proceeds and its own error handling reports any genuine failure, rather than masking an
    /// image/engine problem as a mount-limit failure.</summary>
    private async Task<bool> AnyStagedMountRacedAsync(IEnumerable<string> sources, CancellationToken ct)
    {
        foreach (var source in sources)
        {
            if (await _wslc.VerifyBindMountAsync(source, ct).ConfigureAwait(false)
                == BindMountProbeResult.MountsAsDirectory)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Appends compose <c>extra_hosts:</c> entries to the container's <c>/etc/hosts</c> via
    /// <c>exec</c>, since <c>wslc run</c> has no <c>--add-host</c>. The special <c>host-gateway</c>
    /// address resolves to the container's default gateway at runtime. Best-effort: failures are logged.
    /// </summary>
    private async Task ApplyExtraHostsAsync(string name, ComposeService service, CancellationToken ct)
    {
        if (service.ExtraHosts.Count == 0)
        {
            return;
        }

        try
        {
            var containers = await _wslc.ListContainersAsync(all: true, ct).ConfigureAwait(false);
            var container = FindByName(containers, name);
            if (container is null)
            {
                return;
            }

            var lines = new List<string>();
            foreach (var entry in service.ExtraHosts)
            {
                var sep = entry.IndexOf(':');
                if (sep <= 0 || sep >= entry.Length - 1)
                {
                    continue;
                }

                var host = entry[..sep].Trim();
                var ip = entry[(sep + 1)..].Trim();
                var addr = string.Equals(ip, "host-gateway", StringComparison.OrdinalIgnoreCase)
                    ? "$GW"
                    : ip;
                lines.Add($"echo \"{addr} {host}\" >> /etc/hosts");
            }

            if (lines.Count == 0)
            {
                return;
            }

            var script = "GW=$(ip route 2>/dev/null | awk '/^default/{print $3; exit}'); " +
                string.Join("; ", lines);
            var result = await _wslc.ExecAsync(container.Id, script, ct).ConfigureAwait(false);
            if (!result.Success)
            {
                _logger.LogDebug("Applying extra_hosts to {Name} failed: {Detail}", name, Summarize(result));
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Applying extra_hosts to {Name} threw.", name);
        }
    }

    /// <summary>Consumes the same health evidence as the badges; never launches duplicate probes.</summary>
    private async Task<bool> WaitForHealthyAsync(ComposeProject project, ComposeService dep,
        string? expectedId, DateTimeOffset notBefore, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(expectedId))
        {
            _logger.LogWarning("Cannot establish the new container identity for dependency {Name}.", dep.Name);
            return false;
        }
        if (dep.Health is null && dep.Options.Health is null)
        {
            _logger.LogWarning("Dependency {Name} has no configured health check.", dep.Name);
            return false;
        }
        var name = ResolveContainerName(project, dep);
        var deadline = DateTimeOffset.UtcNow + HealthyWaitTimeout;

        while (DateTimeOffset.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();

            var containers = _scopedContainers?.Invoke() ?? _monitor.Latest?.Containers ?? Array.Empty<ContainerInfo>();
            var container = FindByName(containers, name);
            if (container is not null && container.State == ContainerState.Running)
            {
                var health = _health.GetObservations().FirstOrDefault(h => h.ContainerName == name);
                if (health is not null && NativeHealthPolicy.IsDependencyReady(container, health, expectedId, notBefore))
                    return true;
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(2), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { throw; }
        }

        return false;
    }

    /// <summary>
    /// Waits until the dependency container has exited with code 0 (compose
    /// <c>service_completed_successfully</c>). Returns false on timeout or a non-zero/unreadable exit.
    /// </summary>
    private async Task<bool> WaitForCompletedAsync(ComposeProject project, ComposeService dep, string? expectedId, CancellationToken ct)
    {
        var name = ResolveContainerName(project, dep);
        var deadline = DateTimeOffset.UtcNow + HealthyWaitTimeout;

        while (DateTimeOffset.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();

            var containers = await _wslc.ListContainersAsync(all: true, ct).ConfigureAwait(false);
            var container = FindByName(containers, name);
            if (container is null || expectedId is null ||
                ContainerIdentity.ResolveId(containers.Select(c => c.Id), expectedId) != container.Id)
                return false;

            // Only inspect the exit code once the container has actually stopped.
            if (container is not null &&
                container.State is ContainerState.Stopped)
            {
                return await ExitedCleanlyAsync(container.Id, ct).ConfigureAwait(false);
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(2), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { throw; }
        }

        return false;
    }

    /// <summary>
    /// Best-effort exit-code check via <c>wslc inspect</c>: true only when the container's last exit
    /// code can be read and is zero. Unknown/unreadable exits are treated as failures.
    /// </summary>
    private async Task<bool> ExitedCleanlyAsync(string id, CancellationToken ct)
    {
        try
        {
            var inspect = await _wslc.InspectContainerAsync(id, ct).ConfigureAwait(false);
            if (!inspect.Success || string.IsNullOrWhiteSpace(inspect.StandardOutput))
            {
                return false;
            }

            var match = System.Text.RegularExpressions.Regex.Match(
                inspect.StandardOutput, "\"ExitCode\"\\s*:\\s*(-?\\d+)",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            return match.Success && int.TryParse(match.Groups[1].Value, out var code) && code == 0;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not read Compose dependency exit status.");
            return false;
        }
    }

    /// <summary>Builds isolated run options for one service instance, including labels and staged file mounts.</summary>
    private RunContainerOptions CloneForRun(ComposeProject project, ComposeService service, string name, string? stagingNonce = null)
    {
        var src = service.Options;
        var options = new RunContainerOptions
        {
            Image = ResolveImage(project, service),
            Name = name,
            Detached = true,
            RemoveOnExit = false,
            Interactive = false,
            AllGpus = src.AllGpus,
            Command = src.Command,
            Health = src.Health?.Clone() ?? service.Health?.DesiredHealth?.Clone(),
            Entrypoint = src.Entrypoint,
            User = src.User,
            WorkingDir = src.WorkingDir,
            Hostname = src.Hostname,
            CpuLimit = src.CpuLimit,
            MemoryLimit = src.MemoryLimit,
            Network = src.Network,
            Networks = new List<string>(src.Networks),
            NetworkAttachments = src.NetworkAttachments.Select(n => n.Clone()).ToList(),
            NetworkMode = src.NetworkMode,
            PortMappings = new List<string>(src.PortMappings),
            EnvironmentVariables = new List<string>(src.EnvironmentVariables),
            Volumes = new List<string>(src.Volumes),
            Labels = new Dictionary<string, string>(src.Labels, StringComparer.Ordinal),
            Dns = new List<string>(src.Dns),
            DnsSearch = new List<string>(src.DnsSearch),
            DnsOptions = new List<string>(src.DnsOptions),
            Tmpfs = new List<string>(src.Tmpfs),
            Ulimits = new List<string>(src.Ulimits),
            ShmSize = src.ShmSize,
            StopSignal = src.StopSignal,
            StopTimeoutSeconds = src.StopTimeoutSeconds,
            Domainname = src.Domainname,
            Mounts = src.Mounts.Select(m => m.Clone()).ToList(),
            Aliases = new List<string>(src.Aliases),
        };

        PrepareNetworkOptions(project, service, options, includeFirstContainerAlias: true);

        // Bind-mount staged secrets/configs read-only (wslc has no secret store).
        foreach (var mount in service.Secrets)
        {
            AddFileMount(options, project, project.Secrets, mount, "secret", stagingNonce);
        }

        foreach (var mount in service.Configs)
        {
            AddFileMount(options, project, project.Configs, mount, "config", stagingNonce);
        }

        // Tag the container so the project can be re-adopted and torn down as a unit.
        options.Labels[ComposeProject.ProjectLabel] = project.Name;
        options.Labels[ComposeProject.ServiceLabel] = service.Name;
        // The sole issuer is PrepareRunAsync, after validating the plan's explicit ordinal.
        options.Labels.Remove(ComposeProject.InstanceLabel);
        return options;
    }

    /// <summary>Normalizes Compose network aliases and <c>network_mode: service:</c> references for <c>wslc</c>.</summary>
    private static void PrepareNetworkOptions(ComposeProject project, ComposeService service, RunContainerOptions options,
        bool includeFirstContainerAlias = false)
    {
        var mode = options.NetworkMode ?? options.Network;
        if (mode?.StartsWith("service:", StringComparison.Ordinal) == true)
        {
            var referenced = project.Services.FirstOrDefault(s => s.Name == mode["service:".Length..]) ??
                throw new InvalidOperationException($"Unknown network_mode service '{mode}'.");
            options.NetworkMode = $"container:{ResolveContainerName(project, referenced)}";
            options.Network = options.NetworkMode;
        }

        options.NetworkAttachments = options.GetNetworkAttachments();
        foreach (var endpoint in options.NetworkAttachments)
        {
            if (!endpoint.Aliases.Contains(service.Name, StringComparer.Ordinal))
            {
                endpoint.Aliases.Add(service.Name);
            }
            // New containers get an explicit unique alias on every endpoint. Existing legacy
            // instance one is not recreated/reconnected merely to retrofit this implicit alias.
            if (includeFirstContainerAlias || ComposeReconciliationPlanner.InstanceIndex(service) > 1)
            {
                var containerName = ResolveContainerName(project, service);
                if (!endpoint.Aliases.Contains(containerName, StringComparer.Ordinal))
                    endpoint.Aliases.Add(containerName);
            }
        }
    }

    /// <summary>Creates a temporary project view containing only selected services for policy seeding/removal.</summary>
    private static ComposeProject ProjectWithServices(ComposeProject project, IEnumerable<ComposeService> services) =>
        new() { Name = project.Name, ActiveProfiles = ["*"], Services = services.ToList() };

    /// <summary>
    /// Container IDs still attached to a network. A project can attach a container it does not own
    /// (a reused runtime), and those endpoints keep the network alive after teardown removes the
    /// project's own containers.
    /// </summary>
    private static IReadOnlyList<string> NetworkEndpointIds(string json)
    {
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind == System.Text.Json.JsonValueKind.Array && root.GetArrayLength() == 1)
            {
                root = root[0];
            }

            if (root.ValueKind != System.Text.Json.JsonValueKind.Object ||
                !root.TryGetProperty("Containers", out var containers) ||
                containers.ValueKind != System.Text.Json.JsonValueKind.Object)
            {
                return [];
            }

            return containers.EnumerateObject()
                .Select(c => c.Name)
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .ToArray();
        }
        catch (System.Text.Json.JsonException)
        {
            return [];
        }
    }

    private static bool ResourceIsOwned(string json, string project)
    {
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind == System.Text.Json.JsonValueKind.Array && root.GetArrayLength() == 1)
            {
                root = root[0];
            }

            return root.ValueKind == System.Text.Json.JsonValueKind.Object &&
                root.TryGetProperty("Labels", out var labels) && labels.ValueKind == System.Text.Json.JsonValueKind.Object &&
                labels.TryGetProperty(ComposeProject.ProjectLabel, out var owner) &&
                owner.ValueKind == System.Text.Json.JsonValueKind.String && owner.GetString() == project;
        }
        catch (System.Text.Json.JsonException)
        {
            // Unreadable metadata is not proof of ownership, so the resource is preserved rather
            // than deleted or allowed to abort the rest of the teardown.
            return false;
        }
    }

    /// <summary>
    /// The image a service runs. When the service has a <c>build:</c> section the supervisor built and
    /// tagged an image as <c>project_service</c>; otherwise the declared <c>image:</c> is used.
    /// </summary>
    private static string ResolveImage(ComposeProject project, ComposeService service) =>
        service.Build is not null && service.Build.IsValid
            ? BuiltImageTag(project, service)
            : service.Options.Image;

    /// <summary>The deterministic tag the supervisor assigns to a service built from source.</summary>
    private static string BuiltImageTag(ComposeProject project, ComposeService service) =>
        string.IsNullOrWhiteSpace(service.Options.Image)
            ? $"{project.Name}_{service.Name}:latest"
            : service.Options.Image.Trim();

    /// <summary>
    /// Root under which config/secret source files are materialized before binding. Two problems are
    /// avoided by staging (rather than binding source files in place):
    /// <list type="bullet">
    /// <item>Some Windows directories do not enumerate reliably inside the <c>wslc</c> VM's 9P share,
    /// so a file bind's parent isn't found and runc falls back to <c>mkdir</c> on the read-only share
    /// ("read-only file system").</item>
    /// <item>MSIX <b>AppData redirection</b>: for a packaged app, writes to
    /// <c>%LOCALAPPDATA%</c> are transparently redirected into the package's
    /// <c>...\Packages\&lt;PFN&gt;\LocalCache\Local</c> store, but the literal (unredirected) path is
    /// what would be handed to <c>wslc</c>. <c>wslc</c> runs without the package's redirection view,
    /// looks at the literal path, finds nothing, and runc pre-creates the bind source as a directory
    /// — so the container reads a directory where its config/secret file should be. Staging under the
    /// package's real <c>LocalCache</c> folder (which is <i>not</i> further redirected) makes the path
    /// the app writes identical to the path <c>wslc</c> reads.</item>
    /// </list>
    /// </summary>
    private string StagingRoot => _stagingRoot ?? Path.Combine(StagingBase.Value, "compose-stage");

    private static readonly Lazy<string> StagingBase = new(() =>
    {
        try
        {
            // Packaged: the package's real LocalCache folder. Not redirected, so app-write path ==
            // wslc-read path. Throws when running unpackaged.
            return Windows.Storage.ApplicationData.Current.LocalCacheFolder.Path;
        }
        catch
        {
            // Unpackaged: %LOCALAPPDATA% is not redirected and binds reliably.
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "WslContainerDesktop");
        }
    });

    /// <summary>Stages a file-backed resource or inline config and adds a read-only bind mount.</summary>
    private void AddFileMount(
        RunContainerOptions options,
        ComposeProject project,
        IReadOnlyList<ComposeSecret> definitions,
        ComposeFileMount reference,
        string kind,
        string? stagingNonce = null)
    {
        var def = definitions.FirstOrDefault(d =>
            string.Equals(d.Name, reference.Source, StringComparison.Ordinal));
        if (def is null || def.External || (def.Content is null && string.IsNullOrWhiteSpace(def.File)) ||
            string.IsNullOrWhiteSpace(reference.Target))
        {
            throw new InvalidOperationException($"Compose {kind} reference cannot be materialized.");
        }

        if (def.Content is null && !File.Exists(def.File))
        {
            throw new InvalidOperationException($"Compose {kind} source is missing.");
        }

        string mountSource;
        try
        {
            mountSource = def.Content is { } text
                ? MaterializeInlineConfig(project, def.Name, ComposeConfigContent.GetBytes(text), stagingNonce)
                : MaterializeFileForMount(project, kind, def.Name, def.File!, stagingNonce);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to stage Compose file mount.");
            throw new InvalidOperationException($"Compose {kind} could not be staged; existing containers were preserved.");
        }
        options.Volumes.Add($"{mountSource}:{reference.Target}:ro");
    }

    /// <summary>Copies a file-backed resource to its isolated mount destination, preserving binary bytes.</summary>
    private string MaterializeFileForMount(
        ComposeProject project, string kind, string name, string source, string? stagingNonce)
    {
        var dest = PrepareMountDestination(project, kind, Sanitize(name), Path.GetFileName(source), stagingNonce);
        File.Copy(source, dest, overwrite: true);
        return dest;
    }

    /// <summary>Creates an inline config file, reusing only identical bytes within the same preparation.</summary>
    private string MaterializeInlineConfig(
        ComposeProject project, string name, byte[] content, string? stagingNonce)
    {
        var resourceName = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name)));
        var dest = PrepareMountDestination(project, "inline-config", resourceName, "content", stagingNonce);
        if (File.Exists(dest))
        {
            using var existing = File.OpenRead(dest);
            if (existing.Length != content.Length ||
                !SHA256.HashData(existing).AsSpan().SequenceEqual(SHA256.HashData(content)))
                throw new IOException("The staged inline config differs from the approved content.");
        }
        else
        {
            using var file = new FileStream(dest, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            file.Write(content);
        }
        return dest;
    }

    /// <summary>
    /// Allocates and checks a staged file destination. See <see cref="StagingRoot"/> for why
    /// in-place binds are avoided. When <paramref name="stagingNonce"/> is set (preparation/retry)
    /// or the stable staged path has been poisoned
    /// (left as a directory by a prior raced run), a fresh unique subdirectory is used so wslc's
    /// per-path 9P negative cache treats the source as new.
    /// </summary>
    private string PrepareMountDestination(
        ComposeProject project, string kind, string resourceName, string fileName, string? stagingNonce)
    {
        var baseDir = Path.Combine(StagingRoot, Sanitize(project.Name), kind, resourceName);
        var stablePath = Path.Combine(baseDir, fileName);

        string dir;
        if (!string.IsNullOrEmpty(stagingNonce))
        {
            dir = Path.Combine(baseDir, stagingNonce);
        }
        else if (Directory.Exists(stablePath))
        {
            // Stable path was raced into a directory in a prior run; reusing it keeps failing.
            dir = Path.Combine(baseDir, Guid.NewGuid().ToString("N")[..8]);
        }
        else
        {
            dir = baseDir;
        }

        var dest = Path.GetFullPath(Path.Combine(dir, fileName));
        var root = Path.GetFullPath(StagingRoot);
        var prefix = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
        if (!dest.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new IOException("The staged mount destination is outside the staging root.");
        Directory.CreateDirectory(dir);

        // Do not delete an unexpected directory while preparing a file mount.
        if (Directory.Exists(dest))
            throw new IOException("The staged mount destination is a directory.");
        return dest;
    }

    /// <summary>Best-effort removal of a project's staged config/secret files. Call when a project
    /// is deleted so its materialized configs/secrets don't linger under the staging root.</summary>
    public void CleanStaging(string projectName)
    {
        try
        {
            var dir = Path.Combine(StagingRoot, Sanitize(projectName));
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to clean compose staging for {Project}.", projectName);
        }
    }

    /// <summary>Replaces characters that are invalid in a path segment with underscores.</summary>
    private static string Sanitize(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(value.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
    }

    /// <summary>The container name a service runs as: an explicit <c>container_name</c>, else <c>project_service</c>.</summary>
    private static string ResolveContainerName(ComposeProject project, ComposeService service) =>
        ComposeReconciliationPlanner.ContainerName(project, service);

    /// <summary>Finds a container by its user-visible name, ignoring a leading slash from Docker-style data.</summary>
    private static ContainerInfo? FindByName(IReadOnlyList<ContainerInfo> containers, string name) =>
        containers.FirstOrDefault(c =>
            string.Equals(c.Name.TrimStart('/'), name, StringComparison.Ordinal));

    private AutomationSessionOwner? OwnerFor(HealthCheckConfig config) =>
        _legacyOwners?.OwnerFor(config) ?? config.SessionOwner;

    private AutomationSessionOwner? OwnerFor(RestartPolicyConfig config) =>
        _legacyOwners?.OwnerFor(config) ?? config.SessionOwner;

    private AutomationSessionOwner CurrentAutomationOwner() =>
        AutomationSessionOwner.Capture(_settings.WslcPath, _sessionContext?.Capture() ?? WslcSessionTarget.Default);

    private void RequireProjectOwner(ComposeProject project)
    {
        var target = _sessionContext?.Capture() ?? WslcSessionTarget.Default;
        if (project.SessionOwner?.IsValid != true)
            throw new InvalidOperationException(UiText.Get("Automation_ProjectNeedsSession",
                "This saved Compose project needs a session assignment before it can be managed."));
        if (!project.SessionOwner.Matches(_settings.WslcPath, target))
            throw new InvalidOperationException(UiText.Get("Automation_ProjectDifferentSession",
                "This Compose project belongs to a different session or engine. Select its assigned session before continuing."));
    }

    private void PrepareProjectOwner(ComposeProject project, bool allowUnassigned)
    {
        var existing = _store.Get(project.Name);
        if (existing is not null)
        {
            if (existing.SessionOwner?.IsValid != true && allowUnassigned && project.SessionOwner?.IsValid == true)
            {
                RequireProjectOwner(project);
                return;
            }
            RequireProjectOwner(existing);
            project.SessionOwner = existing.SessionOwner;
            return;
        }
        if (project.SessionOwner is not null)
        {
            RequireProjectOwner(project);
            return;
        }
        project.SessionOwner = AutomationSessionOwner.Capture(
            _settings.WslcPath, _sessionContext?.Capture() ?? WslcSessionTarget.Default);
    }

    private bool HasUnassignedPolicy(string name) =>
        _settings.HealthChecks.Any(config => config.ContainerName == name && OwnerFor(config)?.IsValid != true) ||
        _settings.RestartPolicies.Any(config => config.ContainerName == name && OwnerFor(config)?.IsValid != true);

    /// <summary>Enrolls each service's health check (bound to its resolved container name) into the watchdog.</summary>
    private void SeedHealthChecks(ComposeProject project)
    {
        var target = _sessionContext?.Capture() ?? WslcSessionTarget.Default;
        var owner = AutomationSessionOwner.Capture(_settings.WslcPath, target);
        var toAdd = new List<HealthCheckConfig>();
        foreach (var service in project.Services)
        {
            if (!IsServiceActive(project, service))
            {
                continue;
            }

            if (service.Health is null)
            {
                continue;
            }
            if (HasUnassignedPolicy(ResolveContainerName(project, service)))
                continue;

            toAdd.Add(new HealthCheckConfig
            {
                ContainerName = ResolveContainerName(project, service),
                SessionOwner = owner,
                Kind = service.Health.Kind,
                Command = service.Health.Command,
                TcpPort = service.Health.TcpPort,
                IntervalSeconds = service.Health.IntervalSeconds,
                MaxRestarts = service.Health.MaxRestarts,
                Enabled = true,
                DesiredHealth = service.Health.DesiredHealth?.Clone(),
            });
        }

        var names = project.Services.Select(s => ResolveContainerName(project, s))
            .Where(name => !HasUnassignedPolicy(name)).ToHashSet(StringComparer.Ordinal);

        // Replace the list reference atomically so the watchdog never enumerates a mutating list.
        var merged = _settings.HealthChecks
            .Where(c => !names.Contains(c.ContainerName) ||
                OwnerFor(c)?.Matches(owner.ExecutablePath, target) != true)
            .Concat(toAdd)
            .ToList();

        _settings.HealthChecks = merged;
        _settings.Save();
    }

    /// <summary>Removes the health checks the app seeded for a project's containers.</summary>
    private void RemoveHealthChecks(ComposeProject project)
    {
        var target = _sessionContext?.Capture() ?? WslcSessionTarget.Default;
        var executable = _settings.WslcPath;
        var names = new HashSet<string>(
            project.Services.Select(s => ResolveContainerName(project, s)),
            StringComparer.Ordinal);

        var remaining = _settings.HealthChecks
            .Where(c => !names.Contains(c.ContainerName) || OwnerFor(c)?.Matches(executable, target) != true)
            .ToList();

        if (remaining.Count == _settings.HealthChecks.Count)
        {
            return;
        }

        _settings.HealthChecks = remaining;
        _settings.Save();
    }

    /// <summary>
    /// Enrolls restart policies for services that declare one but have <em>no</em> health check
    /// (health-checked services are supervised by the watchdog). Bound to resolved container names.
    /// </summary>
    private void SeedRestartPolicies(ComposeProject project, ISet<string>? engineOwned = null)
    {
        var target = _sessionContext?.Capture() ?? WslcSessionTarget.Default;
        var owner = AutomationSessionOwner.Capture(_settings.WslcPath, target);
        var toAdd = new List<RestartPolicyConfig>();
        foreach (var service in project.Services)
        {
            if (!IsServiceActive(project, service))
            {
                continue;
            }

            var hasHealth = service.Health is { MaxRestarts: > 0 } &&
                service.Health.DesiredHealth?.IsDisabled != true;
            if (service.Restart == RestartPolicyKind.No || hasHealth)
            {
                continue;
            }
            if (HasUnassignedPolicy(ResolveContainerName(project, service)))
                continue;
            // The engine already restarts this container; an app policy would restart it a second time.
            if (engineOwned?.Contains(ResolveContainerName(project, service)) == true)
                continue;

            var budget = service.Restart is RestartPolicyKind.Always or RestartPolicyKind.UnlessStopped
                ? RestartPolicyConfig.MaxRestartLimit
                : 3;

            toAdd.Add(new RestartPolicyConfig
            {
                ContainerName = ResolveContainerName(project, service),
                SessionOwner = owner,
                Policy = service.Restart,
                MaxRestarts = budget,
                Enabled = true,
            });
        }

        var names = new HashSet<string>(
            project.Services.Select(s => ResolveContainerName(project, s)).Where(name => !HasUnassignedPolicy(name)),
            StringComparer.Ordinal);

        // Replace the list reference atomically so the watchdog never enumerates a mutating list.
        var merged = _settings.RestartPolicies
            .Where(p => !names.Contains(p.ContainerName) ||
                OwnerFor(p)?.Matches(owner.ExecutablePath, target) != true)
            .Concat(toAdd)
            .ToList();

        if (merged.Count == _settings.RestartPolicies.Count && toAdd.Count == 0)
        {
            return;
        }

        _settings.RestartPolicies = merged;
        _settings.Save();
    }

    /// <summary>Removes the restart policies the app seeded for a project's containers.</summary>
    private void RemoveRestartPolicies(ComposeProject project)
    {
        var target = _sessionContext?.Capture() ?? WslcSessionTarget.Default;
        var executable = _settings.WslcPath;
        var names = new HashSet<string>(
            project.Services.Select(s => ResolveContainerName(project, s)),
            StringComparer.Ordinal);

        var remaining = _settings.RestartPolicies
            .Where(p => !names.Contains(p.ContainerName) || OwnerFor(p)?.Matches(executable, target) != true)
            .ToList();

        if (remaining.Count == _settings.RestartPolicies.Count)
        {
            return;
        }

        _settings.RestartPolicies = remaining;
        _settings.Save();
    }

    private void ClearReconciliationWarningsForProject(string projectName)
    {
        var prefix = $"{projectName}/";
        var remaining = ReconciliationWarnings
            .Where(warning => !warning.StartsWith(prefix, StringComparison.Ordinal))
            .ToArray();
        if (remaining.SequenceEqual(ReconciliationWarnings, StringComparer.Ordinal))
            return;
        ReconciliationWarnings = remaining;
        ReconciliationChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Converts an engine command result to the user-facing error text used by Compose operations.</summary>
    private static string Summarize(CommandResult result)
    {
        var text = result.ErrorText;

        if (IsMountLimitFailure(text))
        {
            return MountLimitMessage;
        }

        return string.IsNullOrEmpty(text) ? $"wslc exited with code {result.ExitCode}" : text;
    }

    /// <summary>User-facing message for both the explicit wslc mount-limit error and the silent
    /// directory-race symptom. The Compose page detects this to offer a session restart.</summary>
    public const string MountLimitMessage =
        "wslc hit its session bind-mount limit (it leaks a slot per distinct host path, cap 15), so "
        + "this config/secret could not be mounted. Use \"Restart WSL session\" to release the slots, "
        + "then bring the project up again. (Restarting stops all running containers.)";

    /// <summary>
    /// True when a <c>wslc run</c> failure is the session bind-mount limit. wslc leaks a slot per
    /// distinct host bind source (cap 15, never freed until the session is terminated); once
    /// exhausted, new binds either report the explicit limit error or degrade to a runc
    /// <c>mkdir ... read-only file system</c> on the mount source.
    /// </summary>
    public static bool IsMountLimitFailure(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        if (string.Equals(text, MountLimitMessage, StringComparison.Ordinal))
        {
            return true;
        }

        var lower = text.ToLowerInvariant();
        return lower.Contains("too many volumes")
            || (lower.Contains("limit: 15") && lower.Contains("volume"))
            || (lower.Contains("creating mount source path") && lower.Contains("read-only file system"));
    }
}
