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
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program. If not, see <https://www.gnu.org/licenses/>.

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using WslContainerDesktop.Models;

namespace WslContainerDesktop.Services;

/// <summary>Opaque in-process, single-use review handle. Serialization exposes only safe evidence.</summary>
public sealed class ComposeReviewToken
{
    /// <summary>Creates a token for one reviewed plan snapshot owned by one supervisor instance.</summary>
    internal ComposeReviewToken(Guid owner, ComposeProject project, ComposeOperationRequest request,
        string stamp, ComposeCompatibilityPreview preview, ComposeReconciliationPlan plan, long maximumStopVersion,
        DateTimeOffset expiresAt, WslcSessionContext.SelectionSnapshot? session, WslcSessionInfo? sessionGeneration,
        bool requireNew)
    {
        Owner = owner;
        Project = project;
        Request = request;
        Stamp = stamp;
        Preview = preview;
        Plan = plan;
        MaximumStopVersion = maximumStopVersion;
        ExpiresAt = expiresAt;
        Session = session;
        SessionGeneration = sessionGeneration;
        RequireNew = requireNew;
    }

    /// <summary>Supervisor instance that issued the token; prevents cross-session replay.</summary>
    internal Guid Owner { get; }
    /// <summary>Desired project snapshot captured at review time.</summary>
    internal ComposeProject Project { get; }
    /// <summary>Operation request snapshot captured at review time.</summary>
    internal ComposeOperationRequest Request { get; }
    /// <summary>Hash of inventory, capabilities and effective plan evidence.</summary>
    internal string Stamp { get; }
    /// <summary>Plan shown to the user during review.</summary>
    internal ComposeReconciliationPlan Plan { get; }
    /// <summary>Suppression-state version used to avoid racing explicit user starts/stops.</summary>
    internal long MaximumStopVersion { get; }
    /// <summary>Session selection captured with the review evidence.</summary>
    internal WslcSessionContext.SelectionSnapshot? Session { get; }
    /// <summary>Active session identity captured with the review evidence.</summary>
    internal WslcSessionInfo? SessionGeneration { get; }
    internal bool RequireNew { get; }
    /// <summary>Atomic single-use marker; non-zero means the review was already applied or refused.</summary>
    internal int Consumed;
    /// <summary>Redacted preview that was shown for confirmation.</summary>
    public ComposeCompatibilityPreview Preview { get; }
    /// <summary>UTC time after which the token must be reviewed again.</summary>
    public DateTimeOffset ExpiresAt { get; }
}

/// <summary>Advisory validation state for a prepared Compose review token.</summary>
public enum ComposePlanValidation { Valid, Blocked, Stale, Cancelled, AlreadyUsed, ForeignToken, Expired }
/// <summary>Final outcome state after attempting to apply a reviewed Compose plan.</summary>
public enum ComposeReviewOutcomeKind { Applied, PartialFailure, Blocked, Stale, Cancelled, AlreadyUsed, ForeignToken, Expired }

/// <summary>Redacted resource that may remain after an apply, used for assistant/UI audit text.</summary>
public sealed record ComposeRetainedResource(string Kind, string Name, string State, string Detail);

/// <summary>Safe for UI/assistant audit. Raw execution state is deliberately assembly-internal.</summary>
public sealed class ComposeReviewOutcome
{
    /// <summary>Overall review outcome.</summary>
    public required ComposeReviewOutcomeKind Kind { get; init; }
    /// <summary>User-facing outcome message with technical values withheld.</summary>
    public required string Message { get; init; }
    /// <summary>Redacted service results safe to show in the UI or assistant response.</summary>
    public IReadOnlyList<ComposeServiceResult> Services { get; init; } = [];
    /// <summary>Resources that were retained or may need manual review after a partial apply.</summary>
    public IReadOnlyList<ComposeRetainedResource> RetainedResources { get; init; } = [];
    /// <summary>True only when the reviewed plan fully applied.</summary>
    public bool AllSucceeded => Kind == ComposeReviewOutcomeKind.Applied;
    /// <summary>Raw execution result kept inside the assembly for callers that need exact state.</summary>
    internal ComposeUpResult? Execution { get; init; }
    /// <summary>Whether preparation or execution may have changed state before an exception.</summary>
    internal bool PreparationOrExecutionMayBePartial { get; init; }
    /// <summary>Projects the review outcome back to a regular compose result for legacy callers.</summary>
    internal ComposeUpResult ToUpResult() => Execution ?? new()
    {
        IsCancelled = Kind == ComposeReviewOutcomeKind.Cancelled,
        Services = [new("Project", false, Message) { Action = ComposeServiceAction.Blocked }],
    };
}

