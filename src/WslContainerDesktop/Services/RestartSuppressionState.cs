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

using System.Collections.Concurrent;
using WslContainerDesktop.Models;

namespace WslContainerDesktop.Services;

/// <summary>A manual start can consume only the stop intent that preceded that operation.</summary>
public sealed class RestartSuppressionState
{
    /// <summary>
    /// Carries immutable service data between WSL Container Desktop components.
    /// </summary>
    public readonly record struct ResumeToken(string ContainerName, long StopVersion, AutomationSessionOwner? SessionOwner = null);

    private readonly record struct StopKey(AutomationSessionOwner? Owner, string Name);
    private sealed class StopKeyComparer : IEqualityComparer<StopKey>
    {
        public bool Equals(StopKey left, StopKey right) =>
            string.Equals(left.Name, right.Name, StringComparison.Ordinal) &&
            (left.Owner is null && right.Owner is null || AutostartStateStore.SameOwner(left.Owner, right.Owner));
        public int GetHashCode(StopKey key) => HashCode.Combine(
            StringComparer.Ordinal.GetHashCode(key.Name),
            key.Owner is null ? 0 : StringComparer.OrdinalIgnoreCase.GetHashCode(key.Owner.ExecutablePath),
            key.Owner?.SessionName is null ? 0 : StringComparer.Ordinal.GetHashCode(key.Owner.SessionName));
    }

    private readonly ConcurrentDictionary<StopKey, long> _stops = new(new StopKeyComparer());
    private readonly object _pendingGate = new();
    private readonly Dictionary<StopKey, Dictionary<long, string?>> _pendingStops = new(new StopKeyComparer());
    private readonly Dictionary<StopKey, ActionGate> _actionGates = new(new StopKeyComparer());
    private long _version;

    private sealed class ActionGate
    {
        internal readonly SemaphoreSlim Semaphore = new(1, 1);
        internal int References;
    }

    /// <summary>A stop intent held only while the matching container action is in flight.</summary>
    public readonly record struct PendingStop(string ContainerName, long Version,
        AutomationSessionOwner? SessionOwner = null, string? ContainerId = null);

    /// <summary>Raised when a manual stop is recorded for a specific owner.</summary>
    public event Action<string, AutomationSessionOwner?, string?>? Suppressed;

    /// <summary>
    /// Gets whether has suppressed containers for the current app or engine state.
    /// </summary>
    public bool HasSuppressedContainers => !_stops.IsEmpty;

    /// <summary>Whether this particular session has any manual-stop intent.</summary>
    public bool HasSuppressedContainersFor(AutomationSessionOwner? owner)
    {
        lock (_pendingGate)
            return _stops.Keys.Concat(_pendingStops.Keys).Any(key =>
                key.Owner is null && owner is null || AutostartStateStore.SameOwner(key.Owner, owner));
    }
    /// <summary>
    /// Gets version for callers in the service or view-model layer.
    /// </summary>
    public long Version => Volatile.Read(ref _version);

    /// <summary>
    /// Temporarily suppresses restart reactions for a container.
    /// </summary>
    public void Suppress(string containerName, AutomationSessionOwner? owner = null, string? containerId = null)
    {
        var name = Normalize(containerName);
        var version = Interlocked.Increment(ref _version);
        _stops.AddOrUpdate(new StopKey(owner, name), version, (_, current) => Math.Max(current, version));
        Suppressed?.Invoke(name, owner, containerId);
    }

    /// <summary>Temporarily suppresses restart reactions until a manual stop-like action completes.</summary>
    public PendingStop BeginPendingStop(string containerName, AutomationSessionOwner? owner = null,
        string? containerId = null)
    {
        var name = Normalize(containerName);
        var version = Interlocked.Increment(ref _version);
        lock (_pendingGate)
        {
            var key = new StopKey(owner, name);
            if (!_pendingStops.TryGetValue(key, out var versions))
                _pendingStops.Add(key, versions = []);
            versions.Add(version, containerId);
        }
        return new(name, version, owner, containerId);
    }

    /// <summary>Commits a successful manual stop or rolls back a failed action's temporary suppression.</summary>
    public void CompletePendingStop(PendingStop pending, bool success)
    {
        try
        {
            if (success)
                Suppress(pending.ContainerName, pending.SessionOwner, pending.ContainerId);
        }
        finally
        {
            lock (_pendingGate)
            {
                var key = new StopKey(pending.SessionOwner, Normalize(pending.ContainerName));
                if (_pendingStops.TryGetValue(key, out var versions))
                {
                    versions.Remove(pending.Version);
                    if (versions.Count == 0)
                        _pendingStops.Remove(key);
                }
            }
        }
    }

    /// <summary>
    /// Gets whether automatic restart handling is currently suppressed for the container.
    /// </summary>
    public bool IsSuppressed(string containerName, AutomationSessionOwner? owner = null)
    {
        var key = new StopKey(owner, Normalize(containerName));
        if (_stops.ContainsKey(key))
            return true;
        lock (_pendingGate)
            return _pendingStops.ContainsKey(key);
    }

