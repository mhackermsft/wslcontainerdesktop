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

using System.Globalization;
using WslContainerDesktop.Models;
using WslContainerDesktop.Services;
using Xunit;

namespace WslContainerDesktop.Tests.Models;

public sealed class CpuLimitTests
{
    [Theory]
    [InlineData("0")]
    [InlineData("-0.5")]
    [InlineData("-1")]
    [InlineData("NaN")]
    [InlineData("nan")]
    [InlineData("nan(payload)")]
    [InlineData("Infinity")]
    [InlineData("inf")]
    [InlineData("0.0000000001")]
    [InlineData("9223372036.854776")]
    [InlineData("99999999999")]
    [InlineData("+1")]
    [InlineData("1e3")]
    [InlineData("0,5")]
    [InlineData("1.2.3")]
    [InlineData("1.5x")]
    public void InvalidLimitsAreRejectedForRunCreateAndBothComposeForms(string value)
    {
        var options = new RunContainerOptions { Image = "fixture", CpuLimit = value };
        var error = Assert.Throws<ArgumentException>(() => options.ToArguments());
        Assert.Contains(value, error.Message);
        Assert.Contains("0.000000001", error.Message);
        Assert.Throws<ArgumentException>(() => options.ToCreateArguments());
        foreach (var field in new[] { $"cpus: '{value}'", $"deploy: {{resources: {{limits: {{cpus: '{value}'}}}}}}" })
        {
            var composeError = Assert.Throws<ComposeConfigurationException>(() =>
                ComposeImporter.ParseProject($"services: {{web: {{image: fixture, {field}}}}}"));
            Assert.Contains("web", composeError.Message);
            Assert.Contains(error.Message, composeError.Message);
        }
    }

    [Theory]
    [InlineData("0.5")]
    [InlineData("1.5")]
    [InlineData(".5")]
    [InlineData("1.")]
    [InlineData("0.000000001")]
    [InlineData("0.0000000019")]
    [InlineData("1.123456789123")]
    [InlineData("9223372036")]
    [InlineData("9223372036.854774")]
    [InlineData("9223372036.854775")]
    [InlineData("  0001.5000  ")]
    public void ValidLimitsKeepTheirExactTrimmedTextRegardlessOfCulture(string value)
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            var direct = new RunContainerOptions { Image = "fixture", CpuLimit = value };
            foreach (var options in new[]
            {
                direct,
                ComposeImporter.ParseProject($"services: {{web: {{image: fixture, cpus: '{value}'}}}}").Services[0].Options,
                ComposeImporter.ParseProject($"services: {{web: {{image: fixture, deploy: {{resources: {{limits: {{cpus: '{value}'}}}}}}}}}}").Services[0].Options,
            })
            {
                foreach (var args in new[] { options.ToArguments(), options.ToCreateArguments() })
                    Assert.Equal(value.Trim(), args[args.IndexOf("--cpus") + 1]);
            }
            Assert.Equal(value, direct.CpuLimit);
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t ")]
    public void MissingLimitKeepsEngineDefault(string? value)
    {
        var options = new RunContainerOptions { Image = "fixture", CpuLimit = value };
        Assert.DoesNotContain("--cpus", options.ToArguments());
        Assert.DoesNotContain("--cpus", options.ToCreateArguments());
    }

    [Fact]
    public void SavedComposeLimitsAreBlockedDuringPlanningWithoutReimport()
    {
        var project = System.Text.Json.JsonSerializer.Deserialize<ComposeProject>(
            """{"Name":"demo","Services":[{"Name":"web","Options":{"Image":"fixture","CpuLimit":"NaN"}}]}""")!;

        var plan = ComposeReconciliationPlanner.Plan(project, new(), [],
            new Dictionary<string, ContainerNetworkState>());

        Assert.False(plan.CanApply);
        var entry = Assert.Single(plan.Services);
        Assert.Equal(ComposeServiceAction.Blocked, entry.Action);
        Assert.Contains("NaN", entry.Reason);
        Assert.Contains("0.000000001", entry.Reason);
    }
}
