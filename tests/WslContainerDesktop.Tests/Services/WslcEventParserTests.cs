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

using WslContainerDesktop.Services;
using Xunit;

namespace WslContainerDesktop.Tests.Services;

/// <summary>
/// Exercises parsing for <c>wslc events</c> lines so labels and free-text details cannot corrupt core fields.
/// </summary>
public sealed class WslcEventParserTests
{
    private const string ExecActor = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    // Text shapes verified against WSL 3.1.0's FormatEvent and WSLC E2E event tests.
    // These are synthetic fixtures, not a capture of user workloads.
    [Theory]
    [InlineData("image delete sha256:abc (name=example:latest)", "image", "delete", "sha256:abc", "name", "example:latest")]
    [InlineData("image prune  (reclaimed=0)", "image", "prune", "", "reclaimed", "0")]
    [InlineData("volume mount data (container=abc123, driver=local)", "volume", "mount", "data", "driver", "local")]
    [InlineData("container exec_create: sh -c exit 7 " + ExecActor + " (execID=exec1, image=debian:latest, name=web)", "container", "exec_create", ExecActor, "execID", "exec1")]
    [InlineData("container exec_start: true  " + ExecActor + " (execID=exec1, image=debian:latest, name=web)", "container", "exec_start", ExecActor, "execID", "exec1")]
    [InlineData("container exec_start: sh -c echo 'a (b)' " + ExecActor + " (execID=exec1)", "container", "exec_start", ExecActor, "execID", "exec1")]
    [InlineData("container exec_die abc123 (execID=exec1, exitCode=7, image=debian:latest, name=web)", "container", "exec_die", "abc123", "exitCode", "7")]
    public void ParsesWsl31ResourceAndExecEvents(string payload, string type, string action, string actor,
        string key, string value)
    {
        Assert.True(WslcEventParser.TryParseLine($"2026-12-18T13:30:55.367919946Z {payload}", out var evt));

        Assert.Equal(type, evt.Type);
        Assert.Equal(action, evt.Action);
        Assert.Equal(actor, evt.ActorId);
        Assert.Equal(value, evt.Attributes[key]);
    }

    [Theory]
    [InlineData("123456789Z", 1234567, 89, 0)]
    [InlineData("12345678Z", 1234567, 80, 0)]
    [InlineData("1234567Z", 1234567, 0, 0)]
    [InlineData("000000001+05:30", 0, 1, 330)]
    [InlineData("999999999-04:00", 9999999, 99, -240)]
    public void NanosecondTimestampsPreservePrecisionWithoutRoundingIntoTheNextTick(
        string fractionAndOffset, long ticks, int remainder, int offsetMinutes)
    {
        Assert.True(WslcEventParser.TryParseLine(
            $"2026-12-18T13:30:55.{fractionAndOffset} image pull example:latest", out var evt));

        Assert.Equal(new DateTimeOffset(2026, 12, 18, 13, 30, 55,
            TimeSpan.FromMinutes(offsetMinutes)).AddTicks(ticks), evt.Timestamp);
        Assert.Equal(remainder, evt.NanosecondRemainder);
        Assert.Equal(TimeSpan.FromMinutes(offsetMinutes), evt.Timestamp.Offset);
    }

    [Fact]
    public void ActorlessPruneWithoutAttributesIsRetained()
    {
        Assert.True(WslcEventParser.TryParseLine("2026-12-18T13:30:55.123456789Z image prune ", out var evt));
        Assert.Equal("prune", evt.Action);
        Assert.Empty(evt.ActorId);
        Assert.Empty(evt.Attributes);
    }

    [Fact]
    public void ParsesRecordedContainerStopWithExitCode()
    {
        Assert.True(WslcEventParser.TryParseLine(
            "2026-09-30T10:12:30.1234567-04:00 container stop 1234567890abcdef (exitCode=137, image=busybox:latest, name=wslcd-test-events)",
            out var evt));

        Assert.Equal("container", evt.Type);
        Assert.Equal("stop", evt.Action);
        Assert.Equal("1234567890abcdef", evt.ActorId);
        Assert.Equal(137, evt.ExitCode);
        Assert.Equal("busybox:latest", evt.Image);
        Assert.Equal("wslcd-test-events", evt.DisplayName);
    }

    [Fact]
    public void ParsesRecordedNetworkLifecycleEvent()
    {
        Assert.True(WslcEventParser.TryParseLine(
            "2026-09-30T10:12:31.0000000-04:00 network connect abcdef123456 (container=wslcd-test-events, name=wslcd-test-net, type=bridge)",
            out var evt));

        Assert.Equal("network", evt.Type);
        Assert.Equal("connect", evt.Action);
        Assert.Equal("wslcd-test-net", evt.Network);
        Assert.Equal("wslcd-test-events", evt.ContainerId);
    }