public sealed partial class ComposeProjectSupervisor
{
    /// <summary>Unique owner id for review tokens produced by this supervisor instance.</summary>
    private readonly Guid _reviewOwner = Guid.NewGuid();
    /// <summary>Plan, preview and evidence hash captured atomically under the lifecycle gate.</summary>
    private sealed record ReviewEvidence(ComposeReconciliationPlan Plan, ComposeCompatibilityPreview Preview, string Stamp);

    /// <summary>Read-only review of exactly the shared PlanAsync normalization; never persists intent.</summary>
    public async Task<ComposeReviewToken> PrepareReviewAsync(ComposeProject project,
        ComposeOperationRequest? request = null, CancellationToken ct = default, bool requireNew = false)
    {
        var desired = SnapshotProject(project);
        var maximumStopVersion = _suppression?.Version ?? long.MaxValue;
        var operation = SnapshotRequest(request ?? new());
        await _lifecycleGate.WaitAsync(ct).ConfigureAwait(false);
        using var selection = _sessionContext?.LockSelection();
        try
        {
            if (requireNew && _store.Get(desired.Name) is not null)
                throw new InvalidOperationException(UiText.Get("Deployment_ProjectNameTaken",
                    "A saved Compose project already uses this name. Review the deployment again."));
            PrepareProjectOwner(desired, allowUnassigned: operation.Operation == ComposeLifecycleOperation.Up);
            var session = _sessionContext?.CaptureSnapshot();
            var before = session is { } initial
                ? await FindSessionGenerationAsync(initial.Target, ct).ConfigureAwait(false)
                : null;
            if (session?.Target.Name is not null && before is null)
                throw new InvalidOperationException(UiText.Get("CombinedSession_ActionSessionChanged",
                    "The session changed or is no longer available; refresh before taking action."));
            _capabilities.Invalidate();
            // Resolve and capture evidence together. A plan from before taking the gate must
            // never be approved using a newer inventory/capability stamp.
            var evidence = await ReadReviewEvidenceAsync(desired, operation, ct).ConfigureAwait(false);
            var generation = session is { } captured
                ? await FindSessionGenerationAsync(captured.Target, ct).ConfigureAwait(false)
                : null;
            if (session is not null &&
                (generation is null && evidence.Preview.CanApply || before is not null && generation != before))
                throw new InvalidOperationException(UiText.Get("CombinedSession_ActionSessionChanged",
                    "The session changed or is no longer available; refresh before taking action."));
            var preview = evidence.Preview with
            {
                HasSessionScope = session is not null,
                SessionName = session?.Target.Name,
            };
            return new(_reviewOwner, desired, operation, evidence.Stamp, preview, evidence.Plan,
                maximumStopVersion, _reviewClock.GetUtcNow().AddMinutes(10), session, generation, requireNew);
        }
        finally { _lifecycleGate.Release(); }
    }

    /// <summary>Advisory validation only. ApplyReviewedAsync always repeats this under the lifecycle gate.</summary>
    public async Task<ComposePlanValidation> ValidateReviewAsync(ComposeReviewToken token, CancellationToken ct = default)
    {
        if (token.Owner != _reviewOwner) return ComposePlanValidation.ForeignToken;
        if (Volatile.Read(ref token.Consumed) != 0) return ComposePlanValidation.AlreadyUsed;
        if (token.RequireNew && _store.Get(token.Project.Name) is not null) return ComposePlanValidation.Stale;
        if (ct.IsCancellationRequested) return ComposePlanValidation.Cancelled;
        if (_reviewClock.GetUtcNow() >= token.ExpiresAt) return ComposePlanValidation.Expired;
        if (!token.Preview.CanApply) return ComposePlanValidation.Blocked;
        try { await _lifecycleGate.WaitAsync(ct).ConfigureAwait(false); }
        catch (OperationCanceledException) { return ComposePlanValidation.Cancelled; }
        using var selection = _sessionContext?.LockSelection();
        try
        {
            if (Volatile.Read(ref token.Consumed) != 0) return ComposePlanValidation.AlreadyUsed;
            if (!IsReviewedSessionCurrent(token)) return ComposePlanValidation.Stale;
            if (!await IsReviewedGenerationCurrentAsync(token, ct).ConfigureAwait(false)) return ComposePlanValidation.Stale;
            _capabilities.Invalidate();
            var evidence = await ReadReviewEvidenceAsync(SnapshotProject(token.Project), token.Request, ct).ConfigureAwait(false);
            if (!await IsReviewedGenerationCurrentAsync(token, ct).ConfigureAwait(false)) return ComposePlanValidation.Stale;
            return _reviewClock.GetUtcNow() >= token.ExpiresAt ? ComposePlanValidation.Expired :
                !evidence.Preview.CanApply ? ComposePlanValidation.Blocked :
                token.Stamp == evidence.Stamp ? ComposePlanValidation.Valid : ComposePlanValidation.Stale;
        }
        catch (OperationCanceledException) { return ComposePlanValidation.Cancelled; }
        finally { _lifecycleGate.Release(); }
    }

