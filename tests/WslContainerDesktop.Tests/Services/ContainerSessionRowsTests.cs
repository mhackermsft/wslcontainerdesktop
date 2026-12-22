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

using Microsoft.Extensions.Logging.Abstractions;
using WslContainerDesktop.Models;
using WslContainerDesktop.Services;
using WslContainerDesktop.ViewModels;
using Xunit;

namespace WslContainerDesktop.Tests.Services;

public sealed class ContainerSessionRowsTests
{
    [Fact]
    public void DashboardNavigationRejectsReplacedSessionAndContainerGenerations()
    {
        var session = new WslcSessionInfo { ID = 1, CreatorPid = 100, Name = "first" };
        var row = Assert.Single(ContainerSessionRows.Reconcile([], [Row(session, 10)], true, out _));
        var target = WslcContainerActionTarget.Capture(session, row.Model);
        Assert.True(ContainerSessionRows.MatchesCapturedIdentity(row, target));
        Assert.False(ContainerSessionRows.MatchesCapturedIdentity(row, target with { Session = session with { CreatorPid = 200 } }));
        Assert.False(ContainerSessionRows.MatchesCapturedIdentity(row, target with { CreatedAt = 11 }));
        Assert.False(ContainerSessionRows.MatchesCapturedIdentity(row, target with { Image = "other" }));
    }

    [Fact]
    public void SameIdsInDifferentSessionsRemainDistinctAcrossRefresh()
    {
        var first = new WslcSessionInfo { ID = 1, CreatorPid = 100, Name = "first" };
        var second = new WslcSessionInfo { ID = 2, CreatorPid = 200, Name = "second" };
        var initial = ContainerSessionRows.Reconcile([], [Row(first, 10), Row(second, 10)], true, out var ambiguous);
        var refreshed = ContainerSessionRows.Reconcile(initial, [Row(first, 10), Row(second, 10)], true, out var nextAmbiguous);

        Assert.False(ambiguous);
        Assert.False(nextAmbiguous);
        Assert.NotSame(initial[0], initial[1]);
        Assert.Same(initial[0], refreshed[0]);
        Assert.Same(initial[1], refreshed[1]);
        Assert.Equal(["first", "second"], refreshed.Select(row => row.SessionName));
    }

    [Fact]
    public void RecreatedOrAmbiguousContainersNeverReuseAnActionableRow()
    {
        var session = new WslcSessionInfo { ID = 1, CreatorPid = 100, Name = "first" };
        var initial = ContainerSessionRows.Reconcile([], [Row(session, 10)], true, out _);
        var recreated = ContainerSessionRows.Reconcile(initial, [Row(session, 11)], true, out _);
        var duplicate = ContainerSessionRows.Reconcile(recreated, [Row(session, 11), Row(session, 11)], true, out var ambiguous);

        Assert.NotSame(initial[0], recreated[0]);
        Assert.True(ambiguous);
        Assert.All(duplicate, row => Assert.False(row.SessionActionsAvailable));
        Assert.NotSame(duplicate[0], duplicate[1]);
    }

    [Fact]
    public void NavigationRefusesMatchingIdsInDifferentSessions()
    {
        var first = new WslcSessionInfo { ID = 1, CreatorPid = 100, Name = "first" };
        var second = new WslcSessionInfo { ID = 2, CreatorPid = 200, Name = "second" };
        var rows = ContainerSessionRows.Reconcile([], [Row(first, 10), Row(second, 10)], true, out _);

        Assert.Null(ContainerSessionRows.FindUniqueManaged(rows, "123456", "web",
            row => row.SessionName == "second"));
        Assert.Same(rows[1], ContainerSessionRows.FindUniqueManaged([rows[1]], "123456", "web",
            row => row.SessionName == "second"));
        Assert.Null(ContainerSessionRows.FindUniqueManaged([rows[0]], "123456", "web",
            row => row.SessionName == "second"));
        Assert.Null(ContainerSessionRows.FindUniqueManaged([rows[1]], "different-id", "web",
            row => row.SessionName == "second"));
    }

