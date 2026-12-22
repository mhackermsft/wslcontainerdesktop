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
using WslContainerDesktop.Tests.Services;
using WslContainerDesktop.ViewModels;
using Xunit;
using static WslContainerDesktop.Tests.Services.ComposeNetworkOrchestratorTests;

namespace WslContainerDesktop.Tests.ViewModels;

/// <summary>
/// Tests Compose view-model busy ownership so overlapping refresh and lifecycle work cannot clear each other's UI state.
/// </summary>
[Collection("UiText")]
public sealed class ComposeViewModelBusyTests
{
    [Fact]
    public async Task InventoryStatusSwitchesLanguageWithoutChangingBusyStateOrRawError()
    {
        using var resources = new WorkloadResourceScope();
        var fixture = new Fixture();
        var inventory = fixture.AddInventory();
        var statusChanges = 0;
        fixture.ViewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ComposeViewModel.StatusMessage)) statusChanges++;
        };
        var refresh = fixture.ViewModel.RefreshAsync();
        Assert.Equal("Loading compose projects…", fixture.ViewModel.StatusMessage);
        UiText.SetLanguage("zh-Hans");
        fixture.ViewModel.RefreshLanguage();
        Assert.Equal("正在加载 Compose 项目…", fixture.ViewModel.StatusMessage);
        Assert.True(fixture.ViewModel.IsBusy);
        inventory.SetException(new InvalidOperationException("Ready"));
        await refresh;
        Assert.Equal("没有 Compose 项目。请先导入项目。 容器状态不可用：Ready", fixture.ViewModel.StatusMessage);
        UiText.SetLanguage("en-US");
        fixture.ViewModel.RefreshLanguage();
        Assert.Equal("No compose projects. Import one to get started. Container status unavailable: Ready", fixture.ViewModel.StatusMessage);
        Assert.False(fixture.ViewModel.IsBusy);
        Assert.True(statusChanges >= 4);
    }

    [Fact]
    public async Task RefreshDiscardsInventoryWhenManagementSessionChanges()
    {
        var fixture = new Fixture();
        fixture.Context.Select("first");
        var inventory = fixture.AddInventory();
        var refresh = fixture.ViewModel.RefreshAsync();
        fixture.Context.Select("second");
        inventory.SetResult([]);

        await refresh;

        Assert.Contains("session changed", fixture.ViewModel.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task OlderRefreshCannotReplaceNewerProjectStatus()
    {
        var fixture = new Fixture();
        var project = fixture.Compose.Project;
        fixture.Projects.Add(project);
        var firstInventory = fixture.AddInventory();
        var secondInventory = fixture.AddInventory();
        var first = fixture.ViewModel.RefreshAsync();
        var second = fixture.ViewModel.RefreshAsync();

        secondInventory.SetResult([]);
        await second;
        Assert.Equal(0, Assert.Single(fixture.ViewModel.Projects).RunningCount);

        firstInventory.SetResult([new ContainerInfo
        {
            Id = "old", Name = project.ContainerNameFor(project.Services[0].Name),
            StateValue = (int)ContainerState.Running,
        }]);
        await first;

        Assert.Equal(0, Assert.Single(fixture.ViewModel.Projects).RunningCount);
        Assert.False(fixture.ViewModel.IsBusy);
    }

    [Fact]
    public async Task TemplateImportPinsSessionDuringConflictResolution()
    {
        var fixture = new Fixture();
        fixture.Context.Select("first");
        var inventory = fixture.AddInventory();
        var import = fixture.ViewModel.ImportAndUpAsync("services:\n  web:\n    image: nginx\n");

        Assert.False(fixture.Context.TrySelect("another"));
        Assert.False(fixture.Context.TryApplyIfUnlocked(() => { }));
        inventory.SetException(new OperationCanceledException());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => import);
        Assert.True(fixture.Context.TrySelect("another"));
    }

    [Fact]
    public async Task ScalingAndNavigationRefreshRetainIndependentBusyOwnership()
    {
        var fixture = new Fixture();
        fixture.Compose.Project.Services[0].Options.Name = null;
        fixture.Compose.Project.Services[0].Options.NetworkAttachments.ForEach(endpoint => endpoint.Ipv4Address = null);
        fixture.Dialogs.OnShowDialog = dialog =>
        {
            if (dialog is WslContainerDesktop.Dialogs.ComposePreviewDialog preview)
            {
                AssertBusy(fixture.ViewModel, true);
                Assert.True(preview.Preview.CanApply);
                Assert.Empty(fixture.Compose.Engine.Mutations);
                return Microsoft.UI.Xaml.Controls.ContentDialogResult.Primary;
            }
            var services = Assert.IsType<WslContainerDesktop.Dialogs.ComposeServicesDialog>(dialog);
            services.Request = new()
            {
                Services = ["web"], Replicas = new Dictionary<string, int> { ["web"] = 2 },
            };
            return Microsoft.UI.Xaml.Controls.ContentDialogResult.Primary;
        };
        var nestedInventory = fixture.AddInventory();
        var navigationInventory = fixture.AddInventory();
        var row = new ComposeProjectRow(fixture.Compose.Project, fixture.ViewModel.ManageServicesCommand);

        var scaling = fixture.ViewModel.ManageServicesCommand.ExecuteAsync(row);
        var navigation = fixture.ViewModel.RefreshAsync();
        AssertBusy(fixture.ViewModel, true);
        nestedInventory.SetResult([]);
        // A clean scale-up reports through the status line, not a modal, so the completed operation
        // is the synchronization point here.
        await scaling;
        AssertBusy(fixture.ViewModel, true);
        Assert.Equal(2, fixture.Compose.Engine.Containers.Count);
        navigationInventory.SetResult([]);
        await navigation;
        AssertBusy(fixture.ViewModel, false);
        Assert.Equal(new[] { true, false }, fixture.BusyChanges);
    }

    [Theory]
    [InlineData(new[] { 0, 1 })]
    [InlineData(new[] { 1, 0 })]
    [InlineData(new[] { 0, 1, 2 })]
    [InlineData(new[] { 0, 2, 1 })]
    [InlineData(new[] { 1, 0, 2 })]
    [InlineData(new[] { 1, 2, 0 })]
    [InlineData(new[] { 2, 0, 1 })]
    [InlineData(new[] { 2, 1, 0 })]
    public async Task OverlappingRefreshes_StayBusyUntilEveryInventoryCompletes(int[] completionOrder)
    {
        var fixture = new Fixture();
        var inventories = completionOrder.Select(_ => fixture.AddInventory()).ToArray();
        var refreshes = inventories.Select(_ => fixture.ViewModel.RefreshAsync()).ToArray();

        AssertBusy(fixture.ViewModel, true);
        for (var i = 0; i < completionOrder.Length; i++)
        {
            var index = completionOrder[i];
            inventories[index].SetResult([]);
            await refreshes[index];
            AssertBusy(fixture.ViewModel, i < completionOrder.Length - 1);
        }

        Assert.Equal(new[] { true, false }, fixture.BusyChanges);
        Assert.Equal(new[] { false, true }, fixture.RefreshAvailability);
        Assert.Equal(new[] { false, true }, fixture.ManageAvailability);

        // Returning to the page again must still be usable after the overlapping calls.
        var nextInventory = fixture.AddInventory();
        var nextRefresh = fixture.ViewModel.RefreshAsync();
        AssertBusy(fixture.ViewModel, true);
        nextInventory.SetResult([]);
        await nextRefresh;
        AssertBusy(fixture.ViewModel, false);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task NestedLifecycleRefresh_ReleasesOnlyItsOwnBusyOwnership(
        bool lifecycleFinishesFirst, bool inventoryFails)
    {
        var fixture = new Fixture();
        var nestedInventory = fixture.AddInventory();
        var navigationInventory = fixture.AddInventory();

        // The real restart command enters lifecycle ownership and then its nested refresh.
        var lifecycle = fixture.ViewModel.RestartSessionCommand.ExecuteAsync(null);
        var navigation = fixture.ViewModel.RefreshAsync();
        AssertBusy(fixture.ViewModel, true);

        if (!lifecycleFinishesFirst)
        {
            navigationInventory.SetResult([]);
            await navigation;
            AssertBusy(fixture.ViewModel, true);
        }

        if (inventoryFails)
            nestedInventory.SetException(new InvalidOperationException("Controlled inventory failure."));
        else
            nestedInventory.SetResult([]);

        await fixture.Dialogs.MessageShown.Task.WaitAsync(TimeSpan.FromSeconds(10));
        // Nested refresh finished, but the lifecycle still owns the outcome dialog.
        Assert.False(lifecycle.IsCompleted);
        AssertBusy(fixture.ViewModel, true);

        fixture.Dialogs.DismissMessage.SetResult();
        await lifecycle;
        AssertBusy(fixture.ViewModel, lifecycleFinishesFirst);

        if (lifecycleFinishesFirst)
        {
            navigationInventory.SetResult([]);
            await navigation;
            AssertBusy(fixture.ViewModel, false);
        }

        Assert.Equal(new[] { true, false }, fixture.BusyChanges);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedRefresh_ReleasesOwnershipWithoutClearingOtherRefresh(bool cancelled)
    {
        var fixture = new Fixture();
        var firstInventory = fixture.AddInventory();
        var secondInventory = fixture.AddInventory();
        var first = fixture.ViewModel.RefreshAsync();
        var second = fixture.ViewModel.RefreshAsync();

        if (cancelled)
            firstInventory.SetCanceled();
        else
            firstInventory.SetException(new InvalidOperationException("Controlled inventory failure."));
        await first;
        AssertBusy(fixture.ViewModel, true);
        secondInventory.SetResult([]);
        await second;
        AssertBusy(fixture.ViewModel, false);
    }

    [Fact]
    public async Task StoreFailure_ReleasesOwnershipAndAllowsSubsequentRefresh()
    {
        var fixture = new Fixture { StoreError = new InvalidOperationException("Controlled store failure.") };
        var inventory = fixture.AddInventory();
        var refresh = fixture.ViewModel.RefreshAsync();
        inventory.SetResult([]);
        await Assert.ThrowsAsync<InvalidOperationException>(() => refresh);
        AssertBusy(fixture.ViewModel, false);

        fixture.StoreError = null;
        inventory = fixture.AddInventory();
        refresh = fixture.ViewModel.RefreshAsync();
        inventory.SetResult([]);
        await refresh;
        AssertBusy(fixture.ViewModel, false);
    }

    [Fact]
    public async Task RestartUsesTheChosenSessionAndNamesItInTheConfirmation()
    {
        var fixture = new Fixture();
        fixture.Dialogs.DismissMessage.SetResult();
        fixture.AddInventory().SetResult([]);

        await fixture.ViewModel.RestartSessionCommand.ExecuteAsync(null);

        Assert.Equal(1, fixture.RestartCalls);
        Assert.Contains("chosen", fixture.Dialogs.LastConfirmation);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RestartDoesNotMutateAfterCancellationOrSessionChange(bool cancel)
    {
        var fixture = new Fixture { CancelChoice = cancel };
        fixture.Dialogs.DismissMessage.SetResult();
        if (!cancel) fixture.Dialogs.OnConfirm = () => fixture.Changed = true;

        await fixture.ViewModel.RestartSessionCommand.ExecuteAsync(null);

        Assert.Equal(0, fixture.RestartCalls);
        Assert.Equal(cancel ? 0 : 1, fixture.Dialogs.ConfirmCount);
    }

    private static void AssertBusy(ComposeViewModel viewModel, bool expected)
    {
        Assert.Equal(expected, viewModel.IsBusy);
        Assert.Equal(!expected, viewModel.RefreshCommand.CanExecute(null));
        Assert.Equal(!expected, viewModel.ManageServicesCommand.CanExecute(null));
    }

    /// <summary>
    /// Supplies a Compose view model with controllable async services for busy-state tests.
    /// </summary>
    private sealed class Fixture
    {
        private readonly Queue<TaskCompletionSource<IReadOnlyList<ContainerInfo>>> _inventories = new();
        public ComposeViewModel ViewModel { get; }
        public DialogService Dialogs { get; } = new();
        public WslcSessionContext Context { get; } = new();
        public ComposeNetworkSupervisorTests.Fixture Compose { get; } = new();
        public Exception? StoreError { get; set; }
        public bool CancelChoice { get; set; }
        public bool Changed { get; set; }
        public List<ComposeProject> Projects { get; } = [];
        public int RestartCalls { get; private set; }
        public List<bool> BusyChanges { get; } = [];
        public List<bool> RefreshAvailability { get; } = [];
        public List<bool> ManageAvailability { get; } = [];

        public Fixture()
        {
            var wslc = NetworkTestProxy.Create<IWslcService>((method, _) => method.Name switch
            {
                nameof(IWslcService.ListContainersAsync) => _inventories.Dequeue().Task,
                nameof(IWslcService.RestartSessionAsync) => Restart(),
                _ => throw new NotSupportedException(method.Name),
            });
            var store = NetworkTestProxy.Create<IComposeProjectStore>((method, _) => method.Name switch
            {
                nameof(IComposeProjectStore.GetAll) => StoreError is { } error
                    ? throw error : Projects.ToArray(),
                _ => throw new NotSupportedException(method.Name),
            });
            var selector = NetworkTestProxy.Create<IWslcSessionSelectionService>((method, _) => method.Name switch
            {
                nameof(IWslcSessionSelectionService.ChooseActiveAsync) => Task.FromResult<WslcSessionSelection?>(
                    CancelChoice ? null : new(new("chosen"), "engine", new WslcSessionInfo { Name = "chosen", ID = 1, CreatorPid = 1 }, "chosen")),
                nameof(IWslcSessionSelectionService.VerifyAsync) => Changed
                    ? Task.FromException(new InvalidOperationException("changed")) : Task.CompletedTask,
                nameof(IWslcSessionSelectionService.CreateClient) => wslc,
                _ => throw new NotSupportedException(method.Name),
            });
            ViewModel = new ComposeViewModel(store, Compose.Supervisor, wslc, Dialogs, Context,
                sessionSelection: selector);
            ViewModel.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(ComposeViewModel.IsBusy))
                    BusyChanges.Add(ViewModel.IsBusy);
            };
            ViewModel.RefreshCommand.CanExecuteChanged += (_, _) =>
                RefreshAvailability.Add(ViewModel.RefreshCommand.CanExecute(null));
            ViewModel.ManageServicesCommand.CanExecuteChanged += (_, _) =>
                ManageAvailability.Add(ViewModel.ManageServicesCommand.CanExecute(null));
        }

        public TaskCompletionSource<IReadOnlyList<ContainerInfo>> AddInventory()
        {
            var inventory = new TaskCompletionSource<IReadOnlyList<ContainerInfo>>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            _inventories.Enqueue(inventory);
            return inventory;
        }

        private Task<CommandResult> Restart()
        {
            RestartCalls++;
            return Task.FromResult(new CommandResult { ExitCode = 1, StandardError = "Controlled restart failure." });
        }
    }
}