    /// <summary>
    /// Consumes a reviewed snapshot once. Cancellation, refusal, blockers and stale evidence perform
    /// no workload/settings mutations. A caller cannot supply an edited plan or bypass blockers.
    /// </summary>
    public Task<ComposeReviewOutcome> ApplyReviewedAsync(ComposeReviewToken token, bool confirmed,
        bool saveReplicaOverrides = false, CancellationToken ct = default) =>
        ApplyReviewedAsync(token, confirmed, saveReplicaOverrides, null, ct);

    internal async Task<ComposeReviewOutcome> ApplyReviewedAsync(ComposeReviewToken token, bool confirmed,
        bool saveReplicaOverrides, Action<ComposeServiceResult>? onServiceSucceeded, CancellationToken ct)
    {
        if (token.Owner != _reviewOwner) return ReviewRefusal(ComposeReviewOutcomeKind.ForeignToken);
        if (Interlocked.Exchange(ref token.Consumed, 1) != 0) return ReviewRefusal(ComposeReviewOutcomeKind.AlreadyUsed);
        if (!confirmed || ct.IsCancellationRequested) return ReviewRefusal(ComposeReviewOutcomeKind.Cancelled);
        if (_reviewClock.GetUtcNow() >= token.ExpiresAt) return ReviewRefusal(ComposeReviewOutcomeKind.Expired);
        if (!token.Preview.CanApply)
            return new()
            {
                Kind = ComposeReviewOutcomeKind.Blocked,
                Message = "Compatibility checks blocked deployment. Resolve the blockers and review again.",
                Execution = !token.Plan.CanApply ? RejectedPlan(token.Plan) : null,
            };
        var maximumStopVersion = token.MaximumStopVersion;
        try { await _lifecycleGate.WaitAsync(ct).ConfigureAwait(false); }
        catch (OperationCanceledException) { return ReviewRefusal(ComposeReviewOutcomeKind.Cancelled); }
        using var selection = _sessionContext?.LockSelection();
        try
        {
            if (token.RequireNew && _store.Get(token.Project.Name) is not null) return ReviewRefusal(ComposeReviewOutcomeKind.Stale);
            if (!IsReviewedSessionCurrent(token)) return ReviewRefusal(ComposeReviewOutcomeKind.Stale);
            if (!await IsReviewedGenerationCurrentAsync(token, ct).ConfigureAwait(false)) return ReviewRefusal(ComposeReviewOutcomeKind.Stale);
            _capabilities.Invalidate();
            var desired = SnapshotProject(token.Project);
            var evidence = await ReadReviewEvidenceAsync(desired, token.Request, ct).ConfigureAwait(false);
            if (_reviewClock.GetUtcNow() >= token.ExpiresAt) return ReviewRefusal(ComposeReviewOutcomeKind.Expired);
            if (!evidence.Preview.CanApply) return ReviewRefusal(ComposeReviewOutcomeKind.Blocked);
            if (evidence.Stamp != token.Stamp) return ReviewRefusal(ComposeReviewOutcomeKind.Stale);
            if (!await IsReviewedGenerationCurrentAsync(token, ct).ConfigureAwait(false)) return ReviewRefusal(ComposeReviewOutcomeKind.Stale);
            ct.ThrowIfCancellationRequested();
            desired.AppliedStateKnown = true;
            if (token.Request.Operation == ComposeLifecycleOperation.Up)
                desired.ImportedOnly = false;
            if (token.RequireNew && !_store.TryAddNew(desired))
                return ReviewRefusal(ComposeReviewOutcomeKind.Stale);
            if (saveReplicaOverrides && token.Request.Operation == ComposeLifecycleOperation.Up)
            {
                foreach (var pair in token.Request.Replicas) desired.ReplicaOverrides[pair.Key] = pair.Value;
                _store.Save(desired);
            }

            var result = token.Request.Operation == ComposeLifecycleOperation.Up
                ? await UpCoreAsync(desired, maximumStopVersion, ct, token.Request, evidence.Plan, onServiceSucceeded).ConfigureAwait(false)
                : await ExistingCoreAsync(desired, token.Request, maximumStopVersion, ct, evidence.Plan).ConfigureAwait(false);
            var projection = new ComposePreviewProjection(desired);
            return new()
            {
                Kind = result.IsCancelled ? ComposeReviewOutcomeKind.Cancelled :
                    result.AllSucceeded ? ComposeReviewOutcomeKind.Applied : ComposeReviewOutcomeKind.PartialFailure,
                Message = result.IsCancelled ? "Apply cancelled; refresh actual state before retrying." :
                    result.AllSucceeded ? "Reviewed plan applied." : "Apply incomplete; review actual state before retrying.",
                Services = result.Services.Select(s => s with
                {
                    Service = projection.Redact(s.Service),
                    Detail = s.Success ? "Reviewed instance action completed." :
                        "Instance action did not complete. Refresh actual state before retrying; technical values withheld.",
                    Warning = s.Warning is null ? null : "Execution reported a warning; refresh actual state before retrying.",
                    ContainerId = null,
                    Outcome = s.Outcome ?? (s.Success
                        ? s.Action switch
                        {
                            ComposeServiceAction.Keep => ComposeInstanceOutcome.Reused,
                            ComposeServiceAction.Stop => ComposeInstanceOutcome.Stopped,
                            ComposeServiceAction.Remove => ComposeInstanceOutcome.Removed,
                            _ => ComposeInstanceOutcome.Started,
                        }
                        : s.Action == ComposeServiceAction.Blocked ? ComposeInstanceOutcome.Skipped : ComposeInstanceOutcome.Failed),
                }).ToList().AsReadOnly(),
                RetainedResources = token.Request.Operation == ComposeLifecycleOperation.Up
                    ? RetainedReviewResources(desired, evidence.Plan, result.AllSucceeded) : [],
                Execution = result,
            };
        }
        catch (OperationCanceledException) when (onServiceSucceeded is null)
        {
            return new() { Kind = ComposeReviewOutcomeKind.Cancelled,
                Message = "Apply cancelled. Preparation or execution may have completed partially; refresh actual state before retrying.",
                PreparationOrExecutionMayBePartial = true,
                RetainedResources = token.Request.Operation == ComposeLifecycleOperation.Up
                    ? RetainedReviewResources(token.Project, token.Plan, false) : [] };
        }
        catch (Exception) when (onServiceSucceeded is null)
        {
            // Never log the exception: engine failures can echo environment/stdin or file contents.
            _logger.LogWarning("Reviewed Compose apply failed. Preparation or execution may be partial; refresh actual state before retrying. Technical values withheld.");
            return new()
            {
                Kind = ComposeReviewOutcomeKind.PartialFailure,
                Message = "Apply failed. Preparation or execution may have completed partially; refresh actual state and review again. Technical values withheld.",
                PreparationOrExecutionMayBePartial = true,
                RetainedResources = token.Request.Operation == ComposeLifecycleOperation.Up
                    ? RetainedReviewResources(token.Project, token.Plan, false) : [],
            };
        }
        finally { _lifecycleGate.Release(); }
    }

