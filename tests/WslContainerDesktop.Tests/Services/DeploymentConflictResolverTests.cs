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

using WslContainerDesktop.Models;
using WslContainerDesktop.Services;
using Xunit;

namespace WslContainerDesktop.Tests.Services;

/// <summary>
/// A new deployment must never make room for itself by disturbing something already running. The
/// assistant previously hit a name clash and decided on its own to stop and remove the user's
/// SQL Server to free the name; these pin the behaviour that makes that unnecessary.
/// </summary>
public class DeploymentConflictResolverTests
{
    private static ContainerInfo Existing(string name, params int[] hostPorts) => new()
    {
        Id = Guid.NewGuid().ToString("N"),
        Name = name,
        StateValue = (int)ContainerState.Running,
        PortsKnown = true,
        Ports = hostPorts.Select(p => new PortMapping { HostPort = p, ContainerPort = p }).ToList(),
    };

    private static DeploymentConflictResolver Resolver(params ContainerInfo[] inventory) =>
        new(NetworkTestProxy.Create<IWslcService>((method, _) =>
            method.Name switch
            {
                nameof(IWslcService.ListContainersAsync) => Task.FromResult<IReadOnlyList<ContainerInfo>>(inventory),
                nameof(IWslcService.ListVolumesAsync) => Task.FromResult<IReadOnlyList<VolumeInfo>>([]),
                _ => throw new InvalidOperationException($"Unexpected engine call: {method.Name}"),
            }));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TemplateStorageIsolationPreservesAliasesAndBinds(bool attached)
    {
        var existing = Existing("other");
        var resolver = new DeploymentConflictResolver(NetworkTestProxy.Create<IWslcService>((method, args) => method.Name switch
        {
            nameof(IWslcService.ListContainersAsync) => (bool)args[0]!
                ? Task.FromResult<IReadOnlyList<ContainerInfo>>([existing])
                : throw new InvalidOperationException("Expected all containers"),
            nameof(IWslcService.ListVolumesAsync) => Task.FromResult<IReadOnlyList<VolumeInfo>>(
                [new() { Name = "data" }, new() { Name = "data-2" }]),
            nameof(IWslcService.InspectContainerAsync) => Task.FromResult(new CommandResult
            {
                StandardOutput = attached
                    ? """{"Mounts":[{"Type":"volume","Name":"data","Destination":"/data"}]}"""
                    : """{"Mounts":[]}""",
            }),
            _ => throw new InvalidOperationException(method.Name),
        }));
        var options = new RunContainerOptions { Image = "img", Name = "different",
            Volumes = { "data:/data", "data:/backup:ro", "/host:/host" },
            Mounts = { new() { Type = "volume", Source = "data", Target = "/other" } } };

        await resolver.ResolveAsync(options, isolateAttachedVolumes: true);

        var expected = attached ? "data-3" : "data";
        Assert.Equal([$"{expected}:/data", $"{expected}:/backup:ro", "/host:/host"], options.Volumes);
        Assert.Equal(expected, options.Mounts[0].Source);
    }

    [Fact]
    public async Task UnknownStorageRefusesTemplateWithoutChangingOptions()
    {
        var resolver = new DeploymentConflictResolver(NetworkTestProxy.Create<IWslcService>((method, _) => method.Name switch
        {
            nameof(IWslcService.ListContainersAsync) => Task.FromResult<IReadOnlyList<ContainerInfo>>([Existing("other", 8080)]),
            nameof(IWslcService.ListVolumesAsync) => Task.FromResult<IReadOnlyList<VolumeInfo>>([new() { Name = "data" }]),
            nameof(IWslcService.InspectContainerAsync) => Task.FromResult(new CommandResult { StandardOutput = "{}" }),
            _ => throw new InvalidOperationException(method.Name),
        }));
        var options = new RunContainerOptions { Image = "img", Name = "different",
            Volumes = { "data:/data" }, PortMappings = { "8080:80" } };
        await Assert.ThrowsAsync<InvalidOperationException>(() => resolver.ResolveAsync(options, isolateAttachedVolumes: true));
        Assert.Equal(["data:/data"], options.Volumes);
        Assert.Equal(["8080:80"], options.PortMappings);
    }

