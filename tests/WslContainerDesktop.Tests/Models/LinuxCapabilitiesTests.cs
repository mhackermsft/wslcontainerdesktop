// WSL Container Desktop - a WinUI 3 manager for WSL containers.
// Copyright (C) 2026 Michael Hacker
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; but without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program. If not, see <https://www.gnu.org/licenses/>.

using WslContainerDesktop.Models;
using WslContainerDesktop.Services;
using Xunit;

namespace WslContainerDesktop.Tests.Models;

public sealed class LinuxCapabilitiesTests
{
    [Fact]
    public void RepeatableCapabilityArgumentsSurviveRunCreateCloneAndSerialization()
    {
        var options = new RunContainerOptions
        {
            Image = "fixture",
            AddedCapabilities = ["NET_ADMIN", "SYS_TIME"],
            DroppedCapabilities = ["MKNOD", "NET_RAW"],
        };

        foreach (var arguments in new[] { options.ToArguments(), options.ToCreateArguments() })
        {
            Assert.Equal(["NET_ADMIN", "SYS_TIME"],
                arguments.Where((_, index) => index > 0 && arguments[index - 1] == "--cap-add").ToArray());
            Assert.Equal(["MKNOD", "NET_RAW"],
                arguments.Where((_, index) => index > 0 && arguments[index - 1] == "--cap-drop").ToArray());
        }

        var clone = options.Clone();
        Assert.Equal(["NET_ADMIN", "SYS_TIME"], clone.AddedCapabilities);
        Assert.Equal(["MKNOD", "NET_RAW"], clone.DroppedCapabilities);
    }

    [Theory]
    [InlineData(" NET_ADMIN")]
    [InlineData("NET_ADMIN extra")]
    [InlineData("--privileged")]
    public void InvalidCapabilityIsRejected(string capability)
    {
        var options = new RunContainerOptions { Image = "fixture", AddedCapabilities = [capability] };
        Assert.Throws<ArgumentException>(() => options.ToArguments());
        Assert.Throws<ArgumentException>(() => options.ToCreateArguments());
    }

    [Fact]
    public void ComposeAndDockerImportsPreserveCapabilities()
    {
        var compose = ComposeImporter.ParseProject("""
            services:
              web:
                image: fixture
                cap_add: [NET_ADMIN, SYS_TIME]
                cap_drop: [MKNOD, NET_RAW]
            """);
        var options = Assert.Single(compose.Services).Options;
        Assert.Equal(["NET_ADMIN", "SYS_TIME"], options.AddedCapabilities);
        Assert.Equal(["MKNOD", "NET_RAW"], options.DroppedCapabilities);

        var parsed = DockerRunParser.Parse(
            "docker run --cap-add=NET_ADMIN --cap-drop MKNOD fixture");
        var docker = Assert.IsType<RunContainerOptions>(parsed.Options);
        Assert.Equal(["NET_ADMIN"], docker.AddedCapabilities);
        Assert.Equal(["MKNOD"], docker.DroppedCapabilities);
        Assert.Contains(parsed.Warnings, warning => warning.Contains("--cap-add", StringComparison.Ordinal));
        Assert.Contains(parsed.Warnings, warning => warning.Contains("--cap-drop", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DevContainerRunArgsAndRootCapabilitiesMerge()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "dev-cap-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(root, ".devcontainer"));
            File.WriteAllText(Path.Combine(root, ".devcontainer", "devcontainer.json"), """
                {
                  "name": "fixture",
                  "image": "fixture:latest",
                  "capAdd": ["SYS_ADMIN", "NET_ADMIN"],
                  "capDrop": ["NET_RAW"],
                  "runArgs": ["--cap-add=SYS_PTRACE", "--cap-drop", "MKNOD", "--cap-add", "NET_ADMIN"]
                }
                """);
            var importer = new DevContainerImporter(Microsoft.Extensions.Logging.Abstractions.NullLogger<DevContainerImporter>.Instance);
            var result = await importer.ImportAsync(root);
            Assert.True(result.Success, result.ErrorMessage);
            var options = Assert.IsType<RunContainerOptions>(result.Options);
            Assert.Equal(["SYS_PTRACE", "NET_ADMIN", "SYS_ADMIN"], options.AddedCapabilities);
            Assert.Equal(["MKNOD", "NET_RAW"], options.DroppedCapabilities);
            Assert.Contains(result.Warnings, warning => warning.Contains("capAdd", StringComparison.Ordinal));
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }
    }

    [Fact]
    public void InspectedCapabilitiesRoundTrip()
    {
        const string json = """
            {"Image":"fixture","HostConfig":{"RestartPolicy":{"Name":"no"},"CapAdd":["NET_ADMIN"],"CapDrop":["MKNOD"]},"Mounts":[]}
            """;
        var options = Assert.IsType<RunContainerOptions>(
            ContainerConfigImporter.FromInspect(json, out var warnings));
        Assert.Equal(["NET_ADMIN"], options.AddedCapabilities);
        Assert.Equal(["MKNOD"], options.DroppedCapabilities);
        Assert.Empty(warnings);
        Assert.Equal(["NET_ADMIN"], options.AddedCapabilities);
    }
}