    private bool IsReviewedSessionCurrent(ComposeReviewToken token) =>
        token.Session is null
            ? _sessionContext is null
            : _sessionContext is not null && _sessionContext.TryApply(token.Session.Value, static () => { });

    private async Task<bool> IsReviewedGenerationCurrentAsync(ComposeReviewToken token, CancellationToken ct)
    {
        if (token.Session is null)
            return _sessionContext is null;
        var current = await FindSessionGenerationAsync(token.Session.Value.Target, ct).ConfigureAwait(false);
        return current is not null && current == token.SessionGeneration;
    }

    private async Task<WslcSessionInfo?> FindSessionGenerationAsync(WslcSessionTarget target, CancellationToken ct)
    {
        var name = target.Name ?? WslcSessionActionGuard.ResolveDefaultSessionName();
        var info = await _wslc.GetSystemInfoAsync(ct).ConfigureAwait(false);
        var matches = info.Server.Sessions.Where(session =>
            string.Equals(session.Name, name, StringComparison.Ordinal)).Take(2).ToArray();
        return matches.Length == 1 && matches[0].ID > 0 && matches[0].CreatorPid > 0 ? matches[0] : null;
    }

    /// <summary>Builds redacted retained-resource notes for successful or partial reviewed apply.</summary>
    private static IReadOnlyList<ComposeRetainedResource> RetainedReviewResources(
        ComposeProject project, ComposeReconciliationPlan plan, bool completed)
    {
        var projection = new ComposePreviewProjection(project);
        var resources = ResourcesForPlan(project, plan);
        var state = completed ? "retained" : "unverified";
        var detail = completed ? "Available after reviewed apply; not removed." :
            "May remain after partial preparation/execution. Refresh inventory before cleanup; do not delete automatically.";
        return resources.Networks.Select(n => new ComposeRetainedResource("network", projection.Redact(n.Name), state,
                n.External ? "External resource; never deleted by this operation. " + detail : detail))
            .Concat(resources.Volumes.Select(v => new ComposeRetainedResource("volume", projection.Redact(v.Name), state,
                v.External ? "External resource; never deleted by this operation. " + detail : detail)))
            .Concat(plan.Services.SelectMany(p => p.Service.Options.Volumes).Distinct(StringComparer.Ordinal)
                .Select(mount => new ComposeRetainedResource("mount", projection.Redact(mount), "not_removed",
                    "Mounted storage is not deleted by this operation. Workloads may have changed its contents.")))
            .Concat(completed ? [] : plan.Services.Where(p => p.DesiredReplicas > 0)
                .Select(p => new ComposeRetainedResource("container", projection.Redact(p.ContainerName), "unverified", detail)))
            .ToList().AsReadOnly();
    }

