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

using System.Text.Json;
using WslContainerDesktop.Models;
using WslContainerDesktop.Services;
using Xunit;

namespace WslContainerDesktop.Tests.Models;

public sealed class NativeRestartPolicyTests
{
    [Theory]
    [InlineData("HTTP_PROXY", "http://127.0.0.1:8080")]
    [InlineData("HTTPS_PROXY", "https://proxy.example")]
    [InlineData("NO_PROXY", "")]
    [InlineData("http_proxy", "http://localhost:3128")]
    [InlineData("https_proxy", "https://localhost:3129")]
    [InlineData("no_proxy", "")]
    public void ExplicitProxyEnvironmentSurvivesRunAndCreateArguments(string name, string value)
    {
        var variable = string.IsNullOrEmpty(value) ? name + "=" : name + "=" + value;
        var options = new RunContainerOptions
        {
            Image = "fixture",
            EnvironmentVariables = [variable],
        };

        foreach (var args in new[] { options.ToArguments(), options.ToCreateArguments() })
        {
            var envIndex = args.IndexOf("-e");
            Assert.True(envIndex >= 0);
            Assert.Equal(variable, args[envIndex + 1]);
        }
    }

    [Theory]
    [InlineData("no")]
    [InlineData("always")]
    [InlineData("unless-stopped")]
    [InlineData("on-failure")]
    [InlineData("on-failure:0")]
    [InlineData("on-failure:57")]
    public void NativePolicySurvivesImportCloneAndPersistenceWithoutChangingRetryBudget(string policy)
    {
        var project = ComposeImporter.ParseProject($"services: {{web: {{image: fixture, restart: '{policy}'}}}}");
        var options = Assert.Single(project.Services).Options.Clone();
        options = JsonSerializer.Deserialize<RunContainerOptions>(JsonSerializer.Serialize(options))!;

        Assert.Equal(policy, options.RestartPolicy);
        foreach (var args in new[] { options.ToArguments(), options.ToCreateArguments() })
        {
            var index = args.IndexOf("--restart");
            Assert.True(index > 0);
            Assert.Equal(policy, args[index + 1]);
            Assert.True(index < args.IndexOf("fixture"));
        }
        Assert.Equal(policy, DockerRunParser.Parse($"docker run --restart={policy} fixture").Options!.RestartPolicy);
    }

    [Theory]
    [InlineData("on-failure:-1")]
    [InlineData("on-failure:")]
    [InlineData("on-failure:1.5")]
    [InlineData("on-failure:2147483648")]
    [InlineData("on-failure-extra")]
    [InlineData("unknown")]
    public void InvalidNativePoliciesAreRejectedBeforeExecution(string policy)
    {
        var options = new RunContainerOptions { Image = "fixture", RestartPolicy = policy };
        Assert.Throws<ArgumentException>(() => options.ToArguments());
        Assert.Throws<ArgumentException>(() => options.ToCreateArguments());
        Assert.Throws<ComposeConfigurationException>(() =>
            ComposeImporter.ParseProject($"services: {{web: {{image: fixture, restart: '{policy}'}}}}"));
        Assert.NotEmpty(DockerRunParser.Parse($"docker run --restart={policy} fixture").Warnings);
    }

    [Theory]
    [InlineData("always")]
    [InlineData("unless-stopped")]
    [InlineData("on-failure:2")]
    public void RemoveOnExitConflictsWithNativeRestarts(string policy)
    {
        var options = new RunContainerOptions { Image = "fixture", RemoveOnExit = true, RestartPolicy = policy };
        Assert.Throws<ArgumentException>(() => options.ToArguments());
        Assert.Throws<ArgumentException>(() => options.ToCreateArguments());
        options.RestartPolicy = "no";
        Assert.Contains("--rm", options.ToArguments());
    }

    [Fact]
    public void LegacyProjectRetainsAppOwnershipAndFingerprintUntilExplicitReimport()
    {
        var project = JsonSerializer.Deserialize<ComposeProject>(
            """{"Name":"demo","Services":[{"Name":"web","Restart":2,"Options":{"Image":"fixture"}}]}""")!;
        var service = Assert.Single(project.Services);
        Assert.Null(service.Options.RestartPolicy);
        Assert.DoesNotContain("--restart", service.Options.ToArguments());
        var fingerprint = ComposeReconciliationPlanner.Fingerprint(project, service);
        var clone = ComposeReconciliationPlanner.CloneService(service);
        Assert.Equal(fingerprint, ComposeReconciliationPlanner.Fingerprint(project, clone));
        clone.Options.RestartPolicy = "always";
        Assert.NotEqual(fingerprint, ComposeReconciliationPlanner.Fingerprint(project, clone));
        clone.Options.RestartPolicy = "on-failure:4";
        var changed = ComposeReconciliationPlanner.Fingerprint(project, clone);
        clone.Options.RestartPolicy = "on-failure:5";
        Assert.NotEqual(changed, ComposeReconciliationPlanner.Fingerprint(project, clone));
    }
}
