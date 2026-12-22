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

#if WINDOWS
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using WslContainerDesktop.Models;
using WslContainerDesktop.Services;
using WslContainerDesktop.ViewModels;
using Xunit;

namespace WslContainerDesktop.Tests.Services;

[Collection("UiText")]
public sealed class ActivityClearRegressionTests
{
    private static readonly DateTimeOffset Boundary = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ClearMarkerDoesNotRetainRawEventMetadataButStillBlocksReplay()
    {
        using var fixture = new Fixture();
        const string actor = "benign-distinctive-actor-923";
        const string attribute = "benign-distinctive-attribute-923";
        const string value = "benign-distinctive-value-923";
        var old = new EngineEvent
        {
            Timestamp = Boundary.AddSeconds(5), Type = "container", Action = "create", ActorId = actor,
            Attributes = new Dictionary<string, string> { [attribute] = value },
            SessionOwner = AutomationSessionOwner.Capture("benign-distinctive-engine", new("benign-distinctive-session")),
        };
        fixture.Log.RecordEngineEvent(old);
        fixture.Log.Clear();
        var marker = File.ReadAllText(fixture.ClearPath);
        foreach (var raw in new[] { actor, attribute, value, old.StableKey, "benign-distinctive-engine", "benign-distinctive-session" })
            Assert.DoesNotContain(raw, marker);
        var restarted = fixture.OpenLog();
        old.SessionOwner = old.SessionOwner! with { ExecutablePath = old.SessionOwner.ExecutablePath.ToUpperInvariant() };
        restarted.RecordEngineEvent(old);
        Assert.Empty(restarted.Events);
        restarted.RecordEngineEvent(new EngineEvent
        {
            Timestamp = old.Timestamp, Type = old.Type, Action = old.Action, ActorId = actor,
            Attributes = new Dictionary<string, string> { [attribute] = value + "-new" },
            SessionOwner = old.SessionOwner,
        });
        Assert.Single(restarted.Events);
    }

