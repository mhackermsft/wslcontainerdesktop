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

using Microsoft.Extensions.Logging.Abstractions;
using WslContainerDesktop.Models;
using WslContainerDesktop.Services;
using Xunit;

namespace WslContainerDesktop.Tests.Services;

/// <summary>Drives the real WslcService against stub engines; nothing here touches a real WSLC session.</summary>
public sealed class WslcServiceNonInteractiveTests : IDisposable
{
    [Fact]
    public void PendingHealthKeysKeepSessionsAndExecutablesSeparate()
    {
        var comparer = WslcService.PendingHealthKeyComparer.Instance;
        var entries = new Dictionary<WslcService.PendingHealthKey, string>(comparer)
        {
            [new(@"C:\WSL\wslc.exe", "first", "same-id")] = "first",
            [new(@"C:\WSL\wslc.exe", "FIRST", "same-id")] = "second",
            [new(@"C:\Other\wslc.exe", "first", "same-id")] = "third",
            [new(@"C:\WSL\wslc.exe", null, "same-id")] = "default",
        };

        Assert.Equal(4, entries.Count);
        Assert.Equal("first", entries[new(@"c:\wsl\WSLC.exe", "first", "same-id")]);
        Assert.Equal("second", entries[new(@"c:\wsl\WSLC.exe", "FIRST", "same-id")]);
        Assert.Equal("default", entries[new(@"c:\wsl\WSLC.exe", null, "same-id")]);
    }

    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(30);
    private readonly WslcStub _stub = new();

    public void Dispose() => _stub.Dispose();

    public static TheoryData<string, string> Prunes => new()
    {
        { nameof(IWslcService.PruneContainersAsync), "container prune" },
        { nameof(IWslcService.PruneImagesAsync), "image prune" },
        { nameof(IWslcService.PruneVolumesAsync), "volume prune --all" },
        { nameof(IWslcService.PruneNetworksAsync), "network prune" },
    };

    [Theory]
    [MemberData(nameof(Prunes))]
    public async Task Prune_OnAPromptingEngine_PassesForceAndActuallyPrunes(string method, string command)
    {
        var service = Service(_stub.Prompt);

        var result = await Prune(service, method);

        Assert.True(result.Success, result.ErrorText);
        Assert.Contains("PRUNED", result.StandardOutput);
        Assert.Equal([command + " --force"], _stub.Invocations(_stub.Prompt));
    }

    [Fact]
    public async Task Deletes_RunNonInteractively_SoAnUnexpectedPromptFailsFast()
    {
        var service = Service(_stub.Prompt);

        // force: false so the stub (like wslc) has no --force to skip its prompt on.
        var results = new[]
        {
            await service.RemoveContainerAsync("web", force: false).WaitAsync(Guard),
            await service.RemoveImageAsync("nginx:alpine", force: false).WaitAsync(Guard),
            await service.RemoveVolumeAsync("data").WaitAsync(Guard),
            await service.RemoveNetworkAsync("backend").WaitAsync(Guard),
        };

        Assert.All(results, result =>
        {
            Assert.False(result.Success);
            Assert.Contains("DECLINED", result.StandardOutput);
        });
        Assert.Equal(["remove web", "rmi nginx:alpine", "volume remove data", "network remove backend"],
            _stub.Invocations(_stub.Prompt));
    }

    [Fact]
    public async Task Deletes_KeepTheirArgumentsAndSucceedOnANonPromptingEngine()
    {
        var service = Service(_stub.Quiet);

        Assert.True((await service.RemoveContainerAsync("web").WaitAsync(Guard)).Success);
        Assert.True((await service.RemoveImageAsync("nginx:alpine").WaitAsync(Guard)).Success);
        Assert.True((await service.RemoveVolumeAsync("data").WaitAsync(Guard)).Success);
        Assert.True((await service.RemoveNetworkAsync("backend").WaitAsync(Guard)).Success);

        // Default force: true is unchanged for container and image deletes.
        Assert.Equal(["remove --force web", "rmi --force nginx:alpine", "volume remove data", "network remove backend"],
            _stub.Invocations(_stub.Quiet));
    }

    [Fact]
    public async Task ForcedRemoveIsIdempotentWhenTheContainerIsAlreadyAbsent()
    {
        var executable = Path.Combine(_stub.Directory, "already-absent.cmd");
        await File.WriteAllTextAsync(executable,
            "@echo off\r\n>>\"%~dpn0.log\" echo(%*\r\n" +
            "if \"%1\"==\"remove\" exit /b 1\r\n" +
            "if \"%1\"==\"list\" (echo []& exit /b 0)\r\n" +
            "exit /b 1\r\n");
        var service = Service(executable);

        Assert.True((await service.RemoveContainerAsync("web", force: true).WaitAsync(Guard)).Success);
        Assert.Equal(["remove --force web", "list --format json --all"], _stub.Invocations(executable));
    }

