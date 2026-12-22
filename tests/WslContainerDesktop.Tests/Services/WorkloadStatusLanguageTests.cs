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
using System.Xml.Linq;
using WslContainerDesktop.Models;
using WslContainerDesktop.Services;
using WslContainerDesktop.ViewModels;
using Xunit;

namespace WslContainerDesktop.Tests.Services;

internal sealed class WorkloadResourceScope : IDisposable
{
    public WorkloadResourceScope()
    {
        var strings = Path.Combine(I18nResourceTests.SourceDirectory(), "Strings");
        Dictionary<string, string> Read(string locale) =>
            XDocument.Load(Path.Combine(strings, locale, "Resources.resw")).Root!.Elements("data")
                .ToDictionary(element => element.Attribute("name")!.Value,
                    element => element.Element("value")!.Value, StringComparer.Ordinal);
        var english = Read("en-US");
        var chinese = Read("zh-Hans");
        var displayKeys = new[] { "Workload_Text_Ready_5fa7aa" };
        UiText.Configure((key, args) => string.Format(
                (UiText.LanguageTag == "zh-Hans" ? chinese : english)[key], args),
            displayKeys.Select(key => (key, english[key], chinese[key])));
        UiText.SetLanguage("en-US");
    }

    public void Dispose()
    {
        UiText.Configure(null);
        UiText.SetLanguage("en-US");
    }
}

[Collection("UiText")]
public sealed class WorkloadStatusLanguageTests
{
    [Fact]
    public void ComposeInventoryReprojectsWordingWithoutTranslatingRawErrorsOrWarnings()
    {
        using var resources = new WorkloadResourceScope();
        string Render() => ComposeStatusText.Inventory(2, false, false, "Ready", ["Ready", "project/service: engine output"]);

        Assert.Equal("2 project(s) Container status unavailable: Ready Network attention: Ready; project/service: engine output", Render());
        UiText.SetLanguage("zh-Hans");
        Assert.Equal("2 个项目 容器状态不可用：Ready 网络需要注意：Ready; project/service: engine output", Render());
        Assert.Contains("会话已更改", ComposeStatusText.Inventory(0, false, true, null, []));
        Assert.Contains("无法读取部分项目会话", ComposeStatusText.Inventory(0, true, false, null, []));
        UiText.SetLanguage("en-US");
        Assert.Equal("2 project(s) Container status unavailable: Ready Network attention: Ready; project/service: engine output", Render());
    }

    [Theory]
    [InlineData(ComposeLifecycleOperation.Up, "Applying selected services in \"Ready\"…", "正在应用“Ready”中选定的服务…",
        "Applied selected services in \"Ready\" — 2 instance(s) started.", "已应用“Ready”中选定的服务，启动了 2 个实例。")]
    [InlineData(ComposeLifecycleOperation.Restart, "Restarting selected services in \"Ready\"…", "正在重新启动“Ready”中选定的服务…",
        "Restarted selected services in \"Ready\" — 2 instance(s) started.", "已重新启动“Ready”中选定的服务，启动了 2 个实例。")]
    [InlineData(ComposeLifecycleOperation.Stop, "Stopping selected services in \"Ready\"…", "正在停止“Ready”中选定的服务…",
        "Stopped selected services in \"Ready\".", "已停止“Ready”中选定的服务。")]
    [InlineData(ComposeLifecycleOperation.Down, "Removing selected service containers in \"Ready\"…", "正在移除“Ready”中选定的服务容器…",
        "Removed selected service containers in \"Ready\".", "已移除“Ready”中选定的服务容器。")]
    public void ComposeServiceMessagesReprojectWholeSentences(
        ComposeLifecycleOperation operation, string progressEn, string progressZh, string resultEn, string resultZh)
    {
        using var resources = new WorkloadResourceScope();
        Assert.Equal(progressEn, ComposeStatusText.ServiceProgress(operation, "Ready"));
        Assert.Equal(resultEn, ComposeStatusText.ServiceResult(operation, "Ready", true, 2));
        UiText.SetLanguage("zh-Hans");
        Assert.Equal(progressZh, ComposeStatusText.ServiceProgress(operation, "Ready"));
        Assert.Equal(resultZh, ComposeStatusText.ServiceResult(operation, "Ready", true, 2));
        Assert.Contains("未完成", ComposeStatusText.ServiceResult(operation, "Ready", false, 2));
        UiText.SetLanguage("en-US");
        Assert.Equal(resultEn, ComposeStatusText.ServiceResult(operation, "Ready", true, 2));
        Assert.Contains("incomplete", ComposeStatusText.ServiceResult(operation, "Ready", false, 2));
    }