    [Theory]
    [InlineData("die", "stop", false, false, 1000, true)]
    [InlineData("stop", "die", false, false, 1000, true)]
    [InlineData("die", "stop", false, true, 1000, false)]
    [InlineData("stop", "die", true, false, 1000, false)]
    [InlineData("die", "stop", false, false, 3000, false)]
    public void ClearedFingerprintsPreserveNearbyStopAndDieSemantics(string oldAction, string newAction,
        bool oldExitCode, bool newExitCode, int offsetMilliseconds, bool hidden)
    {
        using var fixture = new Fixture();
        EngineEvent Create(string action, bool exitCode, DateTimeOffset time) => new()
        {
            Timestamp = time, Type = "container", Action = action, ActorId = "container",
            Attributes = exitCode ? new Dictionary<string, string> { ["exitCode"] = "0" } : new Dictionary<string, string>(),
        };
        var old = Create(oldAction, oldExitCode, Boundary.AddSeconds(5));
        fixture.Log.RecordEngineEvent(old);
        fixture.Log.Clear();
        var restarted = fixture.OpenLog();
        restarted.RecordEngineEvent(Create(newAction, newExitCode, old.Timestamp.AddMilliseconds(offsetMilliseconds)));
        Assert.Equal(hidden ? 0 : 1, restarted.Events.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OversizedClearMarkerDoesNotDiscardValidHistory(bool oversizedBytes)
    {
        using var fixture = new Fixture();
        fixture.Log.Record(new ActivityEvent { Timestamp = Boundary.AddSeconds(-1), Title = "keep" });
        if (oversizedBytes)
        {
            using var stream = File.Create(fixture.ClearPath);
            stream.SetLength(10000 * 1024 + 1);
        }
        else
        {
            File.WriteAllText(fixture.ClearPath, "{\"ClearedAt\":\"2026-12-01T12:00:00+00:00\",\"ClearedFutureEvents\":[" +
                string.Join(",", Enumerable.Repeat("{}", 10001)) + "]}");
        }
        Assert.Equal("keep", Assert.Single(fixture.OpenLog().Events).Title);
    }

    [Fact]
    public void FullClearMarkerRejectsClearWithoutEvictingEarlierIdentities()
    {
        using var fixture = new Fixture();
        var timestamp = Boundary.AddSeconds(5);
        var marker = JsonSerializer.Serialize(new
        {
            ClearedAt = Boundary,
            ClearedFutureEvents = Enumerable.Range(0, 10000).Select(index => new
            {
                IdFingerprint = index.ToString("X64"),
                Timestamp = timestamp,
            }),
        });
        File.WriteAllText(fixture.ClearPath, marker);
        var log = fixture.OpenLog();
        log.Record(new ActivityEvent { Timestamp = timestamp, Title = "keep" });

        Assert.Throws<IOException>(log.Clear);

        Assert.Equal(marker, File.ReadAllText(fixture.ClearPath));
        Assert.Equal("keep", Assert.Single(log.Events).Title);
        Assert.Equal("keep", Assert.Single(fixture.OpenLog().Events).Title);
    }

    [Fact]
    public void ClearedFutureDatedReplayIsRejectedWithoutDiscardingFreshEvents()
    {
        using var fixture = new Fixture();
        var old = Event(Boundary.AddSeconds(5), "old", 30);
        fixture.Log.RecordEngineEvent(old);
        var interruptedHistory = File.ReadAllText(fixture.HistoryPath);
        fixture.Log.Clear();
        File.WriteAllText(fixture.HistoryPath, interruptedHistory);
        var restarted = fixture.OpenLog();
        Assert.Empty(restarted.Events);
        restarted.RecordEngineEvents([old, Event(Boundary.AddSeconds(1), "fresh"),
            Event(Boundary.AddSeconds(5), "old", 31)]);
        Assert.Equal(new[] { "old", "fresh" }, restarted.Events.Select(e => e.ActorId));
        Assert.Equal(31, restarted.Events[0].NanosecondRemainder);
        restarted.Clear();
        var again = fixture.OpenLog();
        again.RecordEngineEvents([old, Event(Boundary.AddSeconds(1), "fresh"),
            Event(Boundary.AddSeconds(5), "old", 31), Event(Boundary.AddSeconds(2), "newest")]);
        Assert.Equal("newest", Assert.Single(again.Events).ActorId);
    }

    [Theory]
    [InlineData(5, 75, 1)]
    [InlineData(0, 25, 0)]
    public void ClearedEngineIdentityKeepsSessionCaseAndLegacyPrecision(int secondsAfterClear, int remainder, int roundedTicks)
    {
        using var fixture = new Fixture();
        var owner = AutomationSessionOwner.Capture("engine", new("alpha"));
        var old = Event(Boundary.AddSeconds(secondsAfterClear), "actor", remainder);
        old.SessionOwner = owner;
        var legacy = new ActivityEvent
        {
            Timestamp = old.Timestamp.AddTicks(roundedTicks), SourceEventKey = "legacy",
            SourceType = old.Type, SourceAction = old.Action, ActorId = old.ActorId,
            SessionOwner = owner,
        };
        fixture.Log.Record(legacy);
        fixture.Log.Clear();
        var restarted = fixture.OpenLog();
        var other = Event(old.Timestamp, old.ActorId, old.NanosecondRemainder);
        other.SessionOwner = owner with { SessionName = "Alpha" };
        restarted.RecordEngineEvents([old, other]);
        Assert.Equal("Alpha", Assert.Single(restarted.Events).SessionOwner!.SessionName);
    }

    [Theory]
    [InlineData("container")]
    [InlineData("")]
    public void LegacyStopWithoutAttributesLeavesUsableClearMarker(string actor)
    {
        using var fixture = new Fixture();
        var time = Boundary.AddSeconds(5);
        var legacy = new
        {
            Timestamp = time,
            SourceEventKey = "legacy",
            SourceType = "container",
            SourceAction = "stop",
            ActorId = actor,
            Attributes = (object?)null,
        };
        File.WriteAllText(fixture.HistoryPath, JsonSerializer.Serialize(new[] { legacy }));
        var log = fixture.OpenLog();
        Assert.Single(log.Events);

        log.Clear();

        var restarted = fixture.OpenLog();
        restarted.RecordEngineEvents([Event(Boundary.AddSeconds(-1), "old"), new EngineEvent
        {
            Timestamp = time, Type = "container", Action = "die", ActorId = actor,
        }]);
        if (actor.Length == 0)
            Assert.Equal("die", Assert.Single(restarted.Events).SourceAction);
        else
            Assert.Empty(restarted.Events);
    }

    [Fact]
    public void LegacyTimestampOnlyClearMarkerStillFiltersReplay()
    {
        using var fixture = new Fixture();
        File.WriteAllText(fixture.ClearPath, JsonSerializer.Serialize(Boundary));
        var restarted = fixture.OpenLog();
        restarted.RecordEngineEvents([Event(Boundary, "old"), Event(Boundary, "new", 1)]);
        Assert.Equal("new", Assert.Single(restarted.Events).ActorId);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("{\"ClearedAt\":\"2026-12-01T12:00:00+00:00\",\"ClearedFutureEvents\":[null]}")]
    [InlineData("{\"ClearedAt\":\"2026-12-01T12:00:00+00:00\",\"ClearedFutureEvents\":[{}]}")]
    [InlineData("{\"ClearedAt\":\"2026-12-01T12:00:00+00:00\",\"ClearedFutureEvents\":[{\"Id\":\"id\",\"Timestamp\":\"2026-12-01T12:00:01+00:00\",\"NanosecondRemainder\":100}]}")]
    public void InvalidStructuredClearMarkerDoesNotDiscardValidHistory(string marker)
    {
        using var fixture = new Fixture();
        fixture.Log.Record(new ActivityEvent { Timestamp = Boundary.AddSeconds(-1), Title = "keep" });
        File.WriteAllText(fixture.ClearPath, marker);
        Assert.Equal("keep", Assert.Single(fixture.OpenLog().Events).Title);
    }

    [Fact]
    public void MalformedClearMarkerDoesNotDiscardValidHistory()
    {
        using var fixture = new Fixture();
        fixture.Log.Record(new ActivityEvent { Timestamp = Boundary.AddSeconds(-1), Title = "keep" });
        File.WriteAllText(fixture.ClearPath, "{broken");
        Assert.Equal("keep", Assert.Single(fixture.OpenLog().Events).Title);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FailedClearKeepsHistoryAndShowsLocalizedErrorUntilRetry(bool paused)
    {
        using var fixture = new Fixture();
        using var resources = new WorkloadResourceScope();
        try
        {
            UiText.SetLanguage("en-US");
            var old = Event(Boundary.AddSeconds(-1), "old");
            fixture.Log.RecordEngineEvent(old);
            var vm = fixture.CreateViewModel();
            vm.IsPaused = paused;
            vm.SelectedFilter = vm.Filters[2];
            vm.SearchText = "old";
            Directory.CreateDirectory(fixture.ClearPath + ".tmp");
            vm.ClearCommand.Execute(null);
            Assert.Equal("old", Assert.Single(vm.Events).ActorId);
            Assert.Equal("old", Assert.Single(fixture.OpenLog().Events).ActorId);
            Assert.Contains("could not be cleared", vm.StatusMessage);
            var statusChanged = false;
            vm.PropertyChanged += (_, e) => statusChanged |= e.PropertyName == nameof(ActivityViewModel.StatusMessage);
            UiText.SetLanguage("zh-Hans");
            UiText.NotifyLanguageChanged();
            Assert.True(statusChanged);
            Assert.DoesNotContain("could not be cleared", vm.StatusMessage);
            Assert.Contains("无法清除", vm.StatusMessage);
            Assert.Equal(vm.Filters[2], vm.SelectedFilter);
            Assert.Equal("old", vm.SearchText);
            Assert.Equal(paused, vm.IsPaused);
            Assert.Equal("old", Assert.Single(vm.Events).ActorId);
            Directory.Delete(fixture.ClearPath + ".tmp");
            vm.ClearCommand.Execute(null);
            Assert.Empty(vm.Events);
            var restarted = fixture.OpenLog();
            restarted.RecordEngineEvent(old);
            Assert.Empty(restarted.Events);
            Assert.DoesNotContain("无法清除", vm.StatusMessage);
        }
        finally { UiText.SetLanguage("en-US"); }
    }

    [Fact]
    public void ClearSurvivesRestartAndRejectsLateReplayWhileKeepingNewEvents()
    {
        using var fixture = new Fixture();
        var old = Event(Boundary.AddSeconds(-1), "old");
        fixture.Log.RecordEngineEvent(old);
        fixture.Log.Clear();
        fixture.Log.RecordEngineEvents([old, Event(Boundary, "equal"), Event(Boundary, "new", 1)]);
        Assert.Equal("new", Assert.Single(fixture.Log.Events).ActorId);

        var restarted = fixture.OpenLog();
        restarted.RecordEngineEvents([old, Event(Boundary, "equal"), Event(Boundary, "new", 1),
            Event(Boundary.AddTicks(1), "later")]);
        Assert.Equal(new[] { "later", "new" }, restarted.Events.Select(e => e.ActorId));
        using var persisted = JsonDocument.Parse(File.ReadAllText(fixture.HistoryPath));
        Assert.Equal(JsonValueKind.Array, persisted.RootElement.ValueKind);
    }

    [Fact]
    public void LegacyHistoryLoadsAndBoundaryFiltersHistoryEvenIfClearWasInterrupted()
    {
        using var fixture = new Fixture();
        var previous = new ActivityEvent { Timestamp = Boundary.AddSeconds(-1), Title = "legacy" };
        File.WriteAllText(fixture.HistoryPath, JsonSerializer.Serialize(new[] { previous }));
        var existing = fixture.OpenLog();
        Assert.Equal("legacy", Assert.Single(existing.Events).Title);
        existing.Clear();
        File.WriteAllText(fixture.HistoryPath, JsonSerializer.Serialize(new[] { previous }));
        Assert.Empty(fixture.OpenLog().Events);
    }

    [Fact]
    public void ClearDropsQueuedOlderAppEventsAndRetainsBoundedNewHistory()
    {
        using var fixture = new Fixture();
        fixture.Log.Clear();
        fixture.Log.Record(new ActivityEvent { Timestamp = Boundary.AddTicks(-1), Title = "late" });
        Assert.Empty(fixture.Log.Events);
        for (var i = 1; i <= 501; i++)
            fixture.Log.Record(new ActivityEvent { Timestamp = Boundary.AddTicks(i), Title = i.ToString() });
        Assert.Equal(500, fixture.Log.Events.Count);
        Assert.Equal("501", fixture.Log.Events[0].Title);
        Assert.Equal("2", fixture.Log.Events[^1].Title);
        Assert.Equal(500, fixture.OpenLog().Events.Count);
    }

    [Fact]
    public async Task InFlightSessionReadCannotReintroduceClearedEvents()
    {
        using var fixture = new Fixture();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var completion = new TaskCompletionSource<IReadOnlyList<EngineEvent>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var published = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var session = new WslcSessionInfo { ID = 1, CreatorPid = 1, Name = "default" };
        var client = NetworkTestProxy.Create<IWslcService>((method, _) =>
        {
            if (method.Name != nameof(IWslcService.GetEventsAsync))
                throw new InvalidOperationException(method.Name);
            started.TrySetResult();
            return completion.Task;
        });
        var reader = new ActivitySessionReader(_ => Task.FromResult<IReadOnlyList<WslcSessionInfo>>([session]),
            () => "engine", () => "default", (_, _) => Task.CompletedTask,
            _ => client, NullLogger<ActivitySessionReader>.Instance);
        var visibility = NetworkTestProxy.Create<IWindowVisibility>((method, _) => method.Name switch
        {
            "get_IsViewable" => true,
            nameof(IWindowVisibility.WhenViewableAsync) => Task.CompletedTask,
            _ => throw new InvalidOperationException(method.Name),
        });
        var vm = new ActivityViewModel(fixture.Log, reader, visibility, NullLogger<ActivityViewModel>.Instance);
        vm.Start();
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            vm.ClearCommand.Execute(null);
            vm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(ActivityViewModel.StatusMessage))
                    published.TrySetResult();
            };
            completion.SetResult([Event(Boundary.AddSeconds(-1), "old"), Event(Boundary.AddTicks(1), "new")]);
            await published.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal("new", Assert.Single(fixture.Log.Events).ActorId);
            Assert.Equal("new", Assert.Single(fixture.OpenLog().Events).ActorId);
        }
        finally { vm.Stop(); }
    }

