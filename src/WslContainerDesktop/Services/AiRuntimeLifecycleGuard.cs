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

using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using WslContainerDesktop.Models;

namespace WslContainerDesktop.Services;

/// <summary>Coordinates app-managed local AI lifecycle changes with AI requests and settings.</summary>
public sealed class AiRuntimeLifecycleGuard
{
    private readonly ISettingsService _settings;
    private readonly AiLocalEndpointGuard _endpointGuard;
    private readonly Action _invalidateCapabilities;
    private readonly Func<Action, Task> _dispatch;
    private readonly TimeSpan _drainTimeout;
    private readonly SemaphoreSlim _mutations = new(1, 1);
    private int _busy;
    private long _version;

#if !WSLCD_TEST_NO_DISPATCHER
    /// <summary>Creates the guard using the UI thread for settings and binding updates.</summary>
    public AiRuntimeLifecycleGuard(ISettingsService settings, AiLocalEndpointGuard endpointGuard,
        IAiCapabilityService capabilities, Microsoft.UI.Dispatching.DispatcherQueue dispatcher)
        : this(settings, endpointGuard, capabilities.Invalidate, action => DispatchAsync(dispatcher, action))
    {
    }

    private static Task DispatchAsync(Microsoft.UI.Dispatching.DispatcherQueue dispatcher, Action action)
    {
        if (dispatcher.HasThreadAccess)
        {
            action();
            return Task.CompletedTask;
        }
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!dispatcher.TryEnqueue(() =>
        {
            try { action(); completion.TrySetResult(); }
            catch (Exception ex) { completion.TrySetException(ex); }
        }))
            throw new AiRuntimeProtectionException("LocalAi_LifecycleUiUnavailable",
                "The app could not update AI settings, so the action was not started.");
        return completion.Task;
    }
