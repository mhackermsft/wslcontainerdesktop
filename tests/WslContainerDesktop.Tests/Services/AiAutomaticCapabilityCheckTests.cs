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

using WslContainerDesktop.Models;
using WslContainerDesktop.Services;
using Xunit;

namespace WslContainerDesktop.Tests.Services;

public sealed class AiAutomaticCapabilityCheckTests
{
    private static AiCheckIdentity Identity(string model) =>
        new(new(AiProviderKind.OpenAi, "https://example.invalid", model), "credential-id");

    private static async Task WaitForAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!condition()) await Task.Delay(10, timeout.Token);
    }

    [Fact]
    public void MetadataOnlyRequestsGenerationWhenCapabilitiesAreUnresolvedAndUsable()
    {
        var metadata = new AiCapabilitySnapshot(Identity("model").Configuration)
        {
            Endpoint = AiEndpointState.Reachable,
            Chat = new(AiSupport.Supported, AiObservationSource.Metadata),
        };
        Assert.True(AiAutomaticCapabilityCheck.NeedsProbe(metadata));
        Assert.False(AiAutomaticCapabilityCheck.NeedsProbe(metadata with { Tools = new(AiSupport.Supported) }));
        Assert.False(AiAutomaticCapabilityCheck.NeedsProbe(metadata with { Tools = new(AiSupport.Unsupported) }));
        Assert.False(AiAutomaticCapabilityCheck.NeedsProbe(metadata with { Endpoint = AiEndpointState.Unreachable }));
        Assert.False(AiAutomaticCapabilityCheck.NeedsProbe(metadata with { Authentication = AiAuthenticationState.RequiredOrRejected }));
        Assert.False(AiAutomaticCapabilityCheck.NeedsProbe(metadata with { Load = AiLoadState.Loading }));
        Assert.False(AiAutomaticCapabilityCheck.NeedsProbe(metadata with { Download = AiDownloadState.Downloading }));
    }

    [Fact]
    public async Task ExistingSetupWaitsForUseAndEquivalentEventsDoNotRepeat()
    {
        var calls = 0;
        using var check = new AiAutomaticCapabilityCheck((_, _) =>
        {
            Interlocked.Increment(ref calls);
            return Task.FromResult(true);
        }, ct => Task.Delay(10, ct));
        var identity = Identity("one");
        check.Update(identity, checkChanged: false);
        Assert.Equal(AiCheckState.Idle, check.State);
        Assert.Equal(0, calls);
        check.Ensure();
        await WaitForAsync(() => check.State == AiCheckState.Ready);
        Assert.Equal(1, calls);
        Assert.False(check.Update(identity, checkChanged: true));
        check.Ensure();
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task RapidEditsCoalesceAndIncompleteConfigurationCancels()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = new List<string>();
        using var check = new AiAutomaticCapabilityCheck((identity, _) =>
        {
            lock (calls) calls.Add(identity.Configuration.Model);
            return Task.FromResult(true);
        }, ct => release.Task.WaitAsync(ct));
        check.Update(Identity("first"), checkChanged: true);
        check.Update(Identity("second"), checkChanged: true);
        check.Update(null, checkChanged: true);
        release.SetResult();
        await Task.Delay(30);
        Assert.Empty(calls);
        Assert.Equal(AiCheckState.Idle, check.State);
        check.Update(Identity("final"), checkChanged: true);
        await WaitForAsync(() => check.State == AiCheckState.Ready);
        Assert.Equal(["final"], calls);
    }

    [Fact]
    public async Task CancelledOldResultCannotReplaceNewConfiguration()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var check = new AiAutomaticCapabilityCheck(async (identity, _) =>
        {
            if (identity.Configuration.Model == "first")
            {
                entered.SetResult();
                return await release.Task;
            }
            return false;
        }, _ => Task.CompletedTask);
        check.Update(Identity("first"), checkChanged: true);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        check.Update(Identity("second"), checkChanged: true);
        await WaitForAsync(() => check.State == AiCheckState.Unconfirmed);
        release.SetResult(true);
        await Task.Delay(30);
        Assert.Equal(AiCheckState.Unconfirmed, check.State);
    }

    [Fact]
    public async Task FailureAndCancellationRequireExplicitRetry()
    {
        var calls = 0;
        using var check = new AiAutomaticCapabilityCheck((_, _) =>
        {
            if (Interlocked.Increment(ref calls) == 1) throw new InvalidOperationException();
            return Task.FromResult(true);
        }, ct => Task.Delay(10, ct));
        check.Update(Identity("one"), checkChanged: true);
        await WaitForAsync(() => check.State == AiCheckState.Failed);
        check.Ensure();
        Assert.Equal(1, calls);
        check.Ensure(retry: true);
        await WaitForAsync(() => check.State == AiCheckState.Ready);
        Assert.Equal(2, calls);

        check.Update(Identity("two"), checkChanged: true);
        check.Cancel();
        Assert.Equal(AiCheckState.Cancelled, check.State);
        check.Ensure();
        Assert.Equal(2, calls);
    }
}
