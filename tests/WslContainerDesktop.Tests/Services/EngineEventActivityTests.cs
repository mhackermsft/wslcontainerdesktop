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
using System.Collections.ObjectModel;
using Xunit;

namespace WslContainerDesktop.Tests.Services;

/// <summary>Verifies Activity classification and replay independently of the wire format.</summary>
public sealed class EngineEventActivityTests
{
    private static EngineEvent Event(string type, string action, string id, Dictionary<string, string>? attrs = null,
        long time = WslcEventParserTests.EventTime)
    {
        Assert.True(WslcEventParser.TryParseLine(WslcEventParserTests.EventLine(type, action, id, attrs, time), out var evt));
        return evt;
    }

    private static EngineEvent Container(string action, string id = "id1", int? exitCode = null, long offset = 0)
    {
        var attrs = new Dictionary<string, string> { ["name"] = "a" };
        if (exitCode is { } code)
            attrs["exitCode"] = code.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return Event("container", action, id, attrs, WslcEventParserTests.EventTime + offset);
    }

    [Theory]
    [InlineData("image", "pull", ActivityCategory.Image, ActivityKind.ImagePulled)]
    [InlineData("image", "build", ActivityCategory.Image, ActivityKind.ImageBuilt)]
    [InlineData("image", "delete", ActivityCategory.Image, ActivityKind.UnrecognizedEvent)]
    [InlineData("image", "tag", ActivityCategory.Image, ActivityKind.UnrecognizedEvent)]
    [InlineData("image", "untag", ActivityCategory.Image, ActivityKind.UnrecognizedEvent)]
    [InlineData("image", "prune", ActivityCategory.Image, ActivityKind.UnrecognizedEvent)]
    [InlineData("volume", "create", ActivityCategory.Event, ActivityKind.UnrecognizedEvent)]
    [InlineData("volume", "mount", ActivityCategory.Event, ActivityKind.UnrecognizedEvent)]
    [InlineData("volume", "unmount", ActivityCategory.Event, ActivityKind.UnrecognizedEvent)]
    [InlineData("volume", "destroy", ActivityCategory.Event, ActivityKind.UnrecognizedEvent)]
    [InlineData("container", "exec_start", ActivityCategory.Container, ActivityKind.UnrecognizedEvent)]
    [InlineData("container", "exec_die", ActivityCategory.Container, ActivityKind.UnrecognizedEvent)]
    [InlineData("container", "pause", ActivityCategory.Container, ActivityKind.UnrecognizedEvent)]
    [InlineData("future", "action", ActivityCategory.Event, ActivityKind.UnrecognizedEvent)]
    public void ResourceActionsNeverInventPullOrEngineUpSuccess(string type, string action, ActivityCategory category, ActivityKind kind)
    {
        var evt = Event(type, action, action == "prune" ? "" : "actor",
            action == "exec_die" ? new() { ["exitCode"] = "7" } : null);
        var entry = EngineEventActivity.ToActivityEvent(evt);

        Assert.Equal(category, entry.Category);
        Assert.Equal(kind, entry.Kind);
        Assert.Equal(evt.Type, entry.SourceType);
        Assert.Equal(evt.Action, entry.SourceAction);
        Assert.Equal(evt.Attributes, entry.Attributes);
        Assert.Equal(evt.ExitCode is > 0, entry.IsError);
        if (kind == ActivityKind.UnrecognizedEvent)
            Assert.Equal("\uE9D9", entry.Glyph);
    }

    [Fact]
    public void ExecCommandIsNotDisplayedOrPersistedAndExecIdsDistinguishEvents()
    {
        const string marker = "private-command-argument";
        var first = Event("container", $"exec_start: {marker}", "id1", new() { ["execID"] = "exec1", ["name"] = "a" });
        var second = Event("container", $"exec_start: {marker}", "id1", new() { ["execID"] = "exec2", ["name"] = "a" });
        var entries = new ObservableCollection<ActivityEvent>();

        Assert.True(ActivityEventBatch.Apply(entries, [first, second, first], 500));
        Assert.Equal(2, entries.Count);
        Assert.All(entries, entry => Assert.Equal("container exec_start: a", entry.DisplayTitle));
        Assert.DoesNotContain(marker, System.Text.Json.JsonSerializer.Serialize(entries), StringComparison.Ordinal);
    }

    [Fact]
    public void EventIdentityDoesNotConfuseAttributeContentsWithAttributeBoundaries()
    {
        var one = Event("volume", "create", "data", new() { ["label"] = "value\u001fname=example" });
        var two = Event("volume", "create", "data", new() { ["label"] = "value", ["name"] = "example" });
        var reordered = Event("volume", "create", "data", new() { ["name"] = "example", ["label"] = "value" });
        Assert.NotEqual(one.StableKey, two.StableKey);
        Assert.Equal(two.StableKey, reordered.StableKey);
    }