    [Fact]
    public void NotificationNavigationUsesTheRecordedOwnerRatherThanAnotherMatchingSession()
    {
        var first = new WslcSessionInfo { ID = 1, CreatorPid = 100, Name = "first" };
        var second = new WslcSessionInfo { ID = 2, CreatorPid = 200, Name = "second" };
        var rows = ContainerSessionRows.Reconcile([], [Row(first, 10), Row(second, 10)], true, out _);
        var owner = new AutomationSessionOwner { ExecutablePath = "engine", SessionName = "second" };

        Assert.Same(rows[1], ContainerSessionRows.FindForOwner(rows, "123456", null, owner, "ENGINE", null));
        Assert.Null(ContainerSessionRows.FindForOwner(rows, "123456", null, owner, "another-engine", null));
        Assert.Null(ContainerSessionRows.FindForOwner(rows, "123456", null, owner with { SessionName = "SECOND" }, "engine", null));
        Assert.Same(rows[0], ContainerSessionRows.FindForOwner(rows, "123456", null,
            owner with { SessionName = null }, "engine", "first"));
        Assert.Null(ContainerSessionRows.FindForOwner(rows, "123456", null,
            owner with { SessionName = null }, "engine", null));
    }

    [Fact]
    public void ComposeGroupingUsesEveryAppliedReplicaWithoutClaimingUntrackedLookalikes()
    {
        var session = new WslcSessionInfo { ID = 1, CreatorPid = 100, Name = "work" };
        var project = Project("work");
        AddApplied(project, "web", 1, "aaaaaaaaaaaa");
        AddApplied(project, "web", 2, "bbbbbbbbbbbb");
        AddApplied(project, "web", 3, "cccccccccccc");
        var inventory = new[] { Row(session, "demo_web", "aaaaaaaaaaaa"), Row(session, "demo_web_2", "bbbbbbbbbbbb"),
            Row(session, "demo_web_3", "cccccccccccc"), Row(session, "demo_web_4", "dddddddddddd") };
        var rows = ContainerSessionRows.Reconcile([], inventory, true, out _);

        ContainerSessionRows.AssignProjects(rows, inventory, [project], "engine", "default");

        Assert.Equal(new[] { "demo", "demo", "demo", null }, rows.Select(row => row.Project));
    }

    [Fact]
    public void ComposeGroupingRejectsReplicasWithoutMatchingAppliedIdentity()
    {
        var session = new WslcSessionInfo { ID = 1, CreatorPid = 100, Name = "work" };
        var other = session with { ID = 2, Name = "Work" };
        var project = Project("work");
        AddApplied(project, "web", 2, "aaaaaaaaaaaa");
        AddApplied(project, "web", 3, "bbbbbbbbbbbb");
        AddApplied(project, "web", 4, "cccccccccccc");
        var inventory = new[] { Row(session, "demo_web_2", "dddddddddddd"),
            Row(session, "renamed-web", "aaaaaaaaaaaa"), Row(other, "demo_web_3", "bbbbbbbbbbbb"),
            Row(session, "demo_web_4", "cccccccccccc0001"), Row(session, "other", "cccccccccccc0002") };
        var rows = ContainerSessionRows.Reconcile([], inventory, true, out _);

        ContainerSessionRows.AssignProjects(rows, inventory, [project], "engine", "default");

        Assert.All(rows, row => Assert.Null(row.Project));
    }

    [Fact]
    public void ComposeGroupingUsesAppliedCustomNameAndDoesNotAdoptDefaultOrReplacement()
    {
        var session = new WslcSessionInfo { ID = 1, CreatorPid = 100, Name = "work" };
        var project = Project("work");
        AddApplied(project, "web", 1, "aaaaaaaaaaaa", "custom-web");
        project.Services[0].Options.Name = "changed-desired-name";
        var inventory = new[] { Row(session, "custom-web", "aaaaaaaaaaaa"), Row(session, "demo_web", "bbbbbbbbbbbb") };
        var rows = ContainerSessionRows.Reconcile([], inventory, true, out _);
        ContainerSessionRows.AssignProjects(rows, inventory, [project], "engine", "default");
        Assert.Equal("demo", rows[0].Project);
        Assert.Null(rows[1].Project);

        var replacement = new[] { Row(session, "custom-web", "cccccccccccc") };
        var replacedRows = ContainerSessionRows.Reconcile(rows, replacement, true, out _);
        ContainerSessionRows.AssignProjects(replacedRows, replacement, [project], "engine", "default");
        Assert.Null(replacedRows[0].Project);

        var renamed = new[] { Row(session, "different-name", "aaaaaaaaaaaa") };
        var renamedRows = ContainerSessionRows.Reconcile([], renamed, true, out _);
        ContainerSessionRows.AssignProjects(renamedRows, renamed, [project], "engine", "default");
        Assert.Null(renamedRows[0].Project);
    }

