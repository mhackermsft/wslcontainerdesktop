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

public sealed class AutomationSessionScopePlannerTests
{
    [Fact]
    public void DisabledAutostartObservesOnlyConfiguredOwners()
    {
        var sessions = new[] { Session("default", 1), Session("work", 2), Session("Work", 3), Session("unused", 4) };
        var owners = new[]
        {
            AutomationSessionOwner.Capture("ENGINE", new("work")),
            AutomationSessionOwner.Capture("other", new("unused")),
            AutomationSessionOwner.Capture("engine", WslcSessionTarget.Default),
        };

        var result = AutomationSessionScopePlanner.Select(sessions, "default", "Work", "engine", false, owners);

        Assert.Equal(["default", "work"], result.Select(session => session.Name));
    }

    [Fact]
    public void EnabledAutostartObservesEveryOtherActiveSession()
    {
        var sessions = new[] { Session("default", 1), Session("work", 2), Session("unused", 3) };

        var result = AutomationSessionScopePlanner.Select(sessions, "default", "default", "engine", true, []);

        Assert.Equal(["work", "unused"], result.Select(session => session.Name));
    }

    private static WslcSessionInfo Session(string name, int id) => new() { ID = id, CreatorPid = id, Name = name };

    [Fact]
    public void StartupOnlySessionsDoNotEnterTheSupervisedHealthSet()
    {
        var sessions = new[] { Session("default", 1), Session("health", 2), Session("startup-only", 3) };
        var owners = new[] { AutomationSessionOwner.Capture("engine", new("health")) };
        var all = AutomationSessionScopePlanner.Select(sessions, "default", "default", "engine", true, owners);
        var supervised = AutomationSessionScopePlanner.Select(sessions, "default", "default", "engine", false, owners);

        Assert.Equal(["health"], supervised.Select(session => session.Name));
        Assert.Equal(["startup-only"], all.Except(supervised).Select(session => session.Name));
    }

    [Fact]
    public void SupervisedSessionOrderRotatesAndKeepsRequestedSessionsPrioritized()
    {
        var sessions = new[] { Session("a", 1), Session("b", 2), Session("c", 3), Session("d", 4) };

        var first = AutomationSessionScopePlanner.Order(sessions, 0, new HashSet<string>(StringComparer.Ordinal));
        var next = AutomationSessionScopePlanner.Order(sessions, 2, new HashSet<string>(StringComparer.Ordinal));
        var prioritized = AutomationSessionScopePlanner.Order(sessions, 2,
            new HashSet<string>(["a"], StringComparer.Ordinal));

        Assert.Equal(["a", "b", "c", "d"], first.Select(session => session.Name));
        Assert.Equal(["c", "d", "a", "b"], next.Select(session => session.Name));
        Assert.Equal(["a", "c", "d", "b"], prioritized.Select(session => session.Name));
    }

    [Fact]
    public async Task RequestedSessionIsObservedFirstAfterRotation()
    {
        var sessions = new[] { Session("a", 1), Session("b", 2), Session("c", 3), Session("d", 4) };
        var ordered = AutomationSessionScopePlanner.Order(sessions, 2,
            new HashSet<string>(["a"], StringComparer.Ordinal));
        var firstBatch = new List<string>();

        await AutomationSessionObservationScheduler.RunBatchedAsync(ordered, 0, (batch, _) =>
        {
            if (firstBatch.Count == 0) firstBatch.AddRange(batch.Select(session => session.Name));
            return Task.CompletedTask;
        }, CancellationToken.None);

        Assert.Contains("a", firstBatch);
    }

    [Fact]
    public void StartupTrackingKeepsObservationIntervalBelowFreshnessLimit()
    {
        Assert.Equal(45, AutomationSessionScopePlanner.RefreshInterval(120, hasAutomaticWork: true, eventsConnected: false));
        Assert.Equal(120, AutomationSessionScopePlanner.RefreshInterval(120, hasAutomaticWork: false, eventsConnected: false));
    }
}
