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
using System.Collections.ObjectModel;
using Microsoft.Extensions.Logging.Abstractions;
using WslContainerDesktop.Models;
using WslContainerDesktop.Services;
using WslContainerDesktop.ViewModels;
using Xunit;

namespace WslContainerDesktop.Tests.Services;

[Collection("UiText")]
public sealed class ActivityPauseRegressionTests
{
    [Fact]
    public void PausedFiltersAndLanguageChangesUseSnapshotUntilResumeAndClearIsImmediate()
    {
        var chinese = false;
        UiText.Configure((key, _) => chinese && key == "Common_Text0238" ? "容器" : key);
        UiText.SetLanguage("en-US");
        try
        {
            var log = new FakeActivityLog();
            log.Record(new ActivityEvent { Category = ActivityCategory.Image, Title = "old image" });
            log.Record(new ActivityEvent { Category = ActivityCategory.Container, Title = "old container" });
            var reader = new ActivitySessionReader(_ => Task.FromResult<IReadOnlyList<WslcSessionInfo>>([]),
                () => "engine", () => "default", (_, _) => Task.CompletedTask,
                _ => throw new InvalidOperationException("No session should be read."),
                NullLogger<ActivitySessionReader>.Instance);
            var visibility = NetworkTestProxy.Create<IWindowVisibility>((method, _) => throw new InvalidOperationException(method.Name));
            var vm = new ActivityViewModel(log, reader, visibility, NullLogger<ActivityViewModel>.Instance);

            vm.IsPaused = true;
            log.Record(new ActivityEvent { Category = ActivityCategory.Container, Title = "new container" });
            vm.SelectedFilter = vm.Filters[4];
            Assert.Equal("old image", Assert.Single(vm.Events).Title);
            vm.SelectedFilter = vm.Filters[2];
            Assert.Equal("old container", Assert.Single(vm.Events).Title);
            vm.SearchText = "new";
            Assert.Empty(vm.Events);
            vm.SearchText = "old";
            chinese = true;
            UiText.SetLanguage("zh-Hans");
            UiText.NotifyLanguageChanged();
            Assert.True(vm.IsPaused);
            Assert.Equal("old", vm.SearchText);
            Assert.Equal("容器", vm.SelectedFilter);
            Assert.Equal(vm.Filters[2], vm.SelectedFilter);
            Assert.Equal("old container", Assert.Single(vm.Events).Title);
            chinese = false;
            UiText.SetLanguage("en-US");
            UiText.NotifyLanguageChanged();
            Assert.True(vm.IsPaused);
            Assert.Equal("old", vm.SearchText);
            Assert.Equal("Container", vm.SelectedFilter);
            Assert.Equal("old container", Assert.Single(vm.Events).Title);
            vm.SearchText = "";
            vm.IsPaused = false;
            Assert.Equal(new[] { "new container", "old container" }, vm.Events.Select(e => e.Title));

            vm.IsPaused = true;
            vm.ClearCommand.Execute(null);
            Assert.Empty(vm.Events);
            vm.SelectedFilter = vm.Filters[0];
            Assert.Empty(vm.Events);
            log.Record(new ActivityEvent { Title = "after clear" });
            Assert.Empty(vm.Events);
            vm.IsPaused = false;
            Assert.Equal("after clear", Assert.Single(vm.Events).Title);
        }
        finally
        {
            UiText.Configure(null);
            UiText.SetLanguage("en-US");
        }
    }

    private sealed class FakeActivityLog : IActivityLog
    {
        public ObservableCollection<ActivityEvent> Events { get; } = new();
        public void Record(ActivityEvent evt) => Events.Insert(0, evt);
        public void Clear() => Events.Clear();
        public void Attach() => throw new NotSupportedException();
        public void RecordImagePull(string reference, bool success, string? error = null, AutomationSessionOwner? owner = null) => throw new NotSupportedException();
        public void RecordImageBuild(string tag, bool success, string? error = null, AutomationSessionOwner? owner = null) => throw new NotSupportedException();
        public void RecordEngineEvent(EngineEvent evt) => throw new NotSupportedException();
        public void RecordEngineEvents(IReadOnlyList<EngineEvent> events) => throw new NotSupportedException();
    }
}
#endif