    private static EngineEvent Event(DateTimeOffset time, string actor, int remainder = 0) =>
        new() { Timestamp = time, NanosecondRemainder = remainder, Type = "container", Action = "create", ActorId = actor };

    private sealed class Fixture : IDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), "activity-tests-" + Guid.NewGuid().ToString("N"));
        public ActivityLog Log { get; }
        public string HistoryPath => Path.Combine(_directory, "activity.json");
        public string ClearPath => Path.Combine(_directory, "activity-clear.json");

        public Fixture()
        {
            Directory.CreateDirectory(_directory);
            Log = OpenLog();
        }

        public ActivityLog OpenLog() => new(new StatusMonitor(),
            NetworkTestProxy.Create<IEngineEventStream>((method, _) => throw new InvalidOperationException(method.Name)),
            NullLogger<ActivityLog>.Instance, new WslcSessionContext(), _directory, () => Boundary);

        public ActivityViewModel CreateViewModel()
        {
            var reader = new ActivitySessionReader(_ => Task.FromResult<IReadOnlyList<WslcSessionInfo>>([]),
                () => "engine", () => "default", (_, _) => Task.CompletedTask,
                _ => throw new InvalidOperationException("No session should be read."),
                NullLogger<ActivitySessionReader>.Instance);
            var visibility = NetworkTestProxy.Create<IWindowVisibility>((method, _) => throw new InvalidOperationException(method.Name));
            return new ActivityViewModel(Log, reader, visibility, NullLogger<ActivityViewModel>.Instance);
        }

        public void Dispose() => Directory.Delete(_directory, recursive: true);
    }
}
#endif
