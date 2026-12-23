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

namespace WslContainerDesktop.Tests.Services;

public sealed class ProxyEnvironmentAssemblyTests
{
    [Theory]
    [InlineData("HTTP_PROXY", "http://proxy.invalid:8080")]
    [InlineData("HTTPS_PROXY", "https://proxy.invalid:8443")]
    [InlineData("NO_PROXY", "")]
    [InlineData("http_proxy", "http://proxy.invalid:3128")]
    [InlineData("https_proxy", "https://proxy.invalid:3129")]
    [InlineData("no_proxy", "")]
    [InlineData("ALL_PROXY", "socks5://proxy.invalid:1080")]
    [InlineData("all_proxy", "socks5://proxy.invalid:1080")]
    public void ExplicitProxyEnvironmentSurvivesRunAndCreateArguments(string name, string value)
    {
        var variable = name + "=" + value;
        var options = new RunContainerOptions
        {
            Image = "fixture",
            EnvironmentVariables = [variable],
        };

        foreach (var arguments in new[] { options.ToArguments(), options.ToCreateArguments() })
        {
            var index = arguments.IndexOf("-e");
            Assert.True(index >= 0);
            Assert.Equal(variable, arguments[index + 1]);
        }
    }

    [Fact]
    public void ComposeProxyEnvironmentAndEmptyOverrideSurviveImport()
    {
        var project = ComposeImporter.ParseProject(
            """
            services:
              web:
                image: nginx
                environment:
                  HTTP_PROXY: http://proxy.invalid:8080
                  HTTPS_PROXY: https://proxy.invalid:8443
                  NO_PROXY: ""
            """);

        var environment = Assert.Single(project.Services).Options.EnvironmentVariables;
        Assert.Contains("HTTP_PROXY=http://proxy.invalid:8080", environment);
        Assert.Contains("HTTPS_PROXY=https://proxy.invalid:8443", environment);
        Assert.Contains("NO_PROXY=", environment);
    }

    [Theory]
    [InlineData("docker run -e HTTP_PROXY=http://proxy.invalid:8080 fixture", "HTTP_PROXY=http://proxy.invalid:8080")]
    [InlineData("docker run -e HTTPS_PROXY=https://proxy.invalid:8443 fixture", "HTTPS_PROXY=https://proxy.invalid:8443")]
    [InlineData("docker run -e NO_PROXY= fixture", "NO_PROXY=")]
    [InlineData("docker run --env HTTP_PROXY=http://proxy.invalid:8080 fixture", "HTTP_PROXY=http://proxy.invalid:8080")]
    public void DockerRunProxyEnvironmentSurvivesImport(string command, string expected)
    {
        var result = DockerRunParser.Parse(command);
        Assert.NotNull(result.Options);
        Assert.Equal([expected], result.Options.EnvironmentVariables);
    }
}