    [Theory]
    [InlineData(1797600655123456749, 17976006551234567)]
    [InlineData(1797600655123456750, 17976006551234568)]
    [InlineData(1797600655123456850, 17976006551234568)]
    [InlineData(1797600655999999950, 17976006560000000)]
    public void ReplayReplacesRoundedLegacyRowsWithoutCollapsingDistinctEvents(long nanos, long legacyTicks)
    {
        var evt = Event("image", "delete", "example", time: nanos);
        var next = Event("image", "delete", "example", time: nanos + 1);
        var owner = AutomationSessionOwner.Capture("engine", new("alpha"));
        evt.SessionOwner = next.SessionOwner = owner;
        var otherSession = new ActivityEvent
        {
            SourceEventKey = "legacy-key", Timestamp = DateTimeOffset.UnixEpoch.AddTicks(legacyTicks),
            SourceType = "image", SourceAction = "delete", ActorId = "example",
            SessionOwner = owner with { SessionName = "Alpha" },
        };
        var entries = new ObservableCollection<ActivityEvent>
        {
            otherSession,
            new()
            {
                SourceEventKey = "legacy-key", Timestamp = otherSession.Timestamp.ToOffset(TimeSpan.FromHours(-4)),
                SourceType = "image", SourceAction = "delete", ActorId = "example", SessionOwner = owner,
                Category = ActivityCategory.Image, Kind = ActivityKind.ImagePulled,
            },
        };

        Assert.True(ActivityEventBatch.Apply(entries, [evt, next], 500));
        Assert.False(ActivityEventBatch.Apply(entries, [next, evt], 500));
        Assert.Contains(otherSession, entries);
        var upgraded = entries.Where(entry => entry.SessionOwner == owner).ToArray();
        Assert.Equal([next.StableKey, evt.StableKey], upgraded.Select(entry => entry.SourceEventKey));
        Assert.All(upgraded, entry => Assert.Equal(ActivityKind.UnrecognizedEvent, entry.Kind));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NanosecondEventsStayDistinctOrderedAndDeduplicatedAcrossPersistence(bool reversed)
    {
        var earlier = Event("image", "tag", "sha256:abc", time: WslcEventParserTests.EventTime - 88);
        var later = Event("image", "tag", "sha256:abc", time: WslcEventParserTests.EventTime - 87);
        var entries = new ObservableCollection<ActivityEvent>();
        Assert.Equal(earlier.Timestamp, later.Timestamp);
        Assert.NotEqual(earlier.StableKey, later.StableKey);

        Assert.True(ActivityEventBatch.Apply(entries, reversed ? [later, earlier] : [earlier, later], 500));
        entries = System.Text.Json.JsonSerializer.Deserialize<ObservableCollection<ActivityEvent>>(
            System.Text.Json.JsonSerializer.Serialize(entries))!;

        Assert.Equal([2, 1], entries.Select(e => e.NanosecondRemainder));
        Assert.False(ActivityEventBatch.Apply(entries, [earlier, later], 500));
        Assert.Equal(2, entries.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DieStopReplayRemainsSessionScopedInEitherArrivalOrder(bool reversed)
    {
        var owner = AutomationSessionOwner.Capture("engine", new("alpha"));
        var stop = Container("stop");
        var die = Container("die", exitCode: 137);
        var otherSessionStop = Container("stop");
        stop.SessionOwner = die.SessionOwner = owner;
        otherSessionStop.SessionOwner = owner with { SessionName = "Alpha" };
        var entries = new ObservableCollection<ActivityEvent>();

        Assert.True(ActivityEventBatch.Apply(entries,
            reversed ? [die, otherSessionStop, stop] : [stop, otherSessionStop, die], 500));
        Assert.False(ActivityEventBatch.Apply(entries, [stop, die, otherSessionStop], 500));
        Assert.Equal(2, entries.Count);
        Assert.Equal("die", Assert.Single(entries, e => e.SessionOwner == owner).SourceAction);
        Assert.Equal("stop", Assert.Single(entries, e => e.SessionOwner != owner).SourceAction);
    }

    [Theory]
    [InlineData("unhealthy", true)]
    [InlineData("healthy", false)]
    [InlineData("starting", false)]
    public void HealthEventMapsToContainerHealth(string state, bool isError)
    {
        var entry = EngineEventActivity.ToActivityEvent(
            Event("container", $"health_status: {state}", "abc123", new() { ["name"] = "web" }));

        Assert.Equal(ActivityCategory.Container, entry.Category);
        Assert.Equal(ActivityKind.ContainerHealth, entry.Kind);
        Assert.Equal($"web is {state}", entry.Title);
        Assert.Equal(isError, entry.IsError);
        Assert.Equal("abc123", entry.ContainerId);
    }

    [Fact]
    public void Wsl301StopWithExitCodeStillMapsToStoppedError()
    {
        var entry = EngineEventActivity.ToActivityEvent(Container("stop", exitCode: 137));

        Assert.Equal(ActivityKind.ContainerStopped, entry.Kind);
        Assert.True(entry.IsError);
        Assert.Equal("container stop: a", entry.Title);
    }

    [Fact]
    public void Wsl302BareStopAfterDieIsRedundant()
    {
        var die = EngineEventActivity.ToActivityEvent(Container("die", exitCode: 137));
        var stop = Container("stop");

        Assert.True(EngineEventActivity.IsRedundantStop(stop, [die]));
    }

    [Fact]
    public void Wsl302DieReplacesEarlierBareStop()
    {
        var stop = EngineEventActivity.ToActivityEvent(Container("stop"));
        var die = Container("die", exitCode: 137);

        Assert.Same(stop, EngineEventActivity.FindSupersededStop(die, [stop]));
    }

    [Fact]
    public void Wsl301StopWithExitCodeIsNeverRedundantOrSuperseded()
    {
        var die = EngineEventActivity.ToActivityEvent(Container("die", exitCode: 137));
        var stopWithCode = Container("stop", exitCode: 137);

        Assert.False(EngineEventActivity.IsRedundantStop(stopWithCode, [die]));
        Assert.Null(EngineEventActivity.FindSupersededStop(
            Container("die", exitCode: 137),
            [EngineEventActivity.ToActivityEvent(stopWithCode)]));
    }

    [Fact]
    public void BareStopIsKeptWithoutMatchingDie()
    {
        var otherContainer = EngineEventActivity.ToActivityEvent(Container("die", "id2", 0));
        var muchEarlier = EngineEventActivity.ToActivityEvent(Container("die", exitCode: 0, offset: -3_000_000_000));
        var stop = Container("stop");

        Assert.False(EngineEventActivity.IsRedundantStop(stop, []));
        Assert.False(EngineEventActivity.IsRedundantStop(stop, [otherContainer, muchEarlier]));
    }

    [Fact]
    public void SelfExitDieMapsToStoppedWithExitCode()
    {
        var entry = EngineEventActivity.ToActivityEvent(Container("die", exitCode: 3));

        Assert.Equal(ActivityKind.ContainerStopped, entry.Kind);
        Assert.True(entry.IsError);
    }

    [Fact]
    public void EventOwnershipSurvivesPersistenceAndDeduplicationIsSessionScoped()
    {
        var owner = new AutomationSessionOwner { ExecutablePath = @"C:\wslc.exe", SessionName = "first" };
        var entry = EngineEventActivity.ToActivityEvent(Container("die", exitCode: 1), owner);
        var stored = System.Text.Json.JsonSerializer.Deserialize<ActivityEvent>(
            System.Text.Json.JsonSerializer.Serialize(entry))!;

        Assert.Equal(owner, stored.SessionOwner);
        Assert.True(EngineEventActivity.HasSameOwner(stored, owner with { ExecutablePath = @"c:\WSLC.exe" }));
        Assert.False(EngineEventActivity.HasSameOwner(stored, owner with { SessionName = "FIRST" }));
        Assert.False(EngineEventActivity.HasSameOwner(stored, owner with { ExecutablePath = @"C:\other.exe" }));
        Assert.False(EngineEventActivity.HasSameOwner(stored, null));
        Assert.True(EngineEventActivity.HasSameOwner(new ActivityEvent(), null));
    }

    [Fact]
    public void PersistedRowWithNullAttributesKeepsItsTitleAndDoesNotSuppressReplay()
    {
        var stored = System.Text.Json.JsonSerializer.Deserialize<ActivityEvent>(
            """
            {"SourceEventKey":"legacy-key","SourceType":"image","SourceAction":"delete","ActorId":"example",
             "Title":"Saved image event","Timestamp":"1970-01-01T00:00:00Z","Attributes":null}
            """)!;
        var events = new ObservableCollection<ActivityEvent> { stored };
        var replay = Event("image", "delete", "example", time: 0);

        Assert.Equal("Saved image event", stored.DisplayTitle);
        Assert.True(ActivityEventBatch.Apply(events, [replay], 500));
        Assert.Equal(2, events.Count);
        Assert.Contains(stored, events);
    }

    [Fact]
    public void BatchDeduplicatesWithinEachSessionButKeepsOtherSessionsDistinct()
    {
        var entries = new ObservableCollection<ActivityEvent>();
        var first = Container("start");
        first.SessionOwner = AutomationSessionOwner.Capture("engine", new("alpha"));
        var second = Container("start");
        second.SessionOwner = AutomationSessionOwner.Capture("engine", new("Alpha"));

        Assert.True(ActivityEventBatch.Apply(entries, [first, second, first], 500));
        Assert.Equal(2, entries.Count);
        Assert.Equal(["Alpha", "alpha"], entries.Select(entry => entry.SessionOwner!.SessionName).Order(StringComparer.Ordinal));
        Assert.False(ActivityEventBatch.Apply(entries, [first, second], 500));
    }

    [Fact]
    public void BatchReplacesRedundantStopsAndKeepsTheNewestBoundedEvents()
    {
        var entries = new ObservableCollection<ActivityEvent>();
        var stop = Container("stop");
        var die = Container("die", exitCode: 137);
        var later = Container("start", "id2", offset: 4_000_000_000);
        Assert.True(ActivityEventBatch.Apply(entries, [stop, die, later], 2));
        Assert.Equal(2, entries.Count);
        Assert.Equal("id2", entries[0].ContainerId);
        Assert.Equal("die", entries[1].SourceAction);
        Assert.True(entries[1].IsError);
    }
}