    /// <summary>Whether a successful stop has committed suppression and may forget autostart history.</summary>
    public bool IsCommittedSuppressed(string containerName, AutomationSessionOwner? owner = null) =>
        _stops.ContainsKey(new StopKey(owner, Normalize(containerName)));

    internal bool HasPendingStop(string containerName, AutomationSessionOwner? owner)
    {
        lock (_pendingGate)
            return _pendingStops.ContainsKey(new StopKey(owner, Normalize(containerName)));
    }

    internal void ThrowIfPendingStop(string containerName, AutomationSessionOwner? owner)
    {
        if (HasPendingStop(containerName, owner))
            throw new StartBlockedException("Container_StopInProgress",
                "This container is still stopping. Wait for the action to finish, then try again.");
    }

    internal void ThrowIfStartBlocked(string containerName, AutomationSessionOwner? owner, long startVersion)
    {
        var key = new StopKey(owner, Normalize(containerName));
        lock (_pendingGate)
        {
            if (_pendingStops.ContainsKey(key))
                throw new StartBlockedException("Container_StopInProgress",
                    "This container is still stopping. Wait for the action to finish, then try again.");
            if (_stops.TryGetValue(key, out var stopVersion) && stopVersion > startVersion)
                throw new StartBlockedException("Container_NewerStop",
                    "A newer stop request took precedence. Refresh the container and try again.");
        }
    }

    internal sealed class StartBlockedException(string resourceKey, string fallback)
        : InvalidOperationException(UiText.Get(resourceKey, fallback));

    internal async Task<IDisposable> AcquireActionAsync(
        string containerName, AutomationSessionOwner? owner, CancellationToken ct)
    {
        var key = new StopKey(owner, Normalize(containerName));
        ActionGate gate;
        lock (_pendingGate)
        {
            if (!_actionGates.TryGetValue(key, out gate!))
                _actionGates.Add(key, gate = new ActionGate());
            gate.References++;
        }
        try
        {
            await gate.Semaphore.WaitAsync(ct).ConfigureAwait(false);
            return new ActionLease(this, key, gate);
        }
        catch
        {
            ReleaseAction(key, gate, acquired: false);
            throw;
        }
    }

    private void ReleaseAction(StopKey key, ActionGate gate, bool acquired)
    {
        lock (_pendingGate)
        {
            if (acquired)
                gate.Semaphore.Release();
            if (--gate.References == 0)
            {
                _actionGates.Remove(key);
                gate.Semaphore.Dispose();
            }
        }
    }

    private sealed class ActionLease(RestartSuppressionState owner, StopKey key, ActionGate gate) : IDisposable
    {
        private RestartSuppressionState? _owner = owner;
        public void Dispose() => Interlocked.Exchange(ref _owner, null)?.ReleaseAction(key, gate, acquired: true);
    }

    internal bool IsPendingStop(string name, string id, AutomationSessionOwner owner)
    {
        lock (_pendingGate)
            return _pendingStops.Any(entry =>
                AutostartStateStore.SameOwner(entry.Key.Owner, owner) &&
                !_stops.ContainsKey(entry.Key) &&
                (!string.IsNullOrWhiteSpace(name) &&
                    string.Equals(entry.Key.Name, name.TrimStart('/'), StringComparison.Ordinal) ||
                 !string.IsNullOrWhiteSpace(id) && entry.Value.Values.Any(pendingId =>
                    !string.IsNullOrWhiteSpace(pendingId) &&
                    ContainerIdentity.ResolveId([id], pendingId) is not null)));
    }

    /// <summary>
    /// Records that the next observed restart came from a user-requested start.
    /// </summary>
    public ResumeToken CaptureExplicitStart(string containerName, long maximumVersion = long.MaxValue,
        AutomationSessionOwner? owner = null)
    {
        var name = Normalize(containerName);
        _stops.TryGetValue(new StopKey(owner, name), out var version);
        return new(name, version <= maximumVersion ? version : 0, owner);
    }

    /// <summary>
    /// Clears explicit-start tracking after the restart observation has been consumed.
    /// </summary>
    public bool CompleteExplicitStart(ResumeToken token, bool success)
    {
        if (!success || token.StopVersion == 0)
            return false;
        // Key/value removal is atomic: a stop arriving during the operation wins.
        return ((ICollection<KeyValuePair<StopKey, long>>)_stops)
            .Remove(new(new StopKey(token.SessionOwner, token.ContainerName), token.StopVersion));
    }

    /// <summary>
    /// Records that a restart came from an explicit user start operation used by WSL Container Desktop.
    /// </summary>
    public async Task<CommandResult> RunExplicitStartAsync(string containerName,
        Func<CancellationToken, Task<CommandResult>> operation, CancellationToken ct = default)
    {
        var token = CaptureExplicitStart(containerName);
        var result = await operation(ct).ConfigureAwait(false);
        CompleteExplicitStart(token, result.Success);
        return result;
    }

    private static string Normalize(string containerName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(containerName);
        var name = containerName.TrimStart('/');
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return name;
    }
}
