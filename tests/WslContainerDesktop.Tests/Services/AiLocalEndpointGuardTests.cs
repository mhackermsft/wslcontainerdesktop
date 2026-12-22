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
using Microsoft.Extensions.Logging.Abstractions;
using WslContainerDesktop.Models;
using WslContainerDesktop.Services;
using Xunit;

namespace WslContainerDesktop.Tests.Services;

public sealed class AiLocalEndpointGuardTests
{
    private const int Port = 11434;
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(5);
    private static readonly AiChatConfiguration Local = new(AiProviderKind.Ollama, "http://localhost:11434", "model");
    private static readonly AiChatConfiguration Remote = new(AiProviderKind.OpenAi, "https://provider.invalid:11434/v1", "model");

    [Theory]
    [InlineData("http://localhost:11434", true)]
    [InlineData("http://127.0.0.1:11434/v1", true)]
    [InlineData("http://[::1]:11434", true)]
    [InlineData("http://local-alias.invalid:11434", true)]
    [InlineData("https://provider.invalid:11434", false)]
    [InlineData("http://localhost:11435", false)]
    [InlineData("not a URL", false)]
    public async Task IdentifiesTheLoopbackPortWithoutMatchingOtherEndpoints(string endpoint, bool expected) =>
        Assert.Equal(expected, await CreateGuard().MatchesPortAsync(endpoint, Port, CancellationToken.None));

    [Theory]
    [InlineData(AiProviderKind.Ollama, "", true)]
    [InlineData(AiProviderKind.Ollama, "http://127.0.0.1:11434", true)]
    [InlineData(AiProviderKind.OpenAi, "http://localhost:11434/v1", true)]
    [InlineData(AiProviderKind.AzureOpenAi, "http://127.0.0.1:11434", true)]
    [InlineData(AiProviderKind.FoundryLocal, "http://127.0.0.1:11434", true)]
    [InlineData(AiProviderKind.Ollama, "http://local-alias.invalid:11434", true)]
    [InlineData(AiProviderKind.Ollama, "http://remote.invalid:11434", false)]
    [InlineData(AiProviderKind.OpenAi, "http://localhost:11435/v1", false)]
    public async Task DisablesOnlyTheSelectedProviderUsingTheRemovedAddress(
        AiProviderKind kind, string endpoint, bool shouldDisable)
    {
        var state = new SettingsState(kind, endpoint);
        var lifecycle = CreateLifecycle(state, CreateGuard());
        Assert.True(await lifecycle.RunContainerAsync(RuntimeId, OwnedInspect,
            (_, _) => Task.FromResult(true), true, CancellationToken.None));
        Assert.Equal(shouldDisable ? AiProviderKind.None : kind, state.PersistedProvider);
        Assert.Equal(shouldDisable ? 1 : 0, state.SaveCount);
    }

    [Fact]
    public async Task SaveFailureBlocksRemovalAndRetryMustPersistTheDisabledProvider()
    {
        var state = new SettingsState(AiProviderKind.Ollama, "http://localhost:11434") { FailSave = true };
        var lifecycle = CreateLifecycle(state, CreateGuard());
        Task<bool> Remove() => lifecycle.RunContainerAsync(RuntimeId, OwnedInspect,
            (_, _) => Task.FromResult(true), true, CancellationToken.None);
        await Assert.ThrowsAsync<AiRuntimeProtectionException>(Remove);
        Assert.Equal(AiProviderKind.Ollama, state.PersistedProvider);
        Assert.Equal(AiProviderKind.None, state.Provider);

        await Assert.ThrowsAsync<AiRuntimeProtectionException>(Remove);
        Assert.Equal(AiProviderKind.Ollama, state.PersistedProvider);

        state.FailSave = false;
        Assert.True(await Remove());
        Assert.Equal(AiProviderKind.None, state.PersistedProvider);
    }