    [Fact]
    public void ComposeGroupingRequiresExactOwnerSessionAndUnambiguousSavedIdentity()
    {
        var session = new WslcSessionInfo { ID = 1, CreatorPid = 100, Name = "work" };
        var other = session with { ID = 2, Name = "Work" };
        var project = Project("work");
        AddApplied(project, "web", 1, "aaaaaaaaaaaa");
        var inventory = new[] { Row(session, "demo_web", "aaaaaaaaaaaa"), Row(other, "demo_web", "aaaaaaaaaaaa") };
        var rows = ContainerSessionRows.Reconcile([], inventory, true, out _);
        ContainerSessionRows.AssignProjects(rows, inventory, [project], "engine", "default");
        Assert.Equal("demo", rows[0].Project);
        Assert.Null(rows[1].Project);
        ContainerSessionRows.AssignProjects(rows, inventory, [project], "other-engine", "default");
        Assert.All(rows, row => Assert.Null(row.Project));

        var ambiguous = new[] { Row(session, "demo_web", "aaaaaaaaaaaa0001"), Row(session, "other", "aaaaaaaaaaaa0002") };
        var ambiguousRows = ContainerSessionRows.Reconcile([], ambiguous, true, out _);
        ContainerSessionRows.AssignProjects(ambiguousRows, ambiguous, [project], "engine", "default");
        Assert.All(ambiguousRows, row => Assert.Null(row.Project));

        var duplicateSession = new[] { Row(session, "demo_web", "aaaaaaaaaaaa"),
            Row(session with { ID = 3, CreatorPid = 300 }, "demo_web", "aaaaaaaaaaaa") };
        var duplicateRows = ContainerSessionRows.Reconcile([], duplicateSession, true, out _);
        ContainerSessionRows.AssignProjects(duplicateRows, duplicateSession, [project], "engine", "default");
        Assert.All(duplicateRows, row => Assert.Null(row.Project));

        var unstableSession = new[] { Row(session with { CreatorPid = 0 }, "demo_web", "aaaaaaaaaaaa") };
        var unstableRows = ContainerSessionRows.Reconcile([], unstableSession, true, out _);
        ContainerSessionRows.AssignProjects(unstableRows, unstableSession, [project], "engine", "default");
        Assert.Null(unstableRows[0].Project);
    }

    [Fact]
    public void ComposeGroupingDoesNotInferOwnershipForLegacyOrImportedOnlyProjects()
    {
        var session = new WslcSessionInfo { ID = 1, CreatorPid = 100, Name = "work" };
        var project = Project("work");
        var inventory = new[] { Row(session, "demo_web", "aaaaaaaaaaaa") };
        var rows = ContainerSessionRows.Reconcile([], inventory, true, out _);
        ContainerSessionRows.AssignProjects(rows, inventory, [project], "engine", "default");
        Assert.Null(rows[0].Project);

        AddApplied(project, "web", 1, "");
        ContainerSessionRows.AssignProjects(rows, inventory, [project], "engine", "default");
        Assert.Null(rows[0].Project);

        project.AppliedServices["web"] = new ComposeAppliedService { ContainerId = "aaaaaaaaaaaa" };
        var incomplete = new[] { Row(session, "demo_", "aaaaaaaaaaaa") };
        var incompleteRows = ContainerSessionRows.Reconcile([], incomplete, true, out _);
        ContainerSessionRows.AssignProjects(incompleteRows, incomplete, [project], "engine", "default");
        Assert.Null(incompleteRows[0].Project);

        AddApplied(project, "web", 1, "aaaaaaaaaaaa");
        project.ImportedOnly = true;
        ContainerSessionRows.AssignProjects(rows, inventory, [project], "engine", "default");
        Assert.Null(rows[0].Project);
    }

    [Fact]
    public void ComposeGroupingUsesFullInventoryAndDefaultOwnerWithoutGuessing()
    {
        var session = new WslcSessionInfo { ID = 1, CreatorPid = 100, Name = "wslc-cli-default" };
        var project = Project("work");
        project.SessionOwner = project.SessionOwner! with { SessionName = null };
        AddApplied(project, "web", 1, "aaaaaaaaaaaa");
        var first = Row(session, "demo_web", "aaaaaaaaaaaa0001");
        var other = Row(session, "other", "aaaaaaaaaaaa0002");
        var inventory = new[] { first, other };
        var rows = ContainerSessionRows.Reconcile([], [first], true, out _);

        ContainerSessionRows.AssignProjects(rows, inventory, [project], "engine", session.Name);
        Assert.Null(rows[0].Project);
        ContainerSessionRows.AssignProjects(rows, [first], [project], "engine", session.Name);
        Assert.Equal("demo", rows[0].Project);
        ContainerSessionRows.AssignProjects(rows, [first], [project], "engine", null);
        Assert.Null(rows[0].Project);
    }