    [Fact]
    public void ComposeReviewDistinguishesNoAuthorizationFromPossiblePartialChanges()
    {
        using var resources = new WorkloadResourceScope();
        var declined = new ComposeReviewOutcome { Kind = ComposeReviewOutcomeKind.Cancelled, Message = "raw" };
        var interrupted = new ComposeReviewOutcome
        {
            Kind = ComposeReviewOutcomeKind.Cancelled, Message = "raw", PreparationOrExecutionMayBePartial = true,
        };
        var executing = new ComposeReviewOutcome
        {
            Kind = ComposeReviewOutcomeKind.Cancelled, Message = "raw", Execution = new() { IsCancelled = true },
        };
        var failed = new ComposeReviewOutcome
        {
            Kind = ComposeReviewOutcomeKind.PartialFailure, Message = "raw", PreparationOrExecutionMayBePartial = true,
        };

        Assert.Contains("No new apply was authorized", ComposeStatusText.Review(declined));
        Assert.Contains("may have completed partially", ComposeStatusText.Review(interrupted));
        Assert.Contains("refresh actual state", ComposeStatusText.Review(executing));
        Assert.Contains("Technical values withheld", ComposeStatusText.Review(failed));
        UiText.SetLanguage("zh-Hans");
        Assert.Contains("未授权", ComposeStatusText.Review(declined));
        Assert.Contains("可能已部分完成", ComposeStatusText.Review(interrupted));
        Assert.Contains("刷新实际状态", ComposeStatusText.Review(executing));
        Assert.Contains("技术细节已隐藏", ComposeStatusText.Review(failed));
        UiText.SetLanguage("en-US");
        Assert.Contains("No new apply was authorized", ComposeStatusText.Review(declined));
    }

    [Fact]
    public async Task DeploymentAdjustmentLocalizesNotesWithoutChangingRawNamesOrAssistantSummary()
    {
        using var resources = new WorkloadResourceScope();
        var engine = NetworkTestProxy.Create<IWslcService>((method, _) => method.Name switch
        {
            nameof(IWslcService.ListContainersAsync) => Task.FromResult<IReadOnlyList<ContainerInfo>>(
                [new() { Name = "Ready", Ports = [new() { HostPort = 8080, ContainerPort = 80 }] }]),
            nameof(IWslcService.ListVolumesAsync) => Task.FromResult<IReadOnlyList<VolumeInfo>>([]),
            _ => throw new InvalidOperationException(method.Name),
        });
        var options = new RunContainerOptions
        {
            Image = "image", Name = "Ready", PortMappings = ["8080:80"], Volumes = ["Ready:/data"],
        };
        var adjustment = await new DeploymentConflictResolver(engine).ResolveAsync(options);
        const string englishDetails = "named \"Ready-2\" because \"Ready\" is in use; published on host port 8081 instead of 8080; using its own volume Ready-2 so it cannot write over existing data";
        Assert.Equal("Deployed alongside what was already running: " + englishDetails + ".", adjustment.Summary);
        const string englishDisplay = "The container name is \"Ready-2\" because \"Ready\" is in use. The host port is 8081 instead of 8080. A separate volume Ready-2 prevents overwriting existing data.";
        Assert.Equal("A new deployment would run alongside what is already running. " + englishDisplay, adjustment.DisplayPlan);
        UiText.SetLanguage("zh-Hans");
        const string chineseDisplay = "由于“Ready”已在使用，容器名为“Ready-2”。 主机端口为 8081，而不是 8080。 独立数据卷 Ready-2 可防止覆盖现有数据。";
        Assert.Equal("新部署将与现有部署并行运行。 " + chineseDisplay, adjustment.DisplayPlan);
        Assert.Equal("已与现有部署并行部署。 " + chineseDisplay, adjustment.DisplaySummary);
        Assert.Equal("Deployed alongside what was already running: " + englishDetails + ".", adjustment.Summary);
        var serialized = System.Text.Json.JsonSerializer.Serialize(adjustment);
        Assert.DoesNotContain("DisplaySummary", serialized);
        Assert.DoesNotContain("DisplayPlan", serialized);
        UiText.SetLanguage("en-US");
        Assert.Equal("Deployed alongside what was already running. " + englishDisplay, adjustment.DisplaySummary);
    }
}
#endif