    [Theory]
    [InlineData(true, "attached")]
    [InlineData(true, "missing")]
    [InlineData(true, "unknown")]
    [InlineData(false, "appeared")]
    public async Task ChangedApprovedStorageNeverRuns(bool initiallyExists, string change)
    {
        var afterReview = false;
        var runs = 0;
        var stopped = Existing("other");
        stopped.StateValue = (int)ContainerState.Stopped;
        var resolver = new DeploymentConflictResolver(NetworkTestProxy.Create<IWslcService>((method, args) => method.Name switch
        {
            nameof(IWslcService.ListContainersAsync) => (bool)args[0]!
                ? Task.FromResult<IReadOnlyList<ContainerInfo>>(afterReview ? [stopped] : [])
                : throw new InvalidOperationException("Expected all containers"),
            nameof(IWslcService.ListVolumesAsync) => Task.FromResult<IReadOnlyList<VolumeInfo>>(
                (afterReview ? change != "missing" : initiallyExists) ? [new() { Name = "data" }] : []),
            nameof(IWslcService.InspectContainerAsync) => Task.FromResult(new CommandResult
            {
                StandardOutput = change switch
                {
                    "attached" => """{"Mounts":[{"Type":"volume","Name":"data","Destination":"/data"}]}""",
                    "unknown" => "{}",
                    _ => """{"Mounts":[]}""",
                },
            }),
            nameof(IWslcService.RunContainerAsync) => Run(),
            _ => throw new InvalidOperationException(method.Name),
        }));
        Task<CommandResult> Run() { runs++; return Task.FromResult(new CommandResult()); }
        var options = new RunContainerOptions { Image = "img", Name = "different", Volumes = { "data:/data" } };
        var adjustment = await resolver.ResolveAsync(options, isolateAttachedVolumes: true);
        afterReview = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => resolver.RunResolvedAsync(options, adjustment));
        Assert.Equal(0, runs);
        Assert.Equal(["data:/data"], options.Volumes);
    }

    [Fact]
    public async Task AFreshNameAndPortAreLeftExactlyAsRequested()
    {
        var options = new RunContainerOptions { Image = "img", Name = "sqlserver", PortMappings = { "1433:1433" } };

        var adjustment = await Resolver().ResolveAsync(options);

        Assert.False(adjustment.Adjusted);
        Assert.Equal("sqlserver", options.Name);
        Assert.Equal(["1433:1433"], options.PortMappings);
        Assert.Empty(adjustment.Summary);
    }

    [Fact]
    public async Task AClashingNameMovesAsideInsteadOfTouchingTheExistingContainer()
    {
        var options = new RunContainerOptions { Image = "img", Name = "sqlserver" };

        var adjustment = await Resolver(Existing("sqlserver")).ResolveAsync(options);

        Assert.Equal("sqlserver-2", options.Name);
        Assert.Equal("sqlserver", adjustment.OriginalName);
        Assert.Contains("in use", adjustment.Summary);
    }

    /// <summary>The engine reports names with Docker's leading slash in its own conflict messages.</summary>
    [Fact]
    public async Task ALeadingSlashOnTheExistingNameStillCountsAsAClash()
    {
        var options = new RunContainerOptions { Image = "img", Name = "sqlserver" };

        await Resolver(Existing("/sqlserver")).ResolveAsync(options);

        Assert.Equal("sqlserver-2", options.Name);
    }

    [Fact]
    public async Task SuffixesSkipNamesThatAreAlreadyTaken()
    {
        var options = new RunContainerOptions { Image = "img", Name = "sqlserver" };

        await Resolver(Existing("sqlserver"), Existing("sqlserver-2"), Existing("sqlserver-3")).ResolveAsync(options);

        Assert.Equal("sqlserver-4", options.Name);
    }

    [Fact]
    public async Task AClashingHostPortMovesToAFreeOne()
    {
        var options = new RunContainerOptions { Image = "img", Name = "db", PortMappings = { "1433:1433" } };

        var adjustment = await Resolver(Existing("other", 1433)).ResolveAsync(options);

        Assert.Equal(["1434:1433"], options.PortMappings);
        Assert.Contains("1434", adjustment.Summary);
    }

    [Fact]
    public async Task TcpAndUdpCanShareAHostPort()
    {
        var options = new RunContainerOptions { Image = "img", PortMappings = { "1053:53/tcp", "1053:53/udp" } };

        var adjustment = await Resolver().ResolveAsync(options);

        Assert.False(adjustment.Adjusted);
        Assert.Equal(["1053:53/tcp", "1053:53/udp"], options.PortMappings);
    }

    [Theory]
    [InlineData("127.0.0.1", 6, "127.0.0.1:1053:53/tcp", "127.0.0.1:1054:53/tcp")]
    [InlineData("0:0:0:0:0:0:0:0", 6, "[::1]:1053:53/tcp", "[::1]:1054:53/tcp")]
    [InlineData("127.0.0.1", 17, "127.0.0.1:1053:53/tcp", "127.0.0.1:1053:53/tcp")]
    [InlineData("127.0.0.2", 6, "127.0.0.1:1053:53/tcp", "127.0.0.1:1053:53/tcp")]
    [InlineData("127.0.0.1", 0, "127.0.0.1:1053:53/udp", "127.0.0.1:1054:53/udp")]
    public async Task InventoryConflictsDependOnProtocolAndAddress(string address, int protocol, string mapping, string expected)
    {
        var existing = Existing("other");
        existing.Ports.Add(new PortMapping { HostPort = 1053, ContainerPort = 53, BindingAddress = address, Protocol = protocol });
        var options = new RunContainerOptions { Image = "img", PortMappings = { mapping } };

        await Resolver(existing).ResolveAsync(options);

        Assert.Equal([expected], options.PortMappings);
    }

    [Fact]
    public async Task ComposeServicesCanShareAHostPortAcrossProtocols()
    {
        var project = OpenWebUiLikeProject();
        project.Services[0].Options.PortMappings.Clear();
        project.Services[0].Options.PortMappings.Add("1053:53/tcp");
        project.Services.Add(new ComposeService
        {
            Name = "dns",
            Options = new RunContainerOptions { Image = "img", PortMappings = { "1053:53/udp" } },
        });

        var adjustment = await ProjectResolver().ResolveProjectAsync(project);

        Assert.False(adjustment.Adjusted);
        Assert.Equal(["1053:53/udp"], project.Services[1].Options.PortMappings);
    }

    [Fact]
    public async Task SameProtocolWildcardConflictsWithinADeployment()
    {
        var options = new RunContainerOptions
        {
            Image = "img",
            PortMappings = { "[0:0:0:0:0:0:0:0]:1053:53/udp", "[::1]:1053:53/udp" },
        };

        await Resolver().ResolveAsync(options);

        Assert.Equal(["[0:0:0:0:0:0:0:0]:1053:53/udp", "[::1]:1054:53/udp"], options.PortMappings);
    }

    [Fact]
    public async Task RemappingSkipsOnlyOverlappingBindingsOfTheSameProtocol()
    {
        var existing = Existing("other");
        existing.Ports.AddRange([
            new PortMapping { HostPort = 1053, Protocol = 6 },
            new PortMapping { HostPort = 1054, Protocol = 17 },
        ]);
        var options = new RunContainerOptions { Image = "img", PortMappings = { "1053:53/tcp" } };

        await Resolver(existing).ResolveAsync(options);

        Assert.Equal(["1054:53/tcp"], options.PortMappings);
    }

    [Fact]
    public async Task EphemeralHostPortsAreNotClaimed()
    {
        var options = new RunContainerOptions { Image = "img", PortMappings = { "0:53/tcp", "0:54/tcp" } };

        var adjustment = await Resolver().ResolveAsync(options);

        Assert.False(adjustment.Adjusted);
        Assert.Equal(["0:53/tcp", "0:54/tcp"], options.PortMappings);
    }

    [Fact]
    public async Task NoAvailablePortFailsInsteadOfLeavingAConflict()
    {
        var options = new RunContainerOptions { Image = "img", PortMappings = { "65535:53/tcp" } };

        await Assert.ThrowsAsync<InvalidOperationException>(() => Resolver(Existing("other", 65535)).ResolveAsync(options));
    }

    [Theory]
    [InlineData("127.0.0.1:8080:80", "127.0.0.1:8081:80")]
    [InlineData("8080:80/tcp", "8081:80/tcp")]
    public async Task RemappingPreservesBindAddressAndProtocol(string mapping, string expected)
    {
        var options = new RunContainerOptions { Image = "img", Name = "web", PortMappings = { mapping } };

        await Resolver(Existing("other", 8080)).ResolveAsync(options);

        Assert.Equal([expected], options.PortMappings);
    }

    [Fact]
    public async Task TwoMappingsCannotBeMovedOntoTheSamePort()
    {
        var options = new RunContainerOptions { Image = "img", Name = "web", PortMappings = { "8080:80", "8081:81" } };

        await Resolver(Existing("other", 8080)).ResolveAsync(options);

        Assert.Equal(options.PortMappings.Count, options.PortMappings.Distinct().Count());
        Assert.DoesNotContain("8080:80", options.PortMappings);
    }

    /// <summary>
    /// The point of renaming is an independent deployment. Two database containers sharing one
    /// volume would corrupt each other, which is worse than the clash that was avoided.
    /// </summary>
    [Fact]
    public async Task ARenamedDeploymentGetsItsOwnNamedVolumes()
    {
        var options = new RunContainerOptions
        {
            Image = "img",
            Name = "sqlserver",
            Volumes = { "sqlserver-data:/var/opt/mssql" },
        };

        var adjustment = await Resolver(Existing("sqlserver")).ResolveAsync(options);

        Assert.Equal(["sqlserver-data-2:/var/opt/mssql"], options.Volumes);
        Assert.Contains("own volume", adjustment.Summary);
    }

    [Fact]
    public async Task RenamedDeploymentSkipsAnExistingUnattachedVolume()
    {
        var resolver = new DeploymentConflictResolver(NetworkTestProxy.Create<IWslcService>((method, _) => method.Name switch
        {
            nameof(IWslcService.ListContainersAsync) => Task.FromResult<IReadOnlyList<ContainerInfo>>([Existing("db")]),
            nameof(IWslcService.ListVolumesAsync) => Task.FromResult<IReadOnlyList<VolumeInfo>>([new() { Name = "db-data-2" }]),
            _ => throw new InvalidOperationException(method.Name),
        }));
        var options = new RunContainerOptions { Image = "img", Name = "db", Volumes = { "db-data:/data" } };

        await resolver.ResolveAsync(options);

        Assert.Equal(["db-data-3:/data"], options.Volumes);
    }

    [Fact]
    public async Task RepeatedSourcesShareOneFreshVolumeAndBindMountsStayUnchanged()
    {
        var options = new RunContainerOptions
        {
            Image = "img", Name = "db", Volumes = { "data:/one", "data:/two:ro", "data-2:/three", "/srv/data:/bind" },
            Mounts =
            {
                new() { Type = "volume", Source = "data", Target = "/four" },
                new() { Type = "bind", Source = "/srv/data", Target = "/five" },
            },
        };
        await Resolver(Existing("db")).ResolveAsync(options);
        Assert.Equal(["data-3:/one", "data-3:/two:ro", "data-2-2:/three", "/srv/data:/bind"], options.Volumes);
        Assert.Equal("data-3", options.Mounts[0].Source);
        Assert.Equal("/srv/data", options.Mounts[1].Source);
    }

    [Fact]
    public async Task VolumeInventoryFailureDoesNotChangeOptions()
    {
        var resolver = new DeploymentConflictResolver(NetworkTestProxy.Create<IWslcService>((method, _) => method.Name switch
        {
            nameof(IWslcService.ListContainersAsync) => Task.FromResult<IReadOnlyList<ContainerInfo>>([Existing("db", 8080)]),
            nameof(IWslcService.ListVolumesAsync) => Task.FromException<IReadOnlyList<VolumeInfo>>(new InvalidOperationException("engine down")),
            _ => throw new InvalidOperationException(method.Name),
        }));
        var options = new RunContainerOptions { Image = "img", Name = "db", Volumes = { "data:/data" }, PortMappings = { "8080:80" } };
        await Assert.ThrowsAsync<InvalidOperationException>(() => resolver.ResolveAsync(options));
        Assert.Equal("db", options.Name);
        Assert.Equal(["data:/data"], options.Volumes);
        Assert.Equal(["8080:80"], options.PortMappings);
    }

    [Fact]
    public async Task ExhaustingVolumeCandidatesDoesNotChangeOptions()
    {
        var volumes = Enumerable.Range(2, 198).Select(i => new VolumeInfo { Name = $"data-{i}" }).ToArray();
        var resolver = new DeploymentConflictResolver(NetworkTestProxy.Create<IWslcService>((method, _) => method.Name switch
        {
            nameof(IWslcService.ListContainersAsync) => Task.FromResult<IReadOnlyList<ContainerInfo>>([Existing("db")]),
            nameof(IWslcService.ListVolumesAsync) => Task.FromResult<IReadOnlyList<VolumeInfo>>(volumes),
            _ => throw new InvalidOperationException(method.Name),
        }));
        var options = new RunContainerOptions { Image = "img", Name = "db", Volumes = { "data:/data" } };
        await Assert.ThrowsAsync<InvalidOperationException>(() => resolver.ResolveAsync(options));
        Assert.Equal("db", options.Name);
        Assert.Equal(["data:/data"], options.Volumes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ChangedOrUnavailableVolumeInventoryStopsTheApprovedRun(bool unavailable)
    {
        var reads = 0;
        var ran = false;
        var inventoryError = new InvalidOperationException("engine down");
        var resolver = new DeploymentConflictResolver(NetworkTestProxy.Create<IWslcService>((method, _) => method.Name switch
        {
            nameof(IWslcService.ListContainersAsync) => Task.FromResult<IReadOnlyList<ContainerInfo>>([Existing("db")]),
            nameof(IWslcService.ListVolumesAsync) => ++reads == 1
                ? Task.FromResult<IReadOnlyList<VolumeInfo>>([])
                : unavailable ? Task.FromException<IReadOnlyList<VolumeInfo>>(inventoryError)
                : Task.FromResult<IReadOnlyList<VolumeInfo>>([new() { Name = "data-2" }]),
            nameof(IWslcService.RunContainerAsync) => Run(),
            _ => throw new InvalidOperationException(method.Name),
        }));
        Task<CommandResult> Run() { ran = true; throw new InvalidOperationException("unexpected run"); }
        var options = new RunContainerOptions { Image = "img", Name = "db", Volumes = { "data:/data" } };
        var adjustment = await resolver.ResolveAsync(options);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => resolver.RunResolvedAsync(options, adjustment));
        Assert.Equal(UiText.Get("Deployment_StorageReviewRequired",
            "The deployment's named storage changed or could not be verified. Nothing was started. Review the deployment again."),
            error.Message);
        Assert.Same(unavailable ? inventoryError : null, error.InnerException);
        Assert.False(ran);
    }

    [Fact]
    public async Task CancelledVolumeRecheckDoesNotRunOrTurnCancellationIntoAReviewError()
    {
        using var cts = new CancellationTokenSource();
        var reads = 0;
        var resolver = new DeploymentConflictResolver(NetworkTestProxy.Create<IWslcService>((method, args) => method.Name switch
        {
            nameof(IWslcService.ListContainersAsync) => Task.FromResult<IReadOnlyList<ContainerInfo>>([Existing("db")]),
            nameof(IWslcService.ListVolumesAsync) => ++reads == 1
                ? Task.FromResult<IReadOnlyList<VolumeInfo>>([])
                : Task.FromCanceled<IReadOnlyList<VolumeInfo>>((CancellationToken)args[0]!),
            _ => throw new InvalidOperationException(method.Name),
        }));
        var options = new RunContainerOptions { Image = "img", Name = "db", Volumes = { "data:/data" } };
        var adjustment = await resolver.ResolveAsync(options);
        cts.Cancel();

        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => resolver.RunResolvedAsync(options, adjustment, cts.Token));
        Assert.Equal(cts.Token, error.CancellationToken);
    }

    /// <summary>A host path is the user's explicit decision about where data lives.</summary>
    [Theory]
    [InlineData("/srv/data:/data")]
    [InlineData("./local:/data")]
    [InlineData(@"C:\data:/data")]
    public async Task BindMountsAreNeverRewritten(string spec)
    {
        var options = new RunContainerOptions { Image = "img", Name = "sqlserver", Volumes = { spec } };

        await Resolver(Existing("sqlserver")).ResolveAsync(options);

        Assert.Equal([spec], options.Volumes);
    }

    /// <summary>Nothing clashed, so the deployment keeps the data it was meant to use.</summary>
    [Fact]
    public async Task VolumesAreLeftAloneWhenTheNameWasFree()
    {
        var options = new RunContainerOptions
        {
            Image = "img",
            Name = "sqlserver",
            Volumes = { "sqlserver-data:/var/opt/mssql" },
        };

        await Resolver().ResolveAsync(options);

        Assert.Equal(["sqlserver-data:/var/opt/mssql"], options.Volumes);
    }

    /// <summary>Without inventory we cannot safely determine what clashes.</summary>
    [Fact]
    public async Task UnreadableInventoryLeavesTheRequestUnchanged()
    {
        var resolver = new DeploymentConflictResolver(NetworkTestProxy.Create<IWslcService>((method, _) =>
            method.Name == nameof(IWslcService.ListContainersAsync)
                ? Task.FromException<IReadOnlyList<ContainerInfo>>(new InvalidOperationException("engine down"))
                : throw new InvalidOperationException($"Unexpected engine call: {method.Name}")));
        var options = new RunContainerOptions { Image = "img", Name = "sqlserver", PortMappings = { "1433:1433" } };

        await Assert.ThrowsAsync<InvalidOperationException>(() => resolver.ResolveAsync(options));
        Assert.Equal("sqlserver", options.Name);
    }

    /// <summary>The resolver only ever reads inventory: it must not stop or remove anything.</summary>
    [Fact]
    public async Task ResolvingNeverCallsALifecycleOrRemovalCommand()
    {
        // The proxy throws on any engine call other than listing, so reaching the end proves it.
        var options = new RunContainerOptions { Image = "img", Name = "sqlserver", PortMappings = { "1433:1433" } };

        await Resolver(Existing("sqlserver", 1433)).ResolveAsync(options);

        Assert.Equal("sqlserver-2", options.Name);
        Assert.Equal(["1434:1433"], options.PortMappings);
    }

    private static DeploymentConflictResolver ProjectResolver(
        IEnumerable<ContainerInfo>? containers = null, IEnumerable<string>? networks = null) =>
        new(NetworkTestProxy.Create<IWslcService>((method, _) => method.Name switch
        {
            nameof(IWslcService.ListContainersAsync) =>
                Task.FromResult<IReadOnlyList<ContainerInfo>>((containers ?? []).ToList()),
            nameof(IWslcService.ListNetworksAsync) =>
                Task.FromResult<IReadOnlyList<NetworkInfo>>((networks ?? []).Select(n => new NetworkInfo { Name = n }).ToList()),
            _ => throw new InvalidOperationException($"Unexpected engine call: {method.Name}"),
        }));

    private static ComposeProject OpenWebUiLikeProject() => new()
    {
        Name = "openwebui",
        Services =
        {
            new ComposeService
            {
                Name = "web",
                Options = new RunContainerOptions { Image = "img", PortMappings = { "8084:8080" } },
            },
        },
        Networks = { new ComposeNetwork { Name = "webui", ExplicitName = "openwebui-net" } },
    };

    [Fact]
    public async Task AFreshComposeProjectKeepsItsNameNetworkAndPorts()
    {
        var project = OpenWebUiLikeProject();

        var adjustment = await ProjectResolver().ResolveProjectAsync(project);

        Assert.False(adjustment.Adjusted);
        Assert.Equal("openwebui", project.Name);
        Assert.Equal("openwebui-net", project.Networks[0].ExplicitName);
        Assert.Equal(["8084:8080"], project.Services[0].Options.PortMappings);
    }

    /// <summary>A project is already deployed when containers carry its "{project}_" prefix.</summary>
    [Fact]
    public async Task ARepeatComposeLaunchBecomesItsOwnProject()
    {
        var project = OpenWebUiLikeProject();

        var adjustment = await ProjectResolver([Existing("openwebui_web", 8084)]).ResolveProjectAsync(project);

        Assert.Equal("openwebui-2", project.Name);
        Assert.Contains("already deployed", adjustment.Summary);
    }

    [Fact]
    public async Task ComposeNameAvoidsSavedProjectsEvenWhenTheTargetSessionIsEmpty()
    {
        var project = OpenWebUiLikeProject();

        await ProjectResolver().ResolveProjectAsync(project, reservedNames: ["openwebui", "openwebui-2"]);

        Assert.Equal("openwebui-3", project.Name);
    }

    [Fact]
    public async Task ComposeNameAvoidsCollidingRenamedNetworks()
    {
        var project = OpenWebUiLikeProject();

        await ProjectResolver([Existing("openwebui_web")], ["openwebui-net", "openwebui-net-2"])
            .ResolveProjectAsync(project);

        Assert.Equal("openwebui-3", project.Name);
        Assert.Equal("openwebui-net-3", project.Networks[0].ExplicitName);
    }

    /// <summary>
    /// Project namespacing deliberately preserves an explicitly named network, so without this the
    /// second deployment would attach to the first one's network instead of its own.
    /// </summary>
    [Fact]
    public async Task ARepeatComposeLaunchGetsItsOwnExplicitlyNamedNetwork()
    {
        var project = OpenWebUiLikeProject();

        await ProjectResolver([Existing("openwebui_web")], ["openwebui-net"]).ResolveProjectAsync(project);

        Assert.Equal("openwebui-net-2", project.Networks[0].ExplicitName);
    }

    [Fact]
    public async Task ARepeatComposeLaunchPublishesOnFreePorts()
    {
        var project = OpenWebUiLikeProject();

        await ProjectResolver([Existing("openwebui_web", 8084)]).ResolveProjectAsync(project);

        Assert.Equal(["8085:8080"], project.Services[0].Options.PortMappings);
    }

    /// <summary>An external network is the user's own; it must be joined, not cloned.</summary>
    [Fact]
    public async Task ExternalNetworksAreNeverRenamed()
    {
        var project = OpenWebUiLikeProject();
        project.Networks[0].External = true;

        await ProjectResolver([Existing("openwebui_web")], ["openwebui-net"]).ResolveProjectAsync(project);

        Assert.Equal("openwebui-net", project.Networks[0].ExplicitName);
    }

    [Fact]
    public async Task UnreadableInventoryLeavesTheComposeProjectUnchanged()
    {
        var resolver = new DeploymentConflictResolver(NetworkTestProxy.Create<IWslcService>((method, _) =>
            method.Name == nameof(IWslcService.ListContainersAsync)
                ? Task.FromException<IReadOnlyList<ContainerInfo>>(new InvalidOperationException("engine down"))
                : throw new InvalidOperationException($"Unexpected engine call: {method.Name}")));
        var project = OpenWebUiLikeProject();

        await Assert.ThrowsAsync<InvalidOperationException>(() => resolver.ResolveProjectAsync(project));
        Assert.Equal("openwebui", project.Name);
    }
}