#endif

    internal AiRuntimeLifecycleGuard(ISettingsService settings, AiLocalEndpointGuard endpointGuard,
        Action invalidateCapabilities, Func<Action, Task> dispatch, TimeSpan? drainTimeout = null)
    {
        _settings = settings;
        _endpointGuard = endpointGuard;
        _invalidateCapabilities = invalidateCapabilities;
        _dispatch = dispatch;
        _drainTimeout = drainTimeout ?? TimeSpan.FromSeconds(10);
    }

    /// <summary>Whether provider configuration is locked during a local AI lifecycle change.</summary>
    public bool IsBusy => Volatile.Read(ref _busy) != 0;

    /// <summary>Changes whenever an operation starts protecting the managed runtime.</summary>
    public long Version => Volatile.Read(ref _version);

    /// <summary>Raised on the UI thread when the lock or selected provider changes.</summary>
    public event EventHandler? Changed;

    internal async Task<MutationLease> AcquireAsync(CancellationToken ct)
    {
        await _mutations.WaitAsync(ct).ConfigureAwait(false);
        return new MutationLease(this);
    }

    internal Task<T> RunContainerAsync<T>(string reference,
        Func<string, CancellationToken, Task<CommandResult>> inspect,
        Func<string, CancellationToken, Task<T>> action, bool releasesEndpoint, CancellationToken ct) =>
        RunContainerWithIdentityAsync(reference, inspect,
            (identity, token) => action(identity.Id, token), releasesEndpoint, ct);

    internal async Task<T> RunContainerWithIdentityAsync<T>(string reference,
        Func<string, CancellationToken, Task<CommandResult>> inspect,
        Func<RuntimeIdentity, CancellationToken, Task<T>> action, bool releasesEndpoint, CancellationToken ct)
    {
        var initial = await ReadIdentityAsync(reference, inspect, ct).ConfigureAwait(false);
        if (!initial.Managed && (!releasesEndpoint || !initial.ReleasesLocalAiEndpoint))
            return await action(initial, ct).ConfigureAwait(false);

        await using var mutation = await AcquireAsync(ct).ConfigureAwait(false);
        await VerifyIdentityAsync(initial, inspect, ct).ConfigureAwait(false);
        if (releasesEndpoint)
            await mutation.ProtectAsync(ct).ConfigureAwait(false);
        await VerifyIdentityAsync(initial, inspect, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return await action(initial, ct).ConfigureAwait(false);
    }

    internal async Task<T> RunSessionAsync<T>(
        Func<CancellationToken, Task<IReadOnlyList<ContainerInfo>>> list,
        Func<string, CancellationToken, Task<CommandResult>> inspect,
        Func<CancellationToken, Task<T>> action, bool stoppedOnly, CancellationToken ct)
    {
        await using var mutation = await AcquireAsync(ct).ConfigureAwait(false);
        Interlocked.Increment(ref _version);
        var runtime = await FindRuntimeAsync(list, inspect, stoppedOnly, ct).ConfigureAwait(false);
        if (runtime is not null)
        {
            await mutation.ProtectAsync(ct).ConfigureAwait(false);
            await VerifyIdentityAsync(runtime, inspect, ct).ConfigureAwait(false);
        }
        ct.ThrowIfCancellationRequested();
        return await action(ct).ConfigureAwait(false);
    }

    internal async Task<(T Result, bool InventoryUnavailable)> RunAllSessionsAsync<T>(
        WslcSessionInventoryReader reader,
        Func<WslcSessionInfo, string, IWslcService> createClient,
        Func<CancellationToken, Task<T>> action, Action<Exception> reportInventoryFailure, CancellationToken ct)
    {
        await using var mutation = await AcquireAsync(ct).ConfigureAwait(false);
        Interlocked.Increment(ref _version);
        var executable = reader.CurrentExecutablePath;
        var foundRuntime = false;
        var inventoryUnavailable = false;
        try
        {
            var discoveredAt = DateTimeOffset.UtcNow;
            var sessions = await reader.DiscoverAsync(ct).ConfigureAwait(false);
            var inventories = await reader.ReadContainersAsync(sessions, sessions, executable, discoveredAt, ct).ConfigureAwait(false);
            if (inventories.Any(item => !item.IsComplete))
                throw Unverified();
            foreach (var inventory in inventories)
            {
                var client = createClient(inventory.Session, executable);
                var runtime = await FindRuntimeAsync(
                    _ => Task.FromResult(inventory.Containers.Items!),
                    (id, token) => client.InspectContainerAsync(id, token), false, ct).ConfigureAwait(false);
                foundRuntime |= runtime is not null;
            }
            var current = await reader.DiscoverAsync(ct).ConfigureAwait(false);
            if (!string.Equals(executable, reader.CurrentExecutablePath, StringComparison.OrdinalIgnoreCase) ||
                current.Count != sessions.Count || sessions.Any(expected => !current.Any(actual =>
                    actual.ID == expected.ID && actual.CreatorPid == expected.CreatorPid &&
                    string.Equals(actual.Name, expected.Name, StringComparison.Ordinal))))
                throw ChangedRuntime();
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && WslcSessionInventoryErrors.IsSessionFailure(ex))
        {
            reportInventoryFailure(ex);
            inventoryUnavailable = true;
        }

        if (foundRuntime || inventoryUnavailable)
            await mutation.ProtectAsync(ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return (await action(ct).ConfigureAwait(false), inventoryUnavailable);
    }

    internal async Task<RuntimeIdentity?> FindRuntimeAsync(
        Func<CancellationToken, Task<IReadOnlyList<ContainerInfo>>> list,
        Func<string, CancellationToken, Task<CommandResult>> inspect,
        bool stoppedOnly, CancellationToken ct)
    {
        var containers = await list(ct).ConfigureAwait(false);
        if (containers.Any(container => string.IsNullOrWhiteSpace(container.Id) ||
                                        string.IsNullOrWhiteSpace(container.Name)))
            throw Unverified();
        var candidates = containers.Where(container => string.Equals(container.Name.TrimStart('/'),
            LocalAiSetupService.ManagedContainerName, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (candidates.Length > 1)
            throw Unverified();
        if (candidates.Length == 0 || stoppedOnly && candidates[0].State == ContainerState.Running)
            return null;
        var identity = await ReadIdentityAsync(candidates[0].Id, inspect, ct).ConfigureAwait(false);
        if (!string.Equals(identity.Name, candidates[0].Name.TrimStart('/'), StringComparison.Ordinal))
            throw ChangedRuntime();
        return identity.Managed ? identity : null;
    }

    internal static async Task VerifyIdentityAsync(RuntimeIdentity expected,
        Func<string, CancellationToken, Task<CommandResult>> inspect, CancellationToken ct)
    {
        var current = await ReadIdentityAsync(expected.Id, inspect, ct).ConfigureAwait(false);
        if (current != expected)
            throw ChangedRuntime();
    }

    private static async Task<RuntimeIdentity> ReadIdentityAsync(string reference,
        Func<string, CancellationToken, Task<CommandResult>> inspect, CancellationToken ct)
    {
        var result = await inspect(reference, ct).ConfigureAwait(false);
        if (!result.Success)
            throw Unverified();
        using var document = ParseInspection(result.StandardOutput);
        var root = document.RootElement;
        if (root.ValueKind == JsonValueKind.Array && root.GetArrayLength() == 1)
            root = root[0];
        if (root.ValueKind != JsonValueKind.Object)
            throw Unverified();
        var id = Text(root, "Id");
        var name = Text(root, "Name").TrimStart('/');
        if (!(id.Length == 64 && id.All(char.IsAsciiHexDigit) || Guid.TryParse(id, out _)) ||
            string.IsNullOrWhiteSpace(name) ||
            ContainerIdentity.ResolveId([id], reference) is null &&
            !string.Equals(name, reference.TrimStart('/'), StringComparison.Ordinal))
            throw Unverified();
        var config = Property(root, "Config");
        var labels = Property(config, "Labels");
        var rootLabels = Property(root, "Labels");
        if (labels.ValueKind == JsonValueKind.Undefined)
            labels = rootLabels;
        if (labels.ValueKind is not (JsonValueKind.Object or JsonValueKind.Null))
            throw Unverified();
        var owner = Text(labels, LocalAiSetupService.OwnerLabel);
        var operation = Text(labels, LocalAiSetupService.OperationLabel);
        if (rootLabels.ValueKind != JsonValueKind.Undefined &&
            (rootLabels.ValueKind is not (JsonValueKind.Object or JsonValueKind.Null) ||
             Text(rootLabels, LocalAiSetupService.OwnerLabel) != owner ||
             Text(rootLabels, LocalAiSetupService.OperationLabel) != operation))
            throw Unverified();
        var hasPortMetadata = ContainerPortParser.TryInspect(root,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true }, out var ports);
        var releasesLocalAiEndpoint = !hasPortMetadata ||
            ports.Any(port => port.HostPort == LocalAiSetupService.Port &&
                port.Protocol == (int)ProtocolType.Tcp && IsLoopbackOrWildcardBinding(port.BindingAddress));
        return new RuntimeIdentity(id, name, owner == "local-ai", operation, releasesLocalAiEndpoint);
    }

    private static bool IsLoopbackOrWildcardBinding(string? binding)
    {
        if (string.IsNullOrWhiteSpace(binding))
            return true;
        if (!IPAddress.TryParse(binding.Trim('[', ']'), out var address))
            return true;
        return IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any);
    }

    private static JsonDocument ParseInspection(string output)
    {
        try { return JsonDocument.Parse(output); }
        catch (JsonException ex) { throw Unverified(ex); }
    }

    private static JsonElement Property(JsonElement root, string name)
    {
        if (root.ValueKind != JsonValueKind.Object)
            return default;
        JsonElement found = default;
        foreach (var property in root.EnumerateObject())
        {
            if (!string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                continue;
            if (found.ValueKind != JsonValueKind.Undefined)
                throw Unverified();
            found = property.Value;
        }
        return found;
    }

    private static string Text(JsonElement root, string name)
    {
        var value = Property(root, name);
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() ?? string.Empty,
            JsonValueKind.Null or JsonValueKind.Undefined => string.Empty,
            _ => throw Unverified(),
        };
    }

    internal static AiRuntimeProtectionException Unverified(Exception? inner = null) => new("LocalAi_LifecycleUnverified",
        "The container could not be verified, so the action was not started. Refresh and try again.", inner);

    private static AiRuntimeProtectionException ChangedRuntime() => new("LocalAi_LifecycleChanged",
        "The local AI runtime changed while the action was being prepared. Refresh and try again.");

    internal sealed record RuntimeIdentity(string Id, string Name, bool Managed, string Operation,
        bool ReleasesLocalAiEndpoint = false);

    internal sealed class MutationLease(AiRuntimeLifecycleGuard owner) : IAsyncDisposable
    {
        private IDisposable? _suspension;
        private bool _configurationLocked;
        private bool _disposed;

        internal async Task ProtectAsync(CancellationToken ct)
        {
            if (_disposed || _configurationLocked)
                throw new InvalidOperationException("The local AI lifecycle lease is not available.");
            AiChatConfiguration? snapshot = null;
            await owner._dispatch(() =>
            {
                Volatile.Write(ref owner._busy, 1);
                Interlocked.Increment(ref owner._version);
                _configurationLocked = true;
                owner.Changed?.Invoke(owner, EventArgs.Empty);
                if (owner._settings.HasLoadError)
                    throw SaveFailed();
                if (owner._settings.AiProvider != AiProviderKind.None)
                    snapshot = AiConversationContext.Capture(owner._settings, owner._settings.AiProvider);
            }).ConfigureAwait(false);

            bool matches;
            try
            {
                matches = snapshot is not null &&
                    await owner._endpointGuard.MatchesPortAsync(snapshot.Endpoint, LocalAiSetupService.Port, ct)
                        .ConfigureAwait(false);
            }
            catch (AiEndpointResolutionException ex)
            {
                throw new AiRuntimeProtectionException("LocalAi_LifecycleAddressUnverified",
                    "The selected AI address could not be verified, so the action was not started.", ex);
            }

            await owner._dispatch(() =>
            {
                ct.ThrowIfCancellationRequested();
                var current = owner._settings.AiProvider == AiProviderKind.None ? null :
                    AiConversationContext.Capture(owner._settings, owner._settings.AiProvider);
                if (current != snapshot)
                    throw new AiRuntimeProtectionException("LocalAi_LifecycleSettingsChanged",
                        "AI settings changed while the action was being prepared. Try again.");
                if (matches)
                {
                    owner._settings.AiProvider = AiProviderKind.None;
                    owner._settings.Save();
                    owner.Changed?.Invoke(owner, EventArgs.Empty);
                }
                else if (owner._settings.HasSaveError)
                    owner._settings.Save();
                if (owner._settings.HasSaveError)
                    throw SaveFailed();
            }).ConfigureAwait(false);

            owner._invalidateCapabilities();
            try
            {
                _suspension = await owner._endpointGuard.SuspendAsync(
                    LocalAiSetupService.Port, owner._drainTimeout, ct).ConfigureAwait(false);
            }
            catch (TimeoutException ex)
            {
                throw new AiRuntimeProtectionException("LocalAi_LifecycleRequestsStillStopping",
                    "AI activity did not stop in time, so the action was not started. Wait and try again.", ex);
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                _suspension?.Dispose();
                if (_configurationLocked)
                    await owner._dispatch(() =>
                    {
                        Volatile.Write(ref owner._busy, 0);
                        owner.Changed?.Invoke(owner, EventArgs.Empty);
                    }).ConfigureAwait(false);
            }
            finally { owner._mutations.Release(); }
        }

        private static AiRuntimeProtectionException SaveFailed() => new("LocalAi_LifecycleSaveFailed",
            "Settings could not be saved, so the action was not started. Fix the settings problem and try again.");
    }
}

internal sealed class AiRuntimeProtectionException(string resourceKey, string fallback, Exception? inner = null)
    : InvalidOperationException(UiText.Get(resourceKey, fallback), inner)
{
    internal string LocalizedMessage => UiText.Get(resourceKey, fallback);
}