    /// <summary>Creates a no-mutation outcome for stale, expired, cancelled or otherwise refused reviews.</summary>
    private static ComposeReviewOutcome ReviewRefusal(ComposeReviewOutcomeKind kind) => new()
    {
        Kind = kind,
        Message = kind switch
        {
            ComposeReviewOutcomeKind.Stale => "Inventory, capabilities or saved settings changed. Nothing applied; review again.",
            ComposeReviewOutcomeKind.Blocked => "Compatibility checks blocked deployment. Resolve the blockers and review again.",
            ComposeReviewOutcomeKind.Cancelled => "Review cancelled. No new apply was authorized.",
            ComposeReviewOutcomeKind.AlreadyUsed => "This review was already consumed. Create a fresh review.",
            ComposeReviewOutcomeKind.ForeignToken => "This review belongs to another supervisor. Create a fresh review.",
            ComposeReviewOutcomeKind.Expired => "This review expired after ten minutes. Nothing applied; create a fresh review.",
            _ => "Apply failed. Preparation or execution may have completed partially; refresh actual state and review again. Technical values withheld.",
        },
    };

    /// <summary>Reads all plan evidence used both for preview display and stale-review detection.</summary>
    private async Task<ReviewEvidence> ReadReviewEvidenceAsync(ComposeProject desired,
        ComposeOperationRequest request, CancellationToken ct)
    {
        var safe = new ComposePreviewProjection(desired);
        var rows = new List<ComposeCompatibilitySetting>();
        var plan = new ComposeReconciliationPlan();
        var effective = desired;
        var evidence = new List<string>();
        void Block(string key, string reason) => rows.Add(new("Project", key, ComposeSettingDisposition.Blocked,
            "Not applied", reason, "Read-only preflight"));
        try
        {
            var stored = _store.Get(desired.Name);
            var saved = stored is null ? null : SnapshotProject(stored);
            evidence.Add(JsonSerializer.Serialize(saved));
            InheritPersistedState(desired, saved);
            effective = request.Operation == ComposeLifecycleOperation.Up ? desired : ExistingProject(desired);
            // PlanAsync and apply both call this same resolver, never a preview-specific planner.
            plan = await ReadResolvedPlanAsync(effective, request, ct).ConfigureAwait(false);
            var capabilities = await _capabilities.GetAsync(ct).ConfigureAwait(false);
            evidence.Add(JsonSerializer.Serialize(new
            {
                capabilities.ExecutablePath, capabilities.Version,
                Features = Enum.GetValues<WslcFeature>().Select(f => new { Feature = f, capabilities[f].Support }),
            }));
            if (request.Operation == ComposeLifecycleOperation.Up)
            {
                var resources = ResourcesForPlan(effective, plan);
                var networkNames = (await _wslc.ListNetworksAsync(ct).ConfigureAwait(false))
                    .Select(network => network.Name).ToHashSet(StringComparer.Ordinal);
                var volumeNames = (await _wslc.ListVolumesAsync(ct).ConfigureAwait(false))
                    .Select(volume => volume.Name).ToHashSet(StringComparer.Ordinal);
                foreach (var network in resources.Networks)
                    await ResourceAsync("network", network.Name, network.External,
                        networkNames.Contains(network.Name)
                            ? await _wslc.InspectNetworkAsync(network.Name, ct).ConfigureAwait(false)
                            : null, network.Driver,
                        $"subnet: {network.Subnet ?? "engine default"}; gateway: {network.Gateway ?? "engine default"}; " +
                        $"IP range: {network.IpRange ?? "engine default"}; driver options: {network.DriverOpts.Count}; labels: {network.Labels.Count}").ConfigureAwait(false);
                foreach (var volume in resources.Volumes)
                    await ResourceAsync("volume", volume.Name, volume.External,
                        volumeNames.Contains(volume.Name)
                            ? await _wslc.InspectVolumeAsync(volume.Name, ct).ConfigureAwait(false)
                            : null, volume.Driver,
                        $"driver options: {volume.DriverOpts.Count}; labels: {volume.Labels.Count}").ConfigureAwait(false);
                foreach (var entry in plan.Services.Where(p => p.ContainerId is not null &&
                    (p.Action == ComposeServiceAction.Recreate || p.ImageAction == ComposeImageAction.Pull)))
                {
                    var options = entry.Service.Options.Clone();
                    await PreserveAnonymousVolumesAsync(effective, entry, options, ct).ConfigureAwait(false);
                    evidence.Add(JsonSerializer.Serialize(options.Volumes));
                }
                var inventory = await _wslc.ListContainersAsync(all: true, ct).ConfigureAwait(false);
                evidence.Add(JsonSerializer.Serialize(inventory.OrderBy(c => c.Id).Select(c =>
                    new { c.Id, c.Name, c.StateValue, c.PortsKnown, c.Ports })));
                var portBlocker = ValidatePublishedPorts(plan, inventory);
                if (portBlocker is not null) Block("ports", portBlocker);
            }
            evidence.Add(JsonSerializer.Serialize(effective));
            evidence.Add(JsonSerializer.Serialize(request));
            evidence.Add(JsonSerializer.Serialize(plan));
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            // OS/engine errors may echo arbitrary stdin, environment or credentials. Do not turn
            // an unknown engine error into a copyable raw diagnostic; only curated errors survive.
            Block("preflight", ex is ComposeConfigurationException
                ? safe.Redact(ex.Message)
                : "Input, inventory, resource, image or storage validation failed. Check the configuration and engine availability; technical values withheld.");
        }
        var preview = safe.Create(effective, request, plan, rows);
        return new(plan, preview, Hash(string.Join("\n", evidence)));

        Task ResourceAsync(string kind, string name, bool external, CommandResult? result, string? driver, string declaration)
        {
            var missing = result is null;
            if (missing && external)
                Block(kind, "A required external resource is missing.");
            else if (result is { Success: false })
                Block(kind, "Resource inventory is unavailable (Unknown), not empty.");
            if (result is { Success: true })
            {
                using var json = JsonDocument.Parse(result.StandardOutput);
                var root = json.RootElement;
                if (root.ValueKind == JsonValueKind.Array) root = root.EnumerateArray().Single();
                if (root.ValueKind != JsonValueKind.Object) throw new InvalidOperationException();
                if (driver is not null)
                {
                    if (!TryProperty(root, "Driver", out var actual) || actual.ValueKind != JsonValueKind.String)
                        Block(kind, "Existing resource driver metadata is Unknown; the desired driver cannot be verified.");
                    else if (actual.GetString() != driver)
                        Block(kind, "Existing resource driver conflicts with the desired declaration.");
                }
                if (!external)
                {
                    if (!TryProperty(root, "Labels", out var labels) || labels.ValueKind != JsonValueKind.Object ||
                        !labels.TryGetProperty(ComposeProject.ProjectLabel, out var owner) || owner.ValueKind != JsonValueKind.String)
                        Block(kind, "Existing resource ownership is Unknown. Verify it and declare it external, or use a different name.");
                    else if (owner.GetString() != desired.Name)
                        Block(kind, "A resource with this name is owned by another project. Use an explicit external declaration or a different name.");
                }
            }
            evidence.Add($"{kind}:{name}:{result?.Success}:{(result is { Success: true } ? result.StandardOutput : missing.ToString())}");
            rows.Add(new("Project", kind, result is { Success: false } || (missing && external)
                ? ComposeSettingDisposition.Blocked : ComposeSettingDisposition.Supported,
                $"{name}; external: {external}; driver: {driver ?? "engine default"}; {declaration}",
                (result is { Success: true } ? external ? "Existing external resource; never deleted." : "Existing resource retained; not destructively reconfigured." :
                missing && !external ? "Will be created after confirmation." : "Unavailable; cannot proceed.") +
                " Driver-option and label values are withheld. Creation-only settings are not reapplied to existing resources.",
                $"Resolved {kind} declaration"));
            return Task.CompletedTask;
        }
    }