    [Fact]
    public async Task GuardedForcedRemoveIsIdempotentWhenTheContainerIsAlreadyAbsent()
    {
        var executable = Path.Combine(_stub.Directory, "guarded-already-absent.cmd");
        await File.WriteAllTextAsync(executable,
            "@echo off\r\n>>\"%~dpn0.log\" echo(%*\r\n" +
            "if \"%1\"==\"remove\" exit /b 1\r\n" +
            "if \"%1\"==\"list\" (echo []& exit /b 0)\r\n" +
            "exit /b 1\r\n");
        var service = Service(executable, withRuntimeGuard: true);

        Assert.True((await service.RemoveContainerAsync("/web", force: true).WaitAsync(Guard)).Success);
        Assert.Equal(["list --format json --all"], _stub.Invocations(executable));
    }

    [Fact]
    public async Task LeadingSlashStartVerifiesPendingHealthByContainerName()
    {
        var executable = Path.Combine(_stub.Directory, "leading-slash-health.cmd");
        await File.WriteAllTextAsync(executable,
            "@echo off\r\n>>\"%~dpn0.log\" echo(%*\r\n" +
            "if \"%1\"==\"create\" (echo 123456789abcdef123456789abcdef123456789abcdef123456789abcdef1234& exit /b 0)\r\n" +
            "if \"%1\"==\"inspect\" (echo {\"Id\":\"123456789abcdef123456789abcdef123456789abcdef123456789abcdef1234\",\"Name\":\"/web\"}& exit /b 0)\r\n" +
            "exit /b 0\r\n");
        var service = Service(executable);

        var created = await service.CreateContainerAsync(new RunContainerOptions
        {
            Image = "ubuntu",
            Name = "web",
            Health = new NativeHealthOptions { Test = ["CMD-SHELL", "true"] },
        }).WaitAsync(Guard);

        Assert.True(created.Success, created.ErrorText);
        Assert.True((await service.StartContainerAsync("/web").WaitAsync(Guard)).Success);
        Assert.Contains(_stub.Invocations(executable), invocation =>
            invocation.StartsWith("inspect --type container /web", StringComparison.Ordinal));
    }

    [Fact]
    public async Task FailedForcedRemoveIsNotNormalizedWhenTheContainerStillExists()
    {
        var executable = Path.Combine(_stub.Directory, "present-remove-failure.cmd");
        await File.WriteAllTextAsync(executable,
            "@echo off\r\n>>\"%~dpn0.log\" echo(%*\r\n" +
            "if \"%1\"==\"remove\" exit /b 1\r\n" +
            "if \"%1\"==\"list\" (echo [{\"Id\":\"123456789abc\",\"Name\":\"/web\"}]& exit /b 0)\r\n" +
            "exit /b 1\r\n");
        var service = Service(executable);

        Assert.False((await service.RemoveContainerAsync("/web", force: true).WaitAsync(Guard)).Success);
        Assert.Equal(["remove --force /web", "list --format json --all"], _stub.Invocations(executable));
    }

    [Fact]
    public async Task MutationTimeoutIsActionableAndReturnsBeforeAnIndefiniteWait()
    {
        var result = await ProcessRunner.RunNonInteractiveAtPathAsync(
            _stub.Sleep, ["container", "inspect", "web"],
            TimeSpan.FromMilliseconds(100));

        Assert.False(result.Success);
        Assert.Contains("timed out", result.StandardError, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("start")]
    [InlineData("stop")]
    [InlineData("restart")]
    [InlineData("kill")]
    public async Task ContainerMutations_RunNonInteractively(string mutation)
    {
        var service = Service(_stub.Prompt);
        var result = mutation switch
        {
            "start" => await service.StartContainerAsync("web").WaitAsync(Guard),
            "stop" => await service.StopContainerAsync("web").WaitAsync(Guard),
            "restart" => await service.RestartContainerAsync("web").WaitAsync(Guard),
            "kill" => await service.KillContainerAsync("web").WaitAsync(Guard),
            _ => throw new ArgumentOutOfRangeException(nameof(mutation)),
        };

        Assert.False(result.Success);
        Assert.Contains("DECLINED", result.StandardOutput);
        Assert.Equal([mutation + " web"], _stub.Invocations(_stub.Prompt));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{\"Server\":{}}")]
    [InlineData("{\"Server\":{\"Sessions\":null}}")]
    [InlineData("{\"Server\":{\"Sessions\":{}}}")]
    [InlineData("{\"Server\":{\"Sessions\":[]},\"server\":{\"Sessions\":[]}}")]
    public void SystemInfo_MissingOrAmbiguousSessionListIsRejected(string json)
    {
        Assert.ThrowsAny<System.Text.Json.JsonException>(() => WslcService.ParseSystemInfo(json));
    }

    [Fact]
    public void SystemInfo_EmptyActiveSessionListIsAValidInventory()
    {
        var result = WslcService.ParseSystemInfo("{\"server\":{\"sessions\":[]}}");

        Assert.Empty(result.Server.Sessions);
    }

    [Fact]
    public async Task HistoryRequestsStructuredEventsForTheBoundSessionAndTimeRange()
    {
        var service = Service(_stub.Quiet, boundTarget: new WslcSessionTarget("first"));
        var since = DateTimeOffset.FromUnixTimeSeconds(1797600654);
        var until = since.AddSeconds(1);

        Assert.Empty(await service.GetEventsAsync(since, until).WaitAsync(Guard));
        Assert.Equal(["--session first events --format json --since 1797600654 --until 1797600655"],
            _stub.Invocations(_stub.Quiet));
    }

    [Theory]
    [InlineData("First")]
    [InlineData("Space & %PATH% !")]
    public async Task Upload_CapturesTheNamedSessionBeforeStaging(string sessionName)
    {
        var context = new WslcSessionContext();
        context.Select(sessionName);
        var source = Path.Combine(_stub.Directory, "source.txt");
        await File.WriteAllTextAsync(source, "test content");
        var executable = _stub.Quiet;
        var service = Service(_stub.Quiet, sessionContext: context, stagingRoot: () =>
        {
            context.Select("Second");
            executable = _stub.Fail;
            return Path.Combine(_stub.Directory, "staging");
        }, pathProvider: () => executable);

        var result = await service.CopyToContainerAsync("container-id", source, "/tmp").WaitAsync(Guard);

        Assert.True(result.Success, result.ErrorText);
        Assert.Equal("Second", context.SelectedSessionName);
        Assert.Equal([$"--session \"{sessionName}\" container cp --quiet - \"container-id:/\""],
            _stub.Invocations(_stub.Quiet));
        Assert.Empty(_stub.Invocations(_stub.Fail));
    }

    [Theory]
    [InlineData(null, "container cp --quiet - \"container-id:/\"")]
    [InlineData("First", "--session \"First\" container cp --quiet - \"container-id:/\"")]
    public async Task Upload_UsesBoundRunnerRatherThanTheMutableFallbackContext(string? name, string expected)
    {
        var context = new WslcSessionContext();
        context.Select("Second");
        var source = Path.Combine(_stub.Directory, "source.txt");
        await File.WriteAllTextAsync(source, "test content");
        var service = Service(_stub.Quiet, sessionContext: context,
            stagingRoot: () => Path.Combine(_stub.Directory, "staging"),
            boundTarget: new WslcSessionTarget(name));

        var result = await service.CopyToContainerAsync("container-id", source, "/tmp").WaitAsync(Guard);

        Assert.True(result.Success, result.ErrorText);
        Assert.Equal([expected], _stub.Invocations(_stub.Quiet));
    }

    [Fact]
    public async Task Upload_RevalidatesSessionAfterStagingBeforeStartingCopy()
    {
        var source = Path.Combine(_stub.Directory, "source.txt");
        await File.WriteAllTextAsync(source, "test content");
        var service = Service(_stub.Quiet, boundTarget: new WslcSessionTarget("first"),
            stagingRoot: () => Path.Combine(_stub.Directory, "staging"),
            scopeVerifier: _ => throw new InvalidOperationException("Session changed"));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CopyToContainerAsync("container-id", source, "/tmp"));

        Assert.Equal("Session changed", error.Message);
        Assert.Empty(_stub.Invocations(_stub.Quiet));
    }