    [Fact]
    public void ComposeGroupingKeepsAppliedRemovedServiceAndRejectsDuplicateClaims()
    {
        var session = new WslcSessionInfo { ID = 1, CreatorPid = 100, Name = "work" };
        var project = Project("work");
        AddApplied(project, "web", 1, "aaaaaaaaaaaa", "custom-web");
        project.Services.Clear();
        var inventory = new[] { Row(session, "custom-web", "aaaaaaaaaaaa") };
        var rows = ContainerSessionRows.Reconcile([], inventory, true, out _);
        ContainerSessionRows.AssignProjects(rows, inventory, [project], "engine", "default");
        Assert.Equal("demo", rows[0].Project);

        var otherProject = Project("work");
        otherProject.Name = "other";
        AddApplied(otherProject, "web", 1, "aaaaaaaaaaaa", "custom-web");
        ContainerSessionRows.AssignProjects(rows, inventory, [project, otherProject], "engine", "default");
        Assert.Null(rows[0].Project);
    }

    [Fact]
    public void ComposeGroupingCanBeReassignedWithoutChangingInventory()
    {
        var session = new WslcSessionInfo { ID = 1, CreatorPid = 100, Name = "work" };
        var project = Project("work");
        AddApplied(project, "web", 1, "aaaaaaaaaaaa", "custom-web");
        var inventory = new[] { Row(session, "custom-web", "aaaaaaaaaaaa") };
        var rows = ContainerSessionRows.Reconcile([], inventory, true, out _);

        ContainerSessionRows.AssignProjects(rows, inventory, [project], "engine", "default");
        Assert.Equal("demo", rows[0].Project);
        project.AppliedServices.Clear();
        ContainerSessionRows.AssignProjects(rows, inventory, [project], "engine", "default");
        Assert.Null(rows[0].Project);
        AddApplied(project, "web", 1, "aaaaaaaaaaaa", "custom-web");
        ContainerSessionRows.AssignProjects(rows, inventory, [project], "engine", "default");
        Assert.Equal("demo", rows[0].Project);
        ContainerSessionRows.AssignProjects(rows, inventory, [], "engine", "default");
        Assert.Null(rows[0].Project);
    }

    [Fact]
    public void ComposeGroupingAfterUpgradeRequiresBothPersistedAppliedIdAndSessionOwner()
    {
        var root = Directory.CreateTempSubdirectory("wcd-compose-grouping-");
        var file = Path.Combine(root.FullName, "compose-projects.json");
        try
        {
            File.WriteAllText(file, """
                [
                  {"Name":"old","Services":[{"Name":"web"}]},
                  {"Name":"unassigned","Services":[{"Name":"web"}],
                   "AppliedServices":{"web":{"ContainerId":"aaaaaaaaaaaa","Service":{"Name":"web"}}}},
                  {"Name":"assigned","Services":[{"Name":"web"}],
                   "SessionOwner":{"ExecutablePath":"engine","SessionName":"work"},
                   "AppliedServices":{"web":{"ContainerId":"bbbbbbbbbbbb","Service":{"Name":"web","Options":{"Name":"custom-web"}}},
                                      "worker#2":{"InstanceIndex":2,"ContainerId":"cccccccccccc","Service":{"Name":"worker","Options":{}}},
                                      "worker#3":{"InstanceIndex":3,"ContainerId":"111111111111","Service":{"Name":"worker"}}}},
                  {"Name":"unapplied","Services":[{"Name":"web"}],
                   "SessionOwner":{"ExecutablePath":"engine","SessionName":"work"},"AppliedStateKnown":true},
                  {"Name":"incomplete","SessionOwner":{"ExecutablePath":"engine","SessionName":"work"},
                   "AppliedServices":{"web":{"ContainerId":"ffffffffffff","Service":{"Name":"web"}}}}
                ]
                """);
            var store = new ComposeProjectStore(NullLogger<ComposeProjectStore>.Instance, root.FullName);
            var projects = store.GetGroupingSnapshot();
            var session = new WslcSessionInfo { ID = 1, CreatorPid = 100, Name = "work" };
            var inventory = new[] { Row(session, "old_web", "dddddddddddd"), Row(session, "unassigned_web", "aaaaaaaaaaaa"),
                Row(session, "custom-web", "bbbbbbbbbbbb"), Row(session, "assigned_worker_2", "cccccccccccc"),
                Row(session, "unapplied_web", "eeeeeeeeeeee"), Row(session, "incomplete_web", "ffffffffffff"),
                Row(session, "assigned_worker_3", "111111111111") };
            var rows = ContainerSessionRows.Reconcile([], inventory, true, out _);

            ContainerSessionRows.AssignProjects(rows, inventory, projects, "engine", "default");

            Assert.Equal(new[] { null, null, "assigned", "assigned", null, null, null }, rows.Select(row => row.Project));

            var incomplete = store.Get("incomplete")!;
            incomplete.AppliedServices["web"].Service.Options.Image = "edited-image";
            store.Save(incomplete);
            projects = new ComposeProjectStore(NullLogger<ComposeProjectStore>.Instance, root.FullName).GetGroupingSnapshot();
            ContainerSessionRows.AssignProjects(rows, inventory, projects, "engine", "default");
            Assert.Null(rows[5].Project);
            Assert.Equal("edited-image", projects.Single(project => project.Name == "incomplete")
                .AppliedServices["web"].Service.Options.Image);
        }
        finally
        {
            File.Delete(file);
            root.Delete();
        }
    }