    /// <summary>Reads a JSON property case-insensitively from engine inspect output.</summary>
    private static bool TryProperty(JsonElement root, string name, out JsonElement value)
    {
        foreach (var property in root.EnumerateObject())
            if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) { value = property.Value; return true; }
        value = default;
        return false;
    }

    /// <summary>Detects obvious host-port conflicts before starting selected Compose instances.</summary>
    internal static string? ValidatePublishedPorts(ComposeReconciliationPlan plan, IReadOnlyList<ContainerInfo> inventory)
    {
        var ports = new List<(string Host, int Port, string Protocol, string Instance)>();
        foreach (var entry in plan.Services.Where(p => p.Action != ComposeServiceAction.Remove && p.DesiredReplicas > 0))
        foreach (var mapping in entry.Service.Options.PortMappings)
        {
            var match = Regex.Match(mapping, @"^(?:(?<host>\[[^\]]+\]|[^:]+):)?(?<port>\d+):\d+(?:/(?<protocol>tcp|udp))?$");
            if (!match.Success)
            {
                if (mapping.Contains(':')) return "Published port syntax cannot be validated. Expand published ranges into individual numeric mappings and review again.";
                continue; // Container-only port; not a published binding.
            }
            var host = match.Groups["host"].Value.Trim('[', ']');
            var port = int.Parse(match.Groups["port"].Value, System.Globalization.CultureInfo.InvariantCulture);
            var protocol = match.Groups["protocol"].Success ? match.Groups["protocol"].Value : "tcp";
            if (port == 0) continue;
            bool Overlap(string? other) => DeploymentConflictResolver.PublishedAddressesOverlap(host, other);
            if (ports.Any(p => p.Port == port && p.Protocol == protocol && Overlap(p.Host)))
                return "Selected instances have conflicting published host bindings.";
            // The instance's own container is not a conflict. Inventory lists 12-character short IDs
            // while the plan holds the full ID from inspect, so compare with ResolveId, not ==.
            foreach (var container in inventory.Where(c => c.State == ContainerState.Running &&
                (entry.ContainerId is null || ContainerIdentity.ResolveId([c.Id], entry.ContainerId) != c.Id)))
            {
                if (!container.PortsKnown) return "Published-port inventory is Unknown; bindings cannot be safely validated.";
                if (container.Ports.Any(p => p.HostPort == port &&
                    DeploymentConflictResolver.PublishedProtocolsOverlap(protocol, DeploymentConflictResolver.PublishedInventoryProtocol(p)) &&
                    Overlap(p.BindingAddress)))
                    return "Published host binding is already occupied by another running instance. Stop the conflicting instance and review again; planned removal does not guarantee release before startup.";
            }
            ports.Add((host, port, protocol, entry.InstanceKey));
        }
        return null;
    }

    /// <summary>Computes the evidence hash used to reject stale review tokens.</summary>
    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
