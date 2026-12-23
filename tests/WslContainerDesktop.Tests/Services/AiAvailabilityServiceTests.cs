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

#if WINDOWS
using Microsoft.Extensions.Logging.Abstractions;
using WslContainerDesktop.Models;
using WslContainerDesktop.Services;
using Xunit;

namespace WslContainerDesktop.Tests.Services;

public sealed class AiAvailabilityServiceTests
{
    [Theory]
    [InlineData(AiEndpointState.Unreachable, AiModelState.Available, AiAuthenticationState.Accepted, false)]
    [InlineData(AiEndpointState.Reachable, AiModelState.Missing, AiAuthenticationState.Accepted, false)]
    [InlineData(AiEndpointState.Reachable, AiModelState.Available, AiAuthenticationState.RequiredOrRejected, false)]
    [InlineData(AiEndpointState.Reachable, AiModelState.Available, AiAuthenticationState.Accepted, true)]
    public async Task AssistantVisibilityUsesCurrentMetadata(AiEndpointState endpoint, AiModelState model,
        AiAuthenticationState authentication, bool expected)
    {
        var fixture = new Fixture();
        fixture.Observer.Metadata = c => new(c) { Endpoint = endpoint, Model = model, Authentication = authentication };
        using var service = fixture.Create();
        var changed = 0;
        service.Changed += (_, _) => Interlocked.Increment(ref changed);
        Assert.False(service.CanOpenAssistant);
        await service.RefreshAsync();
        Assert.Equal(expected, service.CanOpenAssistant);
        Assert.False(service.CanUseTools);
        Assert.True(changed > 0);
    }

    [Fact]
    public async Task SavedUnverifiedSetupBecomesAvailableAfterOneAutomaticCheck()
    {
        var fixture = new Fixture();
        fixture.Observer.Metadata = c => new(c);
        fixture.Observer.Probe = state => state with
        {
            Endpoint = AiEndpointState.Reachable,
            Model = AiModelState.Available,
            Chat = new(AiSupport.Supported),
            Tools = new(AiSupport.Supported),
        };
        using var service = fixture.Create();
        Assert.False(service.CanOpenAssistant);
        fixture.Release.TrySetResult();
        await WaitForAsync(() => service.CanUseTools);
        Assert.True(service.CanOpenAssistant);
        Assert.Equal(1, fixture.Observer.ProbeCalls);
        fixture.Save();
        service.EnsureCheckWhenNeeded();
        Assert.Equal(1, fixture.Observer.ProbeCalls);
    }

    [Fact]
    public async Task StartupChecksUnknownToolsOnceWhenMetadataConfirmsAvailability()
    {
        var fixture = new Fixture();
        fixture.Observer.Metadata = c => new(c)
        {
            Endpoint = AiEndpointState.Reachable,
            Model = AiModelState.Available,
        };
        fixture.Observer.Probe = state => state with
        {
            Chat = new(AiSupport.Supported),
            Tools = new(AiSupport.Supported),
        };
        using var service = fixture.Create();
        fixture.Release.TrySetResult();
        await WaitForAsync(() => service.CanUseTools);
        Assert.True(service.CanOpenAssistant);
        fixture.Save();
        service.RefreshMetadataIfNeeded();
        service.EnsureCheckWhenNeeded();
        await Task.Delay(TimeSpan.FromSeconds(1));
        Assert.Equal(1, fixture.Observer.ProbeCalls);
    }

    [Fact]
    public async Task ExpiredMetadataIsRevalidatedOnceAfterUnrelatedSettingsChanges()
    {
        var fixture = new Fixture();
        fixture.Observer.Metadata = c => new(c)
        {
            Endpoint = AiEndpointState.Reachable,
            Model = AiModelState.Available,
            Chat = new(AiSupport.Supported, AiObservationSource.Metadata),
            Tools = new(AiSupport.Supported, AiObservationSource.Metadata),
        };
        using var service = fixture.Create();
        var changed = 0;
        service.Changed += (_, _) => Interlocked.Increment(ref changed);
        await WaitForAsync(() => service.CanOpenAssistant);
        await Task.Delay(100);
        fixture.Clock.Advance(TimeSpan.FromMinutes(11));
        Assert.False(service.CanOpenAssistant);
        var before = changed;
        fixture.Save();
        fixture.Save();
        service.RefreshMetadataIfNeeded();
        await WaitForAsync(() => service.CanOpenAssistant);
        Assert.True(changed > before);
        await Task.Delay(TimeSpan.FromSeconds(1));
        Assert.Equal(2, fixture.Observer.MetadataCalls);
        Assert.Equal(0, fixture.Observer.ProbeCalls);
    }