    [Fact]
    public void GroupingSnapshotIsDetachedFromUnsavedAppliedChanges()
    {
        var root = Directory.CreateTempSubdirectory("wcd-compose-snapshot-");
        var file = Path.Combine(root.FullName, "compose-projects.json");
        try
        {
            var store = new ComposeProjectStore(NullLogger<ComposeProjectStore>.Instance, root.FullName);
            var project = Project("work");
            AddApplied(project, "web", 1, "aaaaaaaaaaaa", "custom-web");
            store.Save(project);
            var previous = store.GetGroupingSnapshot();

            project.AppliedServices.Clear();
            Assert.Single(store.GetGroupingSnapshot()[0].AppliedServices);
            store.Save(project);
            Assert.Empty(store.GetGroupingSnapshot()[0].AppliedServices);
            Assert.Single(previous[0].AppliedServices);
            store.Delete("demo");
            Assert.Empty(store.GetGroupingSnapshot());
        }
        finally
        {
            File.Delete(file);
            root.Delete();
        }
    }

    [Fact]
    public void ExplicitNullOptionsRemainNullThroughJsonRoundTrip()
    {
        var service = System.Text.Json.JsonSerializer.Deserialize<ComposeService>("""{"Name":"web","Options":null}""")!;
        Assert.Null(service.Options);
        Assert.False(service.OptionsKnown);
        var roundTrip = System.Text.Json.JsonSerializer.Deserialize<ComposeService>(
            System.Text.Json.JsonSerializer.Serialize(service))!;
        Assert.Null(roundTrip.Options);
        Assert.False(roundTrip.OptionsKnown);
    }

    private static ComposeProject Project(string session) => new()
    {
        Name = "demo", SessionOwner = new AutomationSessionOwner { ExecutablePath = "engine", SessionName = session },
        Services = [new ComposeService { Name = "web" }],
    };

    private static void AddApplied(ComposeProject project, string service, int index, string id, string? name = null)
    {
        var definition = new ComposeService { Name = service };
        definition.Options.Name = name;
        var applied = new ComposeAppliedService { Service = definition, InstanceIndex = index, ContainerId = id };
        project.AppliedServices[applied.InstanceKey] = applied;
    }

    private static CombinedSessionRow Row(WslcSessionInfo session, string name, string id) =>
        CombinedSessionRow.FromContainer(new WslcCombinedInventory.Resource<ContainerInfo>(session, new ContainerInfo
        {
            Id = id, Name = name, Image = "example", CreatedAt = 10, CreatedAtKnown = true,
            StateValue = (int)ContainerState.Running,
        }));

    private static CombinedSessionRow Row(WslcSessionInfo session, long created) =>
        CombinedSessionRow.FromContainer(new WslcCombinedInventory.Resource<ContainerInfo>(session, new ContainerInfo
        {
            Id = "123456789abc", Name = "web", Image = "example", CreatedAt = created, CreatedAtKnown = true,
            StateValue = (int)ContainerState.Running,
        }));
}