    [Fact]
    public async Task Download_RejectsChangedSessionBeforePreparingDestination()
    {
        var destination = Path.Combine(_stub.Directory, "report.txt");
        await File.WriteAllTextAsync(destination, "preserve");
        var service = Service(_stub.Quiet, boundTarget: new WslcSessionTarget("first"),
            scopeVerifier: _ => throw new InvalidOperationException("Session changed"));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CopyFromContainerAsync("container-id", "/report.txt", _stub.Directory));

        Assert.Equal("preserve", await File.ReadAllTextAsync(destination));
        Assert.Empty(_stub.Invocations(_stub.Quiet));
    }

    [Fact]
    public async Task Run_InteractiveInTheForeground_IsRefusedWithoutLaunching()
    {
        var service = Service(_stub.Quiet);

        var result = await service.RunContainerAsync(new RunContainerOptions
        {
            Image = "ubuntu", Detached = false, Interactive = true, Command = "bash",
        }).WaitAsync(Guard);

        Assert.False(result.Success);
        Assert.Equal(RunContainerOptions.ForegroundInteractiveError, result.StandardError);
        Assert.Empty(_stub.Invocations(_stub.Quiet));
    }

    [Theory]
    [InlineData(false, "always")]
    [InlineData(true, "no")]
    public async Task NativeCreationRetiresOnlyMatchingAssignedLegacyRestartPolicy(bool create, string policy)
    {
        var current = new RestartPolicyConfig
        {
            ContainerName = "web", Policy = RestartPolicyKind.Always,
            SessionOwner = AutomationSessionOwner.Capture(_stub.Quiet, WslcSessionTarget.Default),
        };
        var other = new RestartPolicyConfig
        {
            ContainerName = "web", Policy = RestartPolicyKind.Always,
            SessionOwner = AutomationSessionOwner.Capture(_stub.Quiet, new WslcSessionTarget("other")),
        };
        var unassigned = new RestartPolicyConfig { ContainerName = "unassigned", Policy = RestartPolicyKind.Always };
        List<RestartPolicyConfig>? saved = null;
        var service = Service(_stub.Quiet, restartPolicies: [current, other, unassigned],
            saveRestartPolicies: policies => saved = policies);
        var options = new RunContainerOptions { Image = "ubuntu", Name = "web", RestartPolicy = policy };

        var result = create ? await service.CreateContainerAsync(options) : await service.RunContainerAsync(options);

        Assert.True(result.Success, result.ErrorText);
        Assert.Equal(new[] { other, unassigned }, saved);
        Assert.Contains(_stub.Invocations(_stub.Quiet), command => command.Contains("--restart " + policy, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InvalidCpuLimitDoesNotInvokeEngine(bool create)
    {
        var service = Service(_stub.Quiet);
        var options = new RunContainerOptions { Image = "fixture", CpuLimit = "NaN" };

        await Assert.ThrowsAsync<ArgumentException>(() =>
            create ? service.CreateContainerAsync(options) : service.RunContainerAsync(options));

        Assert.Empty(_stub.Invocations(_stub.Quiet));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CpuLimitValidationDoesNotMaskEngineFailuresOrRetry(bool create)
    {
        var service = Service(_stub.Fail);
        var options = new RunContainerOptions { Image = "fixture", CpuLimit = "0.5" };

        var result = await (create ? service.CreateContainerAsync(options) : service.RunContainerAsync(options));

        Assert.False(result.Success);
        Assert.Equal(1, result.ExitCode);
        Assert.Equal("Volume not found", result.StandardError.Trim());
        Assert.Contains("--cpus 0.5", Assert.Single(_stub.Invocations(_stub.Fail)));
    }

    [Fact]
    public async Task ManagedDefaultAliasUsesDefaultSessionStopIntentWhileKeepingExplicitEngineTarget()
    {
        var suppression = new RestartSuppressionState();
        var owner = AutomationSessionOwner.Capture(_stub.Quiet, WslcSessionTarget.Default);
        suppression.Suppress("web", owner);
        var service = Service(_stub.Quiet, boundTarget: new WslcSessionTarget("wslc-cli-user"),
            suppression: suppression, managedOwner: owner);

        var result = await service.RunContainerAsync(new RunContainerOptions
        {
            Image = "ubuntu", Name = "web", Detached = true,
        }).WaitAsync(Guard);

        Assert.True(result.Success, result.ErrorText);
        Assert.False(suppression.IsSuppressed("web", owner));
        Assert.Contains(_stub.Invocations(_stub.Quiet), command => command.StartsWith("--session wslc-cli-user "));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StartOrRestartDoesNotRunWhileManualStopIsPending(bool restart)
    {
        var executable = Path.Combine(_stub.Directory, "named-container.cmd");
        await File.WriteAllTextAsync(executable,
            "@echo off\r\n>>\"%~dpn0.log\" echo(%*\r\necho {\"Name\":\"web\"}\r\nexit /b 0\r\n");
        var suppression = new RestartSuppressionState();
        var owner = AutomationSessionOwner.Capture(executable, WslcSessionTarget.Default);
        var pending = suppression.BeginPendingStop("web", owner, "id");
        var service = Service(executable, suppression: suppression);

        await Assert.ThrowsAsync<RestartSuppressionState.StartBlockedException>(() => restart
            ? service.RestartContainerAsync("id")
            : service.StartContainerAsync("id"));
        Assert.Equal(["inspect --type container id"], _stub.Invocations(executable));

        suppression.CompletePendingStop(pending, success: true);
        var result = restart ? await service.RestartContainerAsync("id") : await service.StartContainerAsync("id");
        Assert.True(result.Success);
        Assert.False(suppression.IsSuppressed("web", owner));
        Assert.Contains(_stub.Invocations(executable), invocation =>
            invocation.StartsWith(restart ? "restart " : "start ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AutomaticStartDoesNotOverrideStopCompletedAfterItsDecision()
    {
        var suppression = new RestartSuppressionState();
        var owner = AutomationSessionOwner.Capture(_stub.Quiet, WslcSessionTarget.Default);
        var service = Service(_stub.Quiet, suppression: suppression);
        var decisionVersion = suppression.Version;
        suppression.Suppress("web", owner);

        await Assert.ThrowsAsync<RestartSuppressionState.StartBlockedException>(() =>
            service.StartContainerAsync("web", explicitStart: false, maximumStopVersion: decisionVersion));
        Assert.Empty(_stub.Invocations(_stub.Quiet));

        var composeStyleStart = await service.StartContainerAsync("web", explicitStart: false);
        Assert.True(composeStyleStart.Success);
        Assert.True(suppression.IsSuppressed("web", owner));
    }

    [Fact]
    public async Task ManagedDefaultAliasRecordsHealthAgainstTheDefaultOwner()
    {
        var health = new List<HealthCheckConfig>();
        var settings = NetworkTestProxy.Create<ISettingsService>((method, args) => method.Name switch
        {
            "get_WslcPath" => _stub.Quiet,
            "get_HealthChecks" => health,
            "set_HealthChecks" => SetHealth((List<HealthCheckConfig>)args[0]!),
            "get_RestartPolicies" => new List<RestartPolicyConfig>(),
            nameof(ISettingsService.Save) => null,
            _ => throw new InvalidOperationException(method.Name),
        });
        object? SetHealth(List<HealthCheckConfig> value) { health = value; return null; }
        var capabilities = NetworkTestProxy.Create<IWslcCapabilitiesService>((method, _) => method.Name switch
        {
            nameof(IWslcCapabilitiesService.GetAsync) => Task.FromResult(
                new WslcCapabilities(_stub.Quiet, "3.0.1.0", new Dictionary<WslcFeature, WslcCapability>())),
            _ => throw new InvalidOperationException(method.Name),
        });
        var owner = AutomationSessionOwner.Capture(_stub.Quiet, WslcSessionTarget.Default);
        var runner = new ProcessRunner(settings, fixedSession: new("wslc-cli-user"), fixedExecutablePath: _stub.Quiet);
        var service = new WslcService(runner, NullLogger<WslcService>.Instance, capabilities, settings,
            new RestartSuppressionState(), managedOwner: owner);

        var result = await service.RunContainerAsync(new RunContainerOptions
        {
            Image = "ubuntu", Name = "web", Detached = true,
            Health = new NativeHealthOptions { Test = ["CMD-SHELL", "true"] },
        }).WaitAsync(Guard);

        Assert.True(result.Success, result.ErrorText);
        Assert.Equal(owner, Assert.Single(health).SessionOwner);
    }

    [Theory]
    [InlineData(true, true, "run -d -i ubuntu bash")]
    [InlineData(true, false, "run -d ubuntu bash")]
    [InlineData(false, false, "run ubuntu bash")]
    public async Task Run_EveryOtherCombination_IsUnchanged(bool detached, bool interactive, string expected)
    {
        var service = Service(_stub.Quiet);

        var result = await service.RunContainerAsync(new RunContainerOptions
        {
            Image = "ubuntu", Detached = detached, Interactive = interactive, Command = "bash",
        }).WaitAsync(Guard);

        Assert.True(result.Success, result.ErrorText);
        Assert.Equal([expected], _stub.Invocations(_stub.Quiet));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunAndCreateWithoutOptionalFeaturesSkipCapabilityProbe(bool create)
    {
        var capabilityReads = 0;
        var service = Service(_stub.Quiet, onCapabilityProbe: () => capabilityReads++);

        var result = create
            ? await service.CreateContainerAsync(new RunContainerOptions { Image = "ubuntu" }).WaitAsync(Guard)
            : await service.RunContainerAsync(new RunContainerOptions { Image = "ubuntu" }).WaitAsync(Guard);

        Assert.True(result.Success, result.ErrorText);
        Assert.Equal(0, capabilityReads);
        Assert.Single(_stub.Invocations(_stub.Quiet));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CapabilityRequestsStillProbeBeforeMutation(bool create)
    {
        var capabilityReads = 0;
        var service = Service(_stub.Quiet, onCapabilityProbe: () => capabilityReads++);
        var options = new RunContainerOptions { Image = "ubuntu", AddedCapabilities = ["NET_ADMIN"] };

        var result = create
            ? await service.CreateContainerAsync(options).WaitAsync(Guard)
            : await service.RunContainerAsync(options).WaitAsync(Guard);

        Assert.False(result.Success);
        Assert.Equal(1, capabilityReads);
        Assert.Empty(_stub.Invocations(_stub.Quiet));
    }

    [Theory]
    [InlineData(null, 0)]
    [InlineData("5s", 1)]
    public async Task HealthConfigurationProbesOnlyWhenStartIntervalIsRequested(
        string? startInterval, int expectedCapabilityReads)
    {
        var engine = Path.Combine(_stub.Directory, "create-with-id.cmd");
        var id = new string('a', 64);
        await File.WriteAllTextAsync(engine,
            $"@echo off\r\n>>\"%~dpn0.log\" echo(%*\r\necho {id}\r\nexit /b 0\r\n");
        var capabilityReads = 0;
        var service = Service(engine, onCapabilityProbe: () => capabilityReads++);

        var result = await service.CreateContainerAsync(new RunContainerOptions
        {
            Image = "ubuntu",
            Name = "web",
            Health = new NativeHealthOptions { Test = ["CMD-SHELL", "true"], StartInterval = startInterval },
        }).WaitAsync(Guard);

        Assert.True(result.Success, result.ErrorText);
        Assert.Equal(expectedCapabilityReads, capabilityReads);
        var command = Assert.Single(_stub.Invocations(engine));
        if (startInterval is null)
            Assert.Contains("--health-cmd true", command);
        else
            Assert.Contains("--no-healthcheck", command);
    }

    [Fact]
    public async Task Restart_UsesNativeRestartWithTimeoutAndSignal()
    {
        var service = Service(_stub.Quiet);

        var result = await service.RestartContainerAsync("web", 10, "SIGQUIT").WaitAsync(Guard);

        Assert.True(result.Success, result.ErrorText);
        Assert.Equal(["restart -t 10 -s SIGQUIT web"], _stub.Invocations(_stub.Quiet));
    }

    [Fact]
    public async Task PullAndPush_AllTags_BuildDockerParityArguments()
    {
        var service = Service(_stub.Quiet);

        // WSLC 3.0.1 rejects a tag with --all-tags for both pull and push, so the tag is stripped.
        Assert.True((await service.PullImageAsync("ghcr.io/owner/app:1", allTags: true).WaitAsync(Guard)).Success);
        Assert.True((await service.PullImageAsync("localhost:5000/team/app@sha256:abc", _ => { }, allTags: true).WaitAsync(Guard)).Success);
        Assert.True((await service.PushImageAsync("ghcr.io/owner/app:1", allTags: true).WaitAsync(Guard)).Success);
        Assert.True((await service.PullImageAsync("localhost:5000/team/app:2").WaitAsync(Guard)).Success);

        Assert.Equal(
            ["pull --all-tags ghcr.io/owner/app", "pull --all-tags localhost:5000/team/app", "push --all-tags ghcr.io/owner/app",
             "pull localhost:5000/team/app:2"],
            _stub.Invocations(_stub.Quiet));
    }

    [Fact]
    public async Task SaveLoadImportExport_UseNativeArguments()
    {
        var service = Service(_stub.Quiet);

        Assert.True((await service.SaveImagesAsync(["app:1", "app:2"], @"C:\temp\images.tar").WaitAsync(Guard)).Success);
        Assert.True((await service.LoadImageAsync(@"C:\temp\images.tar").WaitAsync(Guard)).Success);
        Assert.True((await service.ImportImageAsync(@"C:\temp\rootfs.tar", "localhost/imported:latest").WaitAsync(Guard)).Success);
        Assert.True((await service.ExportContainerAsync("web", @"C:\temp\web.tar").WaitAsync(Guard)).Success);

        Assert.Equal([
            @"save --output C:\temp\images.tar app:1 app:2",
            @"load --input C:\temp\images.tar --quiet",
            @"import C:\temp\rootfs.tar localhost/imported:latest",
            @"export --output C:\temp\web.tar web",
        ], _stub.Invocations(_stub.Quiet));
    }

    [Fact]
    public async Task LogsInspectAndListSize_UseRequestedFlags()
    {
        var service = Service(_stub.Json);

        await service.ListContainersAsync(all: true, includeSize: true).WaitAsync(Guard);
        await service.ListImagesAsync(showAll: true).WaitAsync(Guard);

        var quietService = Service(_stub.Quiet);
        Assert.True((await quietService.GetLogsAsync("web", 42, details: true, timestamps: true).WaitAsync(Guard)).Success);
        Assert.True((await quietService.InspectContainerAsync("web", includeSize: true).WaitAsync(Guard)).Success);

        Assert.Equal(["list --format json --all --size", "images --digests --format json --all"],
            _stub.Invocations(_stub.Json));
        Assert.Equal(["logs --details --timestamps --tail 42 web", "inspect --type container --size web"],
            _stub.Invocations(_stub.Quiet));
    }

    [Fact]
    public async Task NetworkInventory_FailedCommandThrowsInsteadOfReturningEmptyList()
    {
        var service = Service(_stub.Fail);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ListNetworksAsync().WaitAsync(Guard));

        Assert.Contains("Resource inventory failed", error.Message);
        Assert.DoesNotContain("Volume not found", error.Message);
        Assert.Equal(["network list --format json"], _stub.Invocations(_stub.Fail));
    }

    [Fact]
    public async Task StatisticsFailuresAndInvalidJsonDoNotAppearAsEmptySamples()
    {
        var failed = Service(_stub.Fail);
        var malformed = Service(_stub.Quiet);
        var empty = Service(_stub.Json);

        await Assert.ThrowsAsync<InvalidOperationException>(() => failed.GetStatsAsync().WaitAsync(Guard));
        await Assert.ThrowsAnyAsync<System.Text.Json.JsonException>(() => malformed.GetStatsAsync().WaitAsync(Guard));
        Assert.Empty(await empty.GetStatsAsync().WaitAsync(Guard));
        await Assert.ThrowsAsync<InvalidOperationException>(() => failed.GetStatsAsync("container").WaitAsync(Guard));
        await Assert.ThrowsAnyAsync<System.Text.Json.JsonException>(() => malformed.GetStatsAsync("container").WaitAsync(Guard));
        Assert.Null(await empty.GetStatsAsync("container").WaitAsync(Guard));
    }

    [Fact]
    public void StripTag_KeepsRegistryPorts()
    {
        Assert.Equal("localhost:5000/team/app", WslcService.StripTag("localhost:5000/team/app:1.0"));
        Assert.Equal("ghcr.io/team/app", WslcService.StripTag("ghcr.io/team/app@sha256:abc"));
        Assert.Equal("ubuntu", WslcService.StripTag("ubuntu"));
    }

    [Fact]
    public async Task CreateNetwork_EmitsDriverOptionsLabelsAndInternal()
    {
        var service = Service(_stub.Quiet);

        var result = await service.CreateNetworkAsync(
            "app-net",
            "bridge",
            ["com.example.mode=fast"],
            new Dictionary<string, string> { ["com.example.owner"] = "tests" },
            subnet: "172.28.0.0/24",
            gateway: "172.28.0.1",
            ipRange: "172.28.0.128/25",
            internalNetwork: true).WaitAsync(Guard);

        Assert.True(result.Success, result.ErrorText);
        Assert.Equal(
            ["network create --driver bridge --opt com.example.mode=fast --label com.example.owner=tests --internal --subnet 172.28.0.0/24 --gateway 172.28.0.1 --ip-range 172.28.0.128/25 app-net"],
            _stub.Invocations(_stub.Quiet));
    }

    [Fact]
    public async Task CreateNetwork_EmitsIpv6OnlyWhenRequested()
    {
        var service = Service(_stub.Quiet);

        var result = await service.CreateNetworkAsync("v6-net", ipv6: true).WaitAsync(Guard);

        Assert.True(result.Success, result.ErrorText);
        Assert.Equal(["network create --ipv6 v6-net"], _stub.Invocations(_stub.Quiet));
    }

    [Theory]
    [InlineData("-", null)]
    [InlineData(" -\t", "Dockerfile.dev")]
    [InlineData("-", "-")]
    public async Task Build_WithStdinContext_IsRefusedWithoutLaunching(string context, string? dockerfile)
    {
        var service = Service(_stub.Quiet);

        var result = await service.BuildImageAsync(context, "app:1", dockerfile).WaitAsync(Guard);

        Assert.False(result.Success);
        Assert.Equal(WslcService.StdinBuildContextError, result.StandardError);
        Assert.Empty(_stub.Invocations(_stub.Quiet));
    }

    [Theory]
    [InlineData(@".\-")]
    [InlineData(@"C:\src\-")]
    public async Task Build_WithADashNamedContextFolder_IsUnchanged(string context)
    {
        var service = Service(_stub.Quiet);

        var result = await service.BuildImageAsync(context, "app:1", null).WaitAsync(Guard);

        Assert.True(result.Success, result.ErrorText);
        Assert.Equal([$"build -t app:1 {context}"], _stub.Invocations(_stub.Quiet));
    }

    [Theory]
    [InlineData("-")]
    [InlineData(" - ")]
    public async Task Build_WithStdinDockerfile_IsRefusedWithoutLaunching(string dockerfile)
    {
        var service = Service(_stub.Quiet);

        var result = await service.BuildImageAsync("ctx", "app:1", dockerfile).WaitAsync(Guard);

        Assert.False(result.Success);
        Assert.Equal(WslcService.StdinDockerfileError, result.StandardError);
        Assert.Empty(_stub.Invocations(_stub.Quiet));
    }

    [Theory]
    [InlineData(null, "build -t app:1 ctx")]
    [InlineData("Dockerfile.dev", "build -t app:1 -f Dockerfile.dev ctx")]
    [InlineData("docker/-", "build -t app:1 -f docker/- ctx")]
    public async Task Build_WithADockerfilePath_IsUnchanged(string? dockerfile, string expected)
    {
        var service = Service(_stub.Quiet);

        var result = await service.BuildImageAsync("ctx", "app:1", dockerfile).WaitAsync(Guard);

        Assert.True(result.Success, result.ErrorText);
        Assert.Equal([expected], _stub.Invocations(_stub.Quiet));
    }

    [Theory]
    [InlineData("-", true)]
    [InlineData(" -\t", true)]
    [InlineData("--", false)]
    [InlineData("./-", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsStdinBuildInput_MatchesOnlyTheBareDash(string? path, bool expected) =>
        Assert.Equal(expected, WslcService.IsStdinBuildInput(path));

    [Theory]
    [InlineData(nameof(IWslcService.PullImageAsync))]
    [InlineData(nameof(IWslcService.PushImageAsync))]
    [InlineData(nameof(IWslcService.RunContainerAsync))]
    public async Task RegistryAllowlist_BlocksRegistryMutationsBeforeLaunch(string method)
    {
        var policy = new StaticPolicy(new WslRegistryAllowlist(WslRegistryAllowlistState.Configured, ["ghcr.io"]));
        var service = Service(_stub.Quiet, policy: policy);

        var result = method switch
        {
            nameof(IWslcService.PullImageAsync) => await service.PullImageAsync("docker.io/library/nginx"),
            nameof(IWslcService.PushImageAsync) => await service.PushImageAsync("docker.io/library/nginx"),
            nameof(IWslcService.RunContainerAsync) => await service.RunContainerAsync(new RunContainerOptions
            {
                Image = "docker.io/library/nginx",
            }),
            _ => throw new ArgumentOutOfRangeException(nameof(method)),
        };

        Assert.False(result.Success);
        Assert.Contains("not on your organization's approved registry list", result.ErrorText);
        Assert.Empty(_stub.Invocations(_stub.Quiet));
    }

    [Theory]
    [InlineData("4b275f7b1982", true)]
    [InlineData("sha256:4b275f7b1982d1e4c5f6a7b8c9d0e1f2a3b4c5d6e7f8091a2b3c4d5e6f708192", true)]
    [InlineData("0123456789ab", false)]
    public async Task RegistryAllowlist_AllowsRunningALocalImageById(string image, bool allowed)
    {
        // Compose runs each service by the local image ID it resolved after an allowed pull. A bare
        // ID would otherwise be read as a Docker Hub name and blocked.
        var policy = new StaticPolicy(new WslRegistryAllowlist(WslRegistryAllowlistState.Configured, ["ghcr.io"]));
        var service = Service(_stub.LocalImage, policy: policy);

        var result = await service.RunContainerAsync(new RunContainerOptions { Image = image }).WaitAsync(Guard);

        Assert.Equal(allowed, result.Success);
        Assert.Equal(allowed, _stub.Invocations(_stub.LocalImage).Any(line => line.StartsWith("run ", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Build_WhenAllowlistConfigured_IsRefusedBeforeLaunch()
    {
        var policy = new StaticPolicy(new WslRegistryAllowlist(WslRegistryAllowlistState.Configured, ["ghcr.io"]));
        var service = Service(_stub.Quiet, policy: policy);

        var result = await service.BuildImageAsync("ctx", "ghcr.io/owner/app:1", null).WaitAsync(Guard);

        Assert.False(result.Success);
        Assert.Equal(WslRegistryPolicyGuard.BuildBlockedMessage, result.ErrorText);
        Assert.Empty(_stub.Invocations(_stub.Quiet));
    }

    [Fact]
    public async Task RegistryAllowlist_DoesNotBlockLocalImageArchiveOperations()
    {
        var policy = new StaticPolicy(new WslRegistryAllowlist(WslRegistryAllowlistState.Configured, ["ghcr.io"]));
        var service = Service(_stub.Quiet, policy: policy);

        Assert.True((await service.SaveImagesAsync(["docker.io/library/nginx:local"], @"C:\temp\images.tar").WaitAsync(Guard)).Success);
        Assert.True((await service.LoadImageAsync(@"C:\temp\images.tar").WaitAsync(Guard)).Success);
        Assert.True((await service.ImportImageAsync(@"C:\temp\rootfs.tar", "docker.io/library/imported:local").WaitAsync(Guard)).Success);
        Assert.True((await service.TagImageAsync("sha256:abc", "docker.io/library/retagged:local").WaitAsync(Guard)).Success);

        Assert.Equal([
            @"save --output C:\temp\images.tar docker.io/library/nginx:local",
            @"load --input C:\temp\images.tar --quiet",
            @"import C:\temp\rootfs.tar docker.io/library/imported:local",
            "tag sha256:abc docker.io/library/retagged:local",
        ], _stub.Invocations(_stub.Quiet));
    }

    private static Task<CommandResult> Prune(IWslcService service, string method) => (method switch
    {
        nameof(IWslcService.PruneContainersAsync) => service.PruneContainersAsync(),
        nameof(IWslcService.PruneImagesAsync) => service.PruneImagesAsync(),
        nameof(IWslcService.PruneVolumesAsync) => service.PruneVolumesAsync(),
        nameof(IWslcService.PruneNetworksAsync) => service.PruneNetworksAsync(),
        _ => throw new ArgumentOutOfRangeException(nameof(method)),
    }).WaitAsync(Guard);

    private static WslcService Service(string engine, string? settingsPath = null, IWslPolicyService? policy = null,
        WslcSessionContext? sessionContext = null, Func<string>? stagingRoot = null,
        Func<string>? pathProvider = null, WslcSessionTarget? boundTarget = null,
        RestartSuppressionState? suppression = null, AutomationSessionOwner? managedOwner = null,
        Func<CancellationToken, Task>? scopeVerifier = null,
        List<RestartPolicyConfig>? restartPolicies = null,
        Action<List<RestartPolicyConfig>>? saveRestartPolicies = null,
        Action? onCapabilityProbe = null,
        bool withRuntimeGuard = false)
    {
        var snapshot = new WslcCapabilities(engine, "3.1.0.0", new Dictionary<WslcFeature, WslcCapability>
        {
            [WslcFeature.NetworkCreateIpv6] = new(WslcCapabilitySupport.Supported),
        });
        var capabilities = NetworkTestProxy.Create<IWslcCapabilitiesService>((method, _) => method.Name switch
        {
            nameof(IWslcCapabilitiesService.GetAsync) => GetCapabilities(),
            nameof(IWslcCapabilitiesService.Invalidate) => null,
            _ => throw new NotSupportedException(method.Name),
        });
        var path = settingsPath ?? engine;
        var settings = NetworkTestProxy.Create<ISettingsService>((method, methodArgs) => method.Name switch
        {
            "get_WslcPath" => pathProvider?.Invoke() ?? path,
            "get_HealthChecks" => new List<HealthCheckConfig>(),
            "set_HealthChecks" => null,
            "get_RestartPolicies" => restartPolicies ?? [],
            "set_RestartPolicies" => SetRestartPolicies((List<RestartPolicyConfig>)methodArgs[0]!),
            nameof(ISettingsService.Save) => null,
            "add_Changed" or "remove_Changed" => null,
            _ => throw new NotSupportedException(method.Name),
        });
        var runner = new ProcessRunner(settings, sessionContext, fixedSession: boundTarget, scopeVerifier: scopeVerifier);
        var runtimeGuard = withRuntimeGuard
            ? new AiRuntimeLifecycleGuard(settings, new AiLocalEndpointGuard(), () => { },
                action => { action(); return Task.CompletedTask; })
            : null;
        return new WslcService(runner, NullLogger<WslcService>.Instance, capabilities, settings,
            suppression ?? new RestartSuppressionState(), policy, fileTransferStagingRoot: stagingRoot,
            sessionContext: sessionContext, managedOwner: managedOwner, aiRuntimeGuard: runtimeGuard);

        object? SetRestartPolicies(List<RestartPolicyConfig> policies)
        {
            restartPolicies = policies;
            saveRestartPolicies?.Invoke(policies);
            return null;
        }

        Task<WslcCapabilities> GetCapabilities()
        {
            onCapabilityProbe?.Invoke();
            return Task.FromResult(snapshot);
        }
    }

    /// <summary>
    /// Supplies a fixed registry allowlist so <c>WslcService</c> command tests can focus on argument generation.
    /// </summary>
    private sealed class StaticPolicy(WslRegistryAllowlist allowlist) : IWslPolicyService
    {
        public WslPolicySnapshot GetPolicy() => new(true, true, allowlist);
    }
}