    [Fact]
    public async Task FailedExpiredMetadataRefreshDoesNotLoopOnSettingsChanges()
    {
        var fixture = new Fixture();
        fixture.Observer.Metadata = c => new(c)
        {
            Endpoint = AiEndpointState.Reachable,
            Model = AiModelState.Available,
            Chat = new(AiSupport.Supported, AiObservationSource.Metadata),
            Tools = new(AiSupport.Supported, AiObservationSource.Metadata),
        };
        using var service = fixture.Create();
        await WaitForAsync(() => service.CanOpenAssistant);
        await Task.Delay(100);
        fixture.Clock.Advance(TimeSpan.FromMinutes(11));
        fixture.Observer.Metadata = _ => throw new InvalidOperationException("Synthetic failure");
        fixture.Save();
        await WaitForAsync(() => fixture.Observer.MetadataCalls == 2);
        await Task.Delay(100);
        fixture.Save();
        service.RefreshMetadataIfNeeded();
        await Task.Delay(TimeSpan.FromSeconds(1));
        Assert.Equal(2, fixture.Observer.MetadataCalls);
        Assert.Equal(0, fixture.Observer.ProbeCalls);
        Assert.False(service.CanOpenAssistant);
    }

    [Fact]
    public async Task ReturningToAppRevalidatesExpiredMetadataWithoutGeneration()
    {
        var fixture = new Fixture();
        fixture.Observer.Metadata = c => new(c)
        {
            Endpoint = AiEndpointState.Reachable,
            Model = AiModelState.Available,
            Chat = new(AiSupport.Supported, AiObservationSource.Metadata),
            Tools = new(AiSupport.Supported, AiObservationSource.Metadata),
        };
        using var service = fixture.Create();
        await WaitForAsync(() => service.CanOpenAssistant);
        await Task.Delay(100);
        fixture.Clock.Advance(TimeSpan.FromMinutes(11));
        Assert.False(service.CanOpenAssistant);
        service.RefreshMetadataIfNeeded();
        await WaitForAsync(() => service.CanOpenAssistant);
        Assert.Equal(2, fixture.Observer.MetadataCalls);
        Assert.Equal(0, fixture.Observer.ProbeCalls);
    }

    [Fact]
    public async Task CancelledStartupCheckIsNotRestartedBySettingsChanges()
    {
        var fixture = new Fixture();
        fixture.Observer.Metadata = c => new(c)
        {
            Endpoint = AiEndpointState.Reachable,
            Model = AiModelState.Available,
        };
        using var service = fixture.Create();
        await WaitForAsync(() => service.IsChecking);
        service.CancelCheck();
        fixture.Release.TrySetResult();
        fixture.Save();
        service.RefreshMetadataIfNeeded();
        await Task.Delay(TimeSpan.FromSeconds(1));
        Assert.True(service.CheckWasCancelled);
        Assert.Equal(0, fixture.Observer.ProbeCalls);
    }

    [Fact]
    public async Task UnloadedFoundryModelDoesNotShowAssistant()
    {
        var fixture = new Fixture { Provider = AiProviderKind.FoundryLocal, Endpoint = "http://127.0.0.1:8000" };
        fixture.Observer.Provider = AiProviderKind.FoundryLocal;
        fixture.Observer.Metadata = c => new(c)
        {
            Endpoint = AiEndpointState.Reachable,
            Model = AiModelState.Available,
            Runtime = AiRuntimeState.Ready,
            Download = AiDownloadState.Downloaded,
            Load = AiLoadState.Unloaded,
        };
        using var service = fixture.Create();
        await service.RefreshAsync();
        Assert.False(service.CanOpenAssistant);
    }

    [Fact]
    public async Task RemoteHttpWithSavedKeyDoesNotRequestMetadataOrProbe()
    {
        var fixture = new Fixture("synthetic-key");
        fixture.Endpoint = "http://remote.invalid/v1";
        using var service = fixture.Create();
        fixture.Release.TrySetResult();
        await service.RefreshAsync();
        Assert.True(service.NeedsSecureCredentialEndpoint);
        Assert.False(service.CanOpenAssistant);
        Assert.Equal(0, fixture.Observer.MetadataCalls);
        Assert.Equal(0, fixture.Observer.ProbeCalls);
    }