    [Fact]
    public async Task UnreadableSettingsBlockRemovalEvenWhenNoProviderIsSelected()
    {
        var state = new SettingsState(AiProviderKind.None, "") { LoadFailed = true };
        var lifecycle = CreateLifecycle(state, CreateGuard());
        await Assert.ThrowsAsync<AiRuntimeProtectionException>(() =>
            lifecycle.RunContainerAsync(RuntimeId, OwnedInspect,
                (_, _) => Task.FromResult(true), true, CancellationToken.None));
        Assert.Equal(0, state.SaveCount);
    }

    [Fact]
    public async Task UnresolvableSelectedAddressBlocksRemovalWithoutChangingTheProvider()
    {
        var state = new SettingsState(AiProviderKind.Ollama, "http://unknown.invalid:11434");
        var guard = new AiLocalEndpointGuard((_, _) =>
            Task.FromException<IPAddress[]>(new SocketException((int)SocketError.HostNotFound)));
        var lifecycle = CreateLifecycle(state, guard);
        await Assert.ThrowsAsync<AiRuntimeProtectionException>(() =>
            lifecycle.RunContainerAsync(RuntimeId, OwnedInspect,
                (_, _) => Task.FromResult(true), true, CancellationToken.None));
        Assert.Equal(AiProviderKind.Ollama, state.PersistedProvider);
        Assert.Equal(0, state.SaveCount);
    }

    [Fact]
    public async Task SuspensionCancelsAndDrainsOnlyMatchingRequestsAndRejectsStaleSnapshots()
    {
        var guard = CreateGuard();
        var generation = guard.CaptureGeneration();
        using var local = await guard.EnterAsync(Local, generation, CancellationToken.None);
        using var remote = await guard.EnterAsync(Remote, generation, CancellationToken.None);
        var removing = guard.SuspendAsync(Port, Deadline);

        Assert.True(local.Token.IsCancellationRequested);
        Assert.False(remote.Token.IsCancellationRequested);
        Assert.False(removing.IsCompleted);
        await Assert.ThrowsAsync<OperationCanceledException>(() => guard.EnterAsync(Local, guard.CaptureGeneration(), CancellationToken.None));
        using var unrelated = await guard.EnterAsync(Remote, guard.CaptureGeneration(), CancellationToken.None);

        local.Dispose();
        using (await removing)
        {
            await Assert.ThrowsAsync<OperationCanceledException>(() => guard.EnterAsync(Local, guard.CaptureGeneration(), CancellationToken.None));
        }

        await Assert.ThrowsAsync<OperationCanceledException>(() => guard.EnterAsync(Local, generation, CancellationToken.None));
        using var fresh = await guard.EnterAsync(Local, guard.CaptureGeneration(), CancellationToken.None);
        Assert.False(fresh.Token.IsCancellationRequested);
    }

    [Fact]
    public async Task TimeoutDoesNotReleasePortUntilNonCooperativeWorkFinishes()
    {
        var guard = CreateGuard();
        using var local = await guard.EnterAsync(Local, guard.CaptureGeneration(), CancellationToken.None);
        await Assert.ThrowsAsync<TimeoutException>(() => guard.SuspendAsync(Port, TimeSpan.FromMilliseconds(30)));
        Assert.True(local.Token.IsCancellationRequested);
        await Assert.ThrowsAsync<OperationCanceledException>(() => guard.EnterAsync(Local, guard.CaptureGeneration(), CancellationToken.None));

        local.Dispose();
        var deadline = DateTime.UtcNow + Deadline;
        while (true)
        {
            try
            {
                using var fresh = await guard.EnterAsync(Local, guard.CaptureGeneration(), CancellationToken.None);
                break;
            }
            catch (OperationCanceledException) when (DateTime.UtcNow < deadline)
            {
                await Task.Delay(10);
            }
        }
    }

    [Fact]
    public async Task DelayedLoopbackAliasResolutionCannotResumeAfterRemoval()
    {
        var resolved = AiContractHarness.Signal<IPAddress[]>();
        var guard = new AiLocalEndpointGuard((_, _) => resolved.Task);
        var stale = guard.EnterAsync(Local with { Endpoint = "http://local-alias.invalid:11434" },
            guard.CaptureGeneration(), CancellationToken.None);
        using (await guard.SuspendAsync(Port, Deadline)) { }
        resolved.TrySetResult([IPAddress.Loopback]);
        await Assert.ThrowsAsync<OperationCanceledException>(() => stale);
    }