    [Fact]
    public void AttributeValuesCanContainCommaEqualsAnglesAndParentheses()
    {
        Assert.True(WslcEventParser.TryParseLine(
            "2026-09-30T10:12:32.0000000-04:00 container create id123 (image=repo/app:1, label=a,b <c> (d=e), name=app,with,commas)",
            out var evt));

        Assert.Equal("repo/app:1", evt.Attributes["image"]);
        Assert.Equal("a,b <c> (d=e)", evt.Attributes["label"]);
        Assert.Equal("app,with,commas", evt.Attributes["name"]);
    }

    [Fact]
    public void LabelValueCannotOverrideAnEarlierSortedAttribute()
    {
        // Attributes arrive sorted by key; "name" inside the later label's value is not a boundary.
        Assert.True(WslcEventParser.TryParseLine(
            "2026-09-30T10:12:33.0000000-04:00 container start id123 (image=nginx, name=real, zlabel=x, name=evil, container=fake)",
            out var evt));

        Assert.Equal("real", evt.Attributes["name"]);
        Assert.Equal("x, name=evil, container=fake", evt.Attributes["zlabel"]);
        Assert.False(evt.Attributes.ContainsKey("container"));
    }

    [Fact]
    public void LabelSortedBeforeNameCannotSwallowRealAttributes()
    {
        Assert.True(WslcEventParser.TryParseLine(
            "2026-09-30T10:12:34.0000000-04:00 container stop id123 (com.x=y, name=evil, exitCode=137, image=busybox, name=real)",
            out var evt));

        Assert.Equal("real", evt.Attributes["name"]);
        Assert.Equal("137", evt.Attributes["exitCode"]);
        Assert.Equal("busybox", evt.Attributes["image"]);
        Assert.Equal("y, name=evil", evt.Attributes["com.x"]);
    }

    [Fact]
    public void RealEngineLineWithFreeTextLabelParses()
    {
        Assert.True(WslcEventParser.TryParseLine(
            "2026-09-30T10:18:26.000000000-04:00 container stop 5bdd1b4e0e78 (exitCode=0, image=nginx:alpine, maintainer=NGINX Docker Maintainers <docker-maint@nginx.com>, name=wslcd-evtest)",
            out var evt));

        Assert.Equal("wslcd-evtest", evt.Attributes["name"]);
        Assert.Equal("0", evt.Attributes["exitCode"]);
        Assert.Equal("NGINX Docker Maintainers <docker-maint@nginx.com>", evt.Attributes["maintainer"]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not an event")]
    [InlineData("2026-12-18T13:30:55.123456789Z container exec_start: echo incomplete")]
    [InlineData("2026-12-18T13:30:55.1234567\u0661\u0662Z image pull example")]
    [InlineData("2026-09-30T10:12:32.0000000-04:00 container create id123 (not-valid)")]
    public void UnparseableLinesAreSkipped(string line)
    {
        Assert.False(WslcEventParser.TryParseLine(line, out _));
    }

    [Fact]
    public void ParsesWsl302HealthStatusEventWithSpaceInAction()
    {
        Assert.True(WslcEventParser.TryParseLine(
            "2026-10-07T09:30:55.367919946-04:00 container health_status: unhealthy 5bdd1b4e0e78 (image=nginx:alpine, name=web)",
            out var evt));

        Assert.Equal("container", evt.Type);
        Assert.Equal("health_status: unhealthy", evt.Action);
        Assert.Equal("unhealthy", evt.HealthStatus);
        Assert.Equal("5bdd1b4e0e78", evt.ActorId);
        Assert.Equal("web", evt.DisplayName);
        Assert.Equal(new DateTimeOffset(2026, 10, 7, 9, 30, 55, 367, TimeSpan.FromHours(-4)),
            new DateTimeOffset(evt.Timestamp.Ticks / TimeSpan.TicksPerMillisecond * TimeSpan.TicksPerMillisecond, evt.Timestamp.Offset));
    }

    [Fact]
    public void NormalizesWhitespaceAfterStatusColon()
    {
        Assert.True(WslcEventParser.TryParseLine(
            "2026-10-07T13:30:55.367919946Z container health_status:   healthy abc123",
            out var evt));

        Assert.Equal("health_status: healthy", evt.Action);
        Assert.Equal("healthy", evt.HealthStatus);
        Assert.Equal("abc123", evt.ActorId);
        Assert.Equal(TimeSpan.Zero, evt.Timestamp.Offset);
    }

    [Theory]
    [InlineData("2026-09-30T10:12:30.1234567-04:00 container stop id1 (exitCode=137, name=a)", "stop", "id1")]
    [InlineData("2026-10-07T09:30:55.367919946-04:00 container die id1 (execDuration=19, exitCode=137, name=a)", "die", "id1")]
    [InlineData("2026-10-07T09:30:55.367919946-04:00 image pull nginx:latest", "pull", "nginx:latest")]
    public void SingleWordActionsFromBothVersionsAreUnchanged(string line, string action, string actor)
    {
        Assert.True(WslcEventParser.TryParseLine(line, out var evt));

        Assert.Equal(action, evt.Action);
        Assert.Equal(actor, evt.ActorId);
        Assert.Null(evt.HealthStatus);
    }
}