    [Fact]
    public async Task CommittedEndpointChangeDiscardsTheOldMetadataResult()
    {
        var fixture = new Fixture("synthetic-key");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var oldResult = new TaskCompletionSource<AiCapabilitySnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Observer.AsyncMetadata = config =>
        {
            if (config.Endpoint.Contains("provider.invalid", StringComparison.Ordinal))
            {
                entered.TrySetResult();
                return oldResult.Task;
            }
            return Task.FromResult(new AiCapabilitySnapshot(config)
            {
                Endpoint = AiEndpointState.Unreachable,
                Model = AiModelState.Missing,
            });
        };
        using var service = fixture.Create();
        var oldCheck = service.RefreshAsync();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        fixture.Endpoint = "https://new.invalid/v1";
        fixture.Save();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => oldCheck);
        await service.RefreshAsync();
        oldResult.TrySetResult(new(new(AiProviderKind.OpenAi, "https://provider.invalid/v1", "model"))
        {
            Endpoint = AiEndpointState.Reachable,
            Model = AiModelState.Available,
        });
        Assert.False(service.CanOpenAssistant);
        Assert.Equal(AiEndpointState.Unreachable, service.Observation!.Endpoint);
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!condition()) await Task.Delay(10, timeout.Token);
    }

    private sealed class Fixture(string? key = null)
    {
        private EventHandler? _changed;
        internal string Endpoint = "https://provider.invalid/v1";
        internal AiProviderKind Provider = AiProviderKind.OpenAi;
        internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly Observer Observer = new();
        internal readonly FakeClock Clock = new();

        internal AiAvailabilityService Create()
        {
            var settings = NetworkTestProxy.Create<ISettingsService>((method, args) => method.Name switch
            {
                "add_Changed" => Add((EventHandler)args[0]!),
                "remove_Changed" => Remove((EventHandler)args[0]!),
                "get_AiFeaturesEnabled" => true,
                "get_AiProvider" => Provider,
                "get_AiOpenAiEndpoint" => Endpoint,
                "get_AiOpenAiModel" => "model",
                "get_AiFoundryLocalEndpoint" => Endpoint,
                "get_AiFoundryLocalModel" => "model",
                _ => throw new InvalidOperationException(method.Name),
            });
            var credentials = new AiContractHarness.Credentials(key);
            return new(settings, new AiCapabilityService([Observer], credentials, Clock), credentials,
                new AiLocalEndpointGuard(), action => action(), NullLogger<AiAvailabilityService>.Instance,
                ct => Release.Task.WaitAsync(ct));
        }

        internal sealed class FakeClock : TimeProvider
        {
            private DateTimeOffset _now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
            public override DateTimeOffset GetUtcNow() => _now;
            internal void Advance(TimeSpan value) => _now += value;
        }

        internal void Save() => _changed?.Invoke(this, EventArgs.Empty);
        private object? Add(EventHandler handler) { _changed += handler; return null; }
        private object? Remove(EventHandler handler) { _changed -= handler; return null; }
    }

    private sealed class Observer : IAiCapabilityObserver
    {
        internal Func<AiChatConfiguration, AiCapabilitySnapshot> Metadata = c => new(c);
        internal Func<AiChatConfiguration, Task<AiCapabilitySnapshot>>? AsyncMetadata;
        internal Func<AiCapabilitySnapshot, AiCapabilitySnapshot> Probe = state => state;
        internal int MetadataCalls;
        internal int ProbeCalls;
        internal AiProviderKind Provider = AiProviderKind.OpenAi;
        public AiProviderKind Kind => Provider;
        public Task<AiCapabilitySnapshot> ReadMetadataAsync(AiChatConfiguration configuration, CancellationToken ct)
        {
            Interlocked.Increment(ref MetadataCalls);
            return AsyncMetadata?.Invoke(configuration) ?? Task.FromResult(Metadata(configuration));
        }
        public Task<AiCapabilitySnapshot> ProbeAsync(AiCapabilitySnapshot metadata, CancellationToken ct)
        {
            Interlocked.Increment(ref ProbeCalls);
            return Task.FromResult(Probe(metadata));
        }
    }
}
#endif