    [Fact]
    public async Task RemovingLocalEndpointStopsAnActiveAssistantTurn()
    {
        var h = new AiContractHarness();
        h.SettingsValues[nameof(ISettingsService.AiOpenAiEndpoint)] = "http://localhost:11434/v1";
        var started = AiContractHarness.Signal<bool>();
        h.Provider.Turns.Enqueue(async (_, ct) =>
        {
            started.TrySetResult(true);
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return "unexpected";
        });

        var turn = h.Assistant.SendAsync("private synthetic prompt");
        await started.Task.WaitAsync(Deadline);
        using var removal = await h.EndpointGuard.SuspendAsync(Port, Deadline);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => turn);
        Assert.Single(h.Provider.Requests);
    }

    [Fact]
    public async Task RemovingLocalEndpointStopsAnActiveDiagnosis()
    {
        var h = new AiContractHarness();
        h.SettingsValues[nameof(ISettingsService.AiOpenAiEndpoint)] = "http://localhost:11434/v1";
        var provider = new BlockingDiagnosticProvider();
        var service = new AiDiagnosticsService(
            NetworkTestProxy.Create<IWslcService>((_, _) => throw new InvalidOperationException("No engine access")),
            NetworkTestProxy.Create<IActivityLog>((_, _) => throw new InvalidOperationException("No audit access")),
            h.Settings,
            NetworkTestProxy.Create<IWslcCapabilitiesService>((_, _) => throw new InvalidOperationException("No CLI access")),
            [provider], NullLogger<AiDiagnosticsService>.Instance, h.EndpointGuard, h.Capabilities);

        var diagnosis = service.DiagnoseAsync(new AiPromptRequest("system", "private synthetic evidence"));
        await provider.Started.Task.WaitAsync(Deadline);
        using var removal = await h.EndpointGuard.SuspendAsync(Port, Deadline);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => diagnosis);
    }

    [Fact]
    public async Task AssistantCannotDeadlockByStoppingItsOwnLocalRuntime()
    {
        var h = new AiContractHarness();
        h.SettingsValues[nameof(ISettingsService.AiOpenAiEndpoint)] = "http://localhost:11434/v1";
        h.AutoApproved.Add("stop_container");
        var state = new SettingsState(AiProviderKind.OpenAi, "http://localhost:11434/v1");
        var lifecycle = CreateLifecycle(state, h.EndpointGuard);
        var mutated = false;
        h.Tools.Execute = async (_, ct) =>
        {
            await lifecycle.RunContainerAsync(RuntimeId, OwnedInspect,
                (_, _) => { mutated = true; return Task.FromResult(true); }, true, ct);
            return "Stopped";
        };
        h.Provider.Turns.Enqueue((invoke, ct) => invoke(AiContractHarness.Call(), ct));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            h.Assistant.SendAsync("stop the runtime").WaitAsync(Deadline));

        Assert.False(mutated);
        Assert.Equal(AiProviderKind.None, state.PersistedProvider);
        Assert.False(lifecycle.IsBusy);
    }

    [Fact]
    public async Task NonCooperativeCapabilityObserverKeepsPortProtectedUntilItActuallyFinishes()
    {
        var guard = CreateGuard();
        var observer = new BlockingCapabilityObserver();
        var capabilities = new AiCapabilityService([observer], new AiContractHarness.Credentials(),
            endpointGuard: guard);
        var observation = capabilities.GetAsync(Local);
        await observer.Started.Task.WaitAsync(Deadline);

        var suspension = guard.SuspendAsync(Port, Deadline);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => observation.WaitAsync(Deadline));
        Assert.False(suspension.IsCompleted);

        observer.Finish.TrySetResult(new AiCapabilitySnapshot(Local));
        using var protection = await suspension.WaitAsync(Deadline);
    }

    [Fact]
    public async Task ManagedContainerActionDisconnectsProviderAndDrainsRequestsBeforeMutation()
    {
        var state = new SettingsState(AiProviderKind.Ollama, "http://localhost:11434");
        var endpoint = CreateGuard();
        var lifecycle = CreateLifecycle(state, endpoint);
        using var request = await endpoint.EnterAsync(Local, endpoint.CaptureGeneration(), CancellationToken.None);
        var started = AiContractHarness.Signal<bool>();
        lifecycle.Changed += (_, _) =>
        {
            if (lifecycle.IsBusy && state.Provider == AiProviderKind.None)
                started.TrySetResult(true);
        };
        var mutated = false;
        var operation = lifecycle.RunContainerAsync("wslcd-ollama", OwnedInspect,
            (id, _) =>
            {
                mutated = true;
                Assert.Equal(RuntimeId, id);
                Assert.True(lifecycle.IsBusy);
                return Task.FromResult(true);
            }, releasesEndpoint: true, CancellationToken.None);

        await started.Task.WaitAsync(Deadline);
        Assert.True(request.Token.IsCancellationRequested);
        Assert.False(mutated);
        Assert.Equal(AiProviderKind.None, state.PersistedProvider);
        request.Dispose();
        Assert.True(await operation.WaitAsync(Deadline));
        Assert.True(mutated);
        Assert.False(lifecycle.IsBusy);
    }

    [Theory]
    [InlineData(AiProviderKind.OpenAi, "https://provider.invalid:11434/v1")]
    [InlineData(AiProviderKind.Ollama, "http://localhost:11435")]
    public async Task ManagedActionPreservesProvidersUsingOtherAddresses(AiProviderKind kind, string address)
    {
        var state = new SettingsState(kind, address);
        var lifecycle = CreateLifecycle(state, CreateGuard());

        Assert.True(await lifecycle.RunContainerAsync(RuntimeId, OwnedInspect,
            (_, _) => Task.FromResult(true), releasesEndpoint: true, CancellationToken.None));

        Assert.Equal(kind, state.PersistedProvider);
        Assert.Equal(0, state.SaveCount);
    }

    [Fact]
    public async Task ForeignSameNameIsNotAdoptedOrDisconnected()
    {
        var state = new SettingsState(AiProviderKind.Ollama, "http://localhost:11434");
        var lifecycle = CreateLifecycle(state, CreateGuard());
        Task<CommandResult> Inspect(string _, CancellationToken __) => Task.FromResult(InspectResult(owned: false));

        Assert.True(await lifecycle.RunContainerAsync("wslcd-ollama", Inspect,
            (id, _) => Task.FromResult(id == RuntimeId), releasesEndpoint: true, CancellationToken.None));

        Assert.Equal(AiProviderKind.Ollama, state.PersistedProvider);
        Assert.Equal(0, state.SaveCount);
    }

    [Fact]
    public async Task ForeignContainerPublishingLocalAiPortDisconnectsProviderBeforeMutation()
    {
        var state = new SettingsState(AiProviderKind.Ollama, "http://localhost:11434");
        var endpoint = CreateGuard();
        var lifecycle = CreateLifecycle(state, endpoint);
        using var request = await endpoint.EnterAsync(Local, endpoint.CaptureGeneration(), CancellationToken.None);
        var mutated = false;
        Task<CommandResult> Inspect(string _, CancellationToken __) =>
            Task.FromResult(InspectResult(owned: false, publishedHostPort: Port, protocol: 6));

        var operation = lifecycle.RunContainerAsync(RuntimeId, Inspect, (_, _) =>
        {
            mutated = true;
            Assert.Equal(AiProviderKind.None, state.PersistedProvider);
            Assert.True(request.Token.IsCancellationRequested);
            return Task.FromResult(true);
        }, releasesEndpoint: true, CancellationToken.None);

        var deadline = DateTime.UtcNow + Deadline;
        while (!request.Token.IsCancellationRequested && DateTime.UtcNow < deadline)
            await Task.Delay(10);
        Assert.False(mutated);
        request.Dispose();
        Assert.True(await operation.WaitAsync(Deadline));
        Assert.True(mutated);
        Assert.Equal(AiProviderKind.None, state.PersistedProvider);
        Assert.Equal(1, state.SaveCount);
    }

    [Theory]
    [InlineData(17, "")]
    [InlineData(6, "192.0.2.10")]
    public async Task ForeignContainerNotServingLoopbackTcpPortDoesNotDisconnectProvider(int protocol, string bindingAddress)
    {
        var state = new SettingsState(AiProviderKind.Ollama, "http://localhost:11434");
        var lifecycle = CreateLifecycle(state, CreateGuard());
        Task<CommandResult> Inspect(string _, CancellationToken __) =>
            Task.FromResult(InspectResult(owned: false, publishedHostPort: Port,
                protocol: protocol, bindingAddress: bindingAddress));

        Assert.True(await lifecycle.RunContainerAsync(RuntimeId, Inspect,
            (_, _) => Task.FromResult(true), releasesEndpoint: true, CancellationToken.None));

        Assert.Equal(AiProviderKind.Ollama, state.PersistedProvider);
        Assert.Equal(0, state.SaveCount);
    }

    [Fact]
    public async Task ForeignContainerWithUnknownPortsDisconnectsProviderBeforeMutation()
    {
        var state = new SettingsState(AiProviderKind.Ollama, "http://localhost:11434");
        var lifecycle = CreateLifecycle(state, CreateGuard());
        var mutated = false;
        Task<CommandResult> Inspect(string _, CancellationToken __) =>
            Task.FromResult(InspectResult(owned: false, includePortMetadata: false));

        Assert.True(await lifecycle.RunContainerAsync(RuntimeId, Inspect, (_, _) =>
        {
            mutated = true;
            Assert.Equal(AiProviderKind.None, state.PersistedProvider);
            return Task.FromResult(true);
        }, releasesEndpoint: true, CancellationToken.None));

        Assert.True(mutated);
        Assert.Equal(AiProviderKind.None, state.PersistedProvider);
        Assert.Equal(1, state.SaveCount);
    }

    [Fact]
    public async Task FailedSaveBlocksMutationAndRetryPersistsTheDisconnection()
    {
        var state = new SettingsState(AiProviderKind.Ollama, "http://localhost:11434") { FailSave = true };
        var lifecycle = CreateLifecycle(state, CreateGuard());
        var mutations = 0;
        Task<bool> Action(string _, CancellationToken __) { mutations++; return Task.FromResult(true); }

        await Assert.ThrowsAsync<AiRuntimeProtectionException>(() =>
            lifecycle.RunContainerAsync(RuntimeId, OwnedInspect, Action, true, CancellationToken.None));
        Assert.Equal(AiProviderKind.Ollama, state.PersistedProvider);
        Assert.Equal(0, mutations);
        Assert.False(lifecycle.IsBusy);

        state.FailSave = false;
        Assert.True(await lifecycle.RunContainerAsync(RuntimeId, OwnedInspect, Action, true, CancellationToken.None));
        Assert.Equal(AiProviderKind.None, state.PersistedProvider);
        Assert.Equal(1, mutations);
    }

    [Fact]
    public async Task ChangedOwnershipAfterDrainingPreventsTheMutation()
    {
        var state = new SettingsState(AiProviderKind.Ollama, "http://localhost:11434");
        var lifecycle = CreateLifecycle(state, CreateGuard());
        var inspections = 0;
        var mutations = 0;
        Task<CommandResult> Inspect(string _, CancellationToken __) =>
            Task.FromResult(InspectResult(owned: ++inspections < 3));

        await Assert.ThrowsAsync<AiRuntimeProtectionException>(() =>
            lifecycle.RunContainerAsync(RuntimeId, Inspect,
                (_, _) => { mutations++; return Task.FromResult(true); }, true, CancellationToken.None));

        Assert.Equal(0, mutations);
        Assert.Equal(AiProviderKind.None, state.PersistedProvider);
    }

    [Fact]
    public async Task SessionActionProtectsTheOwnedRuntimeButPruneDoesNotDisconnectARunningOne()
    {
        var state = new SettingsState(AiProviderKind.Ollama, "http://localhost:11434");
        var lifecycle = CreateLifecycle(state, CreateGuard());
        var runtime = new ContainerInfo { Id = RuntimeId, Name = "wslcd-ollama", StateValue = (int)ContainerState.Running };
        Task<IReadOnlyList<ContainerInfo>> List(CancellationToken _) =>
            Task.FromResult<IReadOnlyList<ContainerInfo>>([runtime]);

        Assert.True(await lifecycle.RunSessionAsync(List, OwnedInspect,
            _ => Task.FromResult(true), stoppedOnly: true, CancellationToken.None));
        Assert.Equal(AiProviderKind.Ollama, state.PersistedProvider);
        Assert.True(await lifecycle.RunSessionAsync(List, OwnedInspect,
            _ => Task.FromResult(true), stoppedOnly: false, CancellationToken.None));
        Assert.Equal(AiProviderKind.None, state.PersistedProvider);
    }

    [Fact]
    public async Task IncompleteSessionInventoryPreventsTheAction()
    {
        var state = new SettingsState(AiProviderKind.Ollama, "http://localhost:11434");
        var lifecycle = CreateLifecycle(state, CreateGuard());
        var mutated = false;
        Task<IReadOnlyList<ContainerInfo>> List(CancellationToken _) =>
            Task.FromResult<IReadOnlyList<ContainerInfo>>([new ContainerInfo { Id = RuntimeId }]);
        await Assert.ThrowsAsync<AiRuntimeProtectionException>(() =>
            lifecycle.RunSessionAsync(List, OwnedInspect, _ =>
            {
                mutated = true;
                return Task.FromResult(true);
            }, false, CancellationToken.None));
        Assert.False(mutated);
        Assert.Equal(AiProviderKind.Ollama, state.PersistedProvider);
    }

    [Fact]
    public async Task ConflictingOwnershipLabelsPreventTheAction()
    {
        var state = new SettingsState(AiProviderKind.Ollama, "http://localhost:11434");
        var lifecycle = CreateLifecycle(state, CreateGuard());
        var mutated = false;
        Task<CommandResult> Inspect(string _, CancellationToken __) => Task.FromResult(new CommandResult
        {
            StandardOutput = JsonSerializer.Serialize(new
            {
                Id = RuntimeId,
                Name = "/wslcd-ollama",
                Config = new { Labels = new Dictionary<string, string> { ["com.wslcontainerdesktop.managed"] = "local-ai" } },
                Labels = new Dictionary<string, string>(),
            }),
        });

        await Assert.ThrowsAsync<AiRuntimeProtectionException>(() =>
            lifecycle.RunContainerAsync(RuntimeId, Inspect,
                (_, _) => { mutated = true; return Task.FromResult(true); }, true, CancellationToken.None));

        Assert.False(mutated);
        Assert.Equal(AiProviderKind.Ollama, state.PersistedProvider);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GlobalShutdownDisconnectsOnlyWhenManagedRuntimeIsPresent(bool hasRuntime)
    {
        var state = new SettingsState(AiProviderKind.Ollama, "http://localhost:11434");
        var endpoint = CreateGuard();
        var lifecycle = CreateLifecycle(state, endpoint);
        var (reader, client) = CreateShutdownInventory(hasRuntime);
        var shutdown = false;

        var result = await lifecycle.RunAllSessionsAsync(reader, (_, _) => client,
            _ => { shutdown = true; return Task.FromResult(true); },
            _ => throw new InvalidOperationException("Unexpected inventory failure"), CancellationToken.None);

        Assert.True(shutdown);
        Assert.True(result.Result);
        Assert.False(result.InventoryUnavailable);
        Assert.Equal(hasRuntime ? AiProviderKind.None : AiProviderKind.Ollama, state.PersistedProvider);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GlobalShutdownProtectsLocalProviderWhenDiscoveryOrInventoryFails(bool failDiscovery)
    {
        var state = new SettingsState(AiProviderKind.Ollama, "http://localhost:11434");
        var lifecycle = CreateLifecycle(state, CreateGuard());
        var (reader, client) = CreateShutdownInventory(hasRuntime: false,
            failDiscovery: failDiscovery, failInventory: !failDiscovery);
        var reported = false;
        var shutdown = false;

        var result = await lifecycle.RunAllSessionsAsync(reader, (_, _) => client,
            _ => { shutdown = true; return Task.FromResult(true); },
            _ => reported = true, CancellationToken.None);

        Assert.True(shutdown);
        Assert.True(reported);
        Assert.True(result.InventoryUnavailable);
        Assert.Equal(AiProviderKind.None, state.PersistedProvider);
    }

    [Fact]
    public async Task GlobalShutdownDoesNotProceedWhenFallbackCannotPersistDisconnection()
    {
        var state = new SettingsState(AiProviderKind.Ollama, "http://localhost:11434") { FailSave = true };
        var lifecycle = CreateLifecycle(state, CreateGuard());
        var (reader, client) = CreateShutdownInventory(hasRuntime: false, failDiscovery: true);
        var shutdown = false;

        await Assert.ThrowsAsync<AiRuntimeProtectionException>(() =>
            lifecycle.RunAllSessionsAsync(reader, (_, _) => client,
                _ => { shutdown = true; return Task.FromResult(true); },
                _ => { }, CancellationToken.None));

        Assert.False(shutdown);
        Assert.Equal(AiProviderKind.Ollama, state.PersistedProvider);
    }

    private const string RuntimeId = "123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef0";

    private static (WslcSessionInventoryReader Reader, IWslcService Client) CreateShutdownInventory(
        bool hasRuntime, bool failDiscovery = false, bool failInventory = false)
    {
        var session = new WslcSessionInfo { ID = 1, CreatorPid = 2, Name = "work" };
        var discovery = NetworkTestProxy.Create<IWslcService>((method, _) =>
            method.Name == nameof(IWslcService.GetSystemInfoAsync)
                ? failDiscovery
                    ? Task.FromException<WslcSystemInfo>(new IOException("Synthetic discovery failure"))
                    : Task.FromResult(new WslcSystemInfo { Server = new WslcServerInfo { Sessions = [session] } })
                : throw new InvalidOperationException(method.Name));
        var client = NetworkTestProxy.Create<IWslcService>((method, _) => method.Name switch
        {
            nameof(IWslcService.ListContainersAsync) => failInventory
                ? Task.FromException<IReadOnlyList<ContainerInfo>>(new IOException("Synthetic inventory failure"))
                : Task.FromResult<IReadOnlyList<ContainerInfo>>(hasRuntime
                    ? [new ContainerInfo { Id = RuntimeId, Name = "wslcd-ollama", StateValue = (int)ContainerState.Running }]
                    : []),
            nameof(IWslcService.InspectContainerAsync) => Task.FromResult(InspectResult(owned: true)),
            _ => throw new InvalidOperationException(method.Name),
        });
        return (new WslcSessionInventoryReader(discovery, (_, _) => client, () => "wslc",
            NullLogger<WslcSessionInventoryReader>.Instance), client);
    }

    private static CommandResult InspectResult(bool owned, int? publishedHostPort = null, int protocol = 6,
        string bindingAddress = "", bool includePortMetadata = true) => new()
    {
        StandardOutput = JsonSerializer.Serialize(new
        {
            Id = RuntimeId,
            Name = "/wslcd-ollama",
            Ports = !includePortMetadata ? null : publishedHostPort is { } hostPort
                ? new[] { new PortMapping { HostPort = hostPort, ContainerPort = Port, Protocol = protocol, BindingAddress = bindingAddress } }
                : Array.Empty<PortMapping>(),
            Config = new
            {
                Labels = owned
                    ? new Dictionary<string, string> { ["com.wslcontainerdesktop.managed"] = "local-ai" }
                    : new Dictionary<string, string>(),
            },
        }),
    };

    private static Task<CommandResult> OwnedInspect(string _, CancellationToken __) =>
        Task.FromResult(InspectResult(owned: true));

    private static AiRuntimeLifecycleGuard CreateLifecycle(SettingsState state, AiLocalEndpointGuard endpoint) =>
        new(state.Settings, endpoint, () => { }, action => { action(); return Task.CompletedTask; }, Deadline);

    private static AiLocalEndpointGuard CreateGuard() => new((host, _) =>
        Task.FromResult(new[] { host == "local-alias.invalid" ? IPAddress.Loopback : IPAddress.Parse("203.0.113.1") }));

    private sealed class BlockingDiagnosticProvider : IAiProvider
    {
        public AiProviderKind Kind => AiProviderKind.OpenAi;
        public string DisplayName => "Synthetic provider";
        public TaskCompletionSource<bool> Started { get; } = AiContractHarness.Signal<bool>();

        public async Task<AiDiagnosis> CompleteAsync(AiPromptRequest request, CancellationToken ct)
        {
            Started.TrySetResult(true);
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            throw new InvalidOperationException("A cancelled request must not finish.");
        }

        public Task<string> TestAsync(CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class BlockingCapabilityObserver : IAiCapabilityObserver
    {
        public AiProviderKind Kind => AiProviderKind.Ollama;
        public TaskCompletionSource<bool> Started { get; } = AiContractHarness.Signal<bool>();
        public TaskCompletionSource<AiCapabilitySnapshot> Finish { get; } = AiContractHarness.Signal<AiCapabilitySnapshot>();

        public Task<AiCapabilitySnapshot> ReadMetadataAsync(AiChatConfiguration configuration, CancellationToken ct)
        {
            Started.TrySetResult(true);
            return Finish.Task;
        }

        public Task<AiCapabilitySnapshot> ProbeAsync(AiCapabilitySnapshot metadata, CancellationToken ct) =>
            throw new InvalidOperationException("No generation was requested.");
    }

    private sealed class SettingsState
    {
        private readonly Dictionary<string, object?> _values;
        public ISettingsService Settings { get; }
        public bool FailSave { get; set; }
        public bool LoadFailed { get; set; }
        public bool SaveFailed { get; private set; }
        public int SaveCount { get; private set; }
        public AiProviderKind Provider { get; private set; }
        public AiProviderKind PersistedProvider { get; private set; }

        public SettingsState(AiProviderKind provider, string endpoint)
        {
            Provider = PersistedProvider = provider;
            _values = new()
            {
                [nameof(ISettingsService.AiOllamaEndpoint)] = endpoint,
                [nameof(ISettingsService.AiOpenAiEndpoint)] = endpoint,
                [nameof(ISettingsService.AiAzureOpenAiEndpoint)] = endpoint,
                [nameof(ISettingsService.AiFoundryLocalEndpoint)] = endpoint,
                [nameof(ISettingsService.AiOllamaModel)] = "model",
                [nameof(ISettingsService.AiOpenAiModel)] = "model",
                [nameof(ISettingsService.AiAzureOpenAiDeployment)] = "model",
                [nameof(ISettingsService.AiFoundryLocalModel)] = "model",
                [nameof(ISettingsService.AiGitHubCopilotModel)] = "model",
                [nameof(ISettingsService.AiGitHubCopilotCliPath)] = "",
            };
            Settings = NetworkTestProxy.Create<ISettingsService>((method, args) =>
            {
                if (method.Name == "get_AiProvider") return Provider;
                if (method.Name == "set_AiProvider") { Provider = (AiProviderKind)args[0]!; return null; }
                if (method.Name == "get_HasSaveError") return SaveFailed;
                if (method.Name == "get_HasLoadError") return LoadFailed;
                if (method.Name == nameof(ISettingsService.Save))
                {
                    SaveCount++;
                    SaveFailed = FailSave;
                    if (!SaveFailed) PersistedProvider = Provider;
                    return null;
                }
                if (method.Name.StartsWith("get_", StringComparison.Ordinal)
                    && _values.TryGetValue(method.Name[4..], out var value)) return value;
                throw new InvalidOperationException($"Unexpected settings call: {method.Name}");
            });
        }

    }
}
