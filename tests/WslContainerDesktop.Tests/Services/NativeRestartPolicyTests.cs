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
// along with this program.  If not, see <https://www.gnu.org/licenses/>.


using WslContainerDesktop.Models;
using WslContainerDesktop.Services;
using Xunit;

namespace WslContainerDesktop.Tests.Services;

/// <summary>Covers native versus app-owned restart selection and <c>--restart</c> argument construction.</summary>
public sealed class NativeRestartPolicyTests
{
    private static WslcCapabilities Engine(string? version, WslcCapabilitySupport support) =>
        new("wslc.exe", version, Enum.GetValues<WslcFeature>().ToDictionary(x => x,
            x => new WslcCapability(support, support == WslcCapabilitySupport.Supported ? null : "fixture diagnostic")));

    [Theory]
    [InlineData(RestartPolicyKind.No, null, null)]
    [InlineData(RestartPolicyKind.Always, null, "always")]
    [InlineData(RestartPolicyKind.UnlessStopped, null, "unless-stopped")]
    [InlineData(RestartPolicyKind.OnFailure, null, "on-failure")]
    [InlineData(RestartPolicyKind.OnFailure, 5, "on-failure:5")]
    public void Format_MapsComposePoliciesAndRetryBudget(RestartPolicyKind policy, int? retries, string? expected) =>
        Assert.Equal(expected, NativeRestartPolicy.Format(policy, retries));

    [Theory]
    [InlineData(WslcCapabilitySupport.Unsupported)]
    [InlineData(WslcCapabilitySupport.Unknown)]
    public void FlagNotProvenByHelp_KeepsAppOwnership_EvenOnNewVersion(WslcCapabilitySupport support)
    {
        var selection = NativeRestartPolicy.Select(RestartPolicyKind.Always, null, Engine("3.1.0.0", support), true, false);
        Assert.False(selection.Native);
        Assert.Null(selection.Argument);
        Assert.Contains("app-owned", selection.Diagnostic);
    }

    [Fact]
    public void Always_IsNativeWhenFlagAdvertised_ButExtendedPoliciesNeedNewerEngine()
    {
        var older = Engine("3.0.5.0", WslcCapabilitySupport.Supported);
        Assert.Equal("always", NativeRestartPolicy.Select(RestartPolicyKind.Always, null, older, false, false).Argument);
        Assert.False(NativeRestartPolicy.Select(RestartPolicyKind.UnlessStopped, null, older, false, false).Native);
        Assert.False(NativeRestartPolicy.Select(RestartPolicyKind.OnFailure, 3, older, false, false).Native);
        Assert.False(NativeRestartPolicy.Select(RestartPolicyKind.UnlessStopped, null, Engine(null, WslcCapabilitySupport.Supported), false, false).Native);
    }

    [Fact]
    public void ExtendedPolicies_AreNativeOnThreeOneWithExactRetryBudget()
    {
        var engine = Engine("3.1.0.0", WslcCapabilitySupport.Supported);
        Assert.Equal("unless-stopped", NativeRestartPolicy.Select(RestartPolicyKind.UnlessStopped, null, engine, true, false).Argument);
        Assert.Equal("on-failure:7", NativeRestartPolicy.Select(RestartPolicyKind.OnFailure, 7, engine, true, false).Argument);
    }

    [Fact]
    public void AppAutoHeal_AndNoPolicy_NeverSelectNative()
    {
        var engine = Engine("3.1.0.0", WslcCapabilitySupport.Supported);
        Assert.False(NativeRestartPolicy.Select(RestartPolicyKind.Always, null, engine, true, true).Native);
        var none = NativeRestartPolicy.Select(RestartPolicyKind.No, null, engine, true, false);
        Assert.False(none.Native);
        Assert.Null(none.Diagnostic);
    }

    [Theory]
    [InlineData("always")]
    [InlineData("on-failure:3")]
    public void RunOptions_EmitRestartFlag(string policy)
    {
        var args = new RunContainerOptions { Image = "alpine", RestartPolicy = policy }.ToArguments();
        var index = args.IndexOf("--restart");
        Assert.Equal(policy, args[index + 1]);
        Assert.Contains("--restart", new RunContainerOptions { Image = "alpine", RestartPolicy = policy }.ToCreateArguments());
    }

    [Fact]
    public void RunOptions_DefaultOmitsRestartFlag() =>
        Assert.DoesNotContain("--restart", new RunContainerOptions { Image = "alpine" }.ToArguments());

    [Fact]
    public void RunOptions_RejectRestartWithRemoveOnExitAndInvalidValues()
    {
        Assert.Throws<ArgumentException>(() =>
            new RunContainerOptions { Image = "alpine", RemoveOnExit = true, RestartPolicy = "always" }.ToArguments());
        Assert.Throws<ArgumentException>(() =>
            new RunContainerOptions { Image = "alpine", RestartPolicy = "on-failure:0" }.ToArguments());
        Assert.Throws<ArgumentException>(() =>
            new RunContainerOptions { Image = "alpine", RestartPolicy = "always; rm" }.ToArguments());
        Assert.Contains("--rm", new RunContainerOptions { Image = "alpine", RemoveOnExit = true, RestartPolicy = "no" }.ToArguments());
    }

    [Theory]
    [InlineData("on-failure:4", RestartPolicyKind.OnFailure, 4)]
    [InlineData("on-failure", RestartPolicyKind.OnFailure, null)]
    [InlineData("always", RestartPolicyKind.Always, null)]
    public void Importer_KeepsOnFailureRetryBudget(string restart, RestartPolicyKind kind, int? retries)
    {
        var project = ComposeImporter.ParseProject($"services:\n  web:\n    image: image\n    restart: {restart}");
        var service = Assert.Single(project.Services);
        Assert.Equal(kind, service.Restart);
        Assert.Equal(retries, service.RestartMaxRetries);
    }
}
