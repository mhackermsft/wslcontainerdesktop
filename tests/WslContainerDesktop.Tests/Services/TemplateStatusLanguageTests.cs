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

[Collection("UiText")]
public sealed class TemplateStatusLanguageTests : IDisposable
{
    private readonly Dictionary<string, string> _english;
    private readonly Dictionary<string, string> _chinese;

    public TemplateStatusLanguageTests()
    {
        var strings = Path.Combine(I18nResourceTests.SourceDirectory(), "Strings");
        Dictionary<string, string> Read(string locale) =>
            XDocument.Load(Path.Combine(strings, locale, "Resources.resw")).Root!.Elements("data")
                .ToDictionary(element => element.Attribute("name")!.Value,
                    element => element.Element("value")!.Value, StringComparer.Ordinal);

        _english = Read("en-US");
        _chinese = Read("zh-Hans");
        var displayKeys = new[] { "Common_Text0325", "Common_Text0378", "Workload_Text_Launch_failed_1755d5" };
        UiText.Configure((key, args) => string.Format(
                (UiText.LanguageTag == "zh-Hans" ? _chinese : _english)[key], args),
            displayKeys.Select(key => (key, _english[key], _chinese[key])));
        UiText.SetLanguage("en-US");
    }

    [Theory]
    [InlineData("en-US", "zh-Hans")]
    [InlineData("zh-Hans", "en-US")]
    public void ContainerLaunchReprojectsBuiltInNameAndNoteInBothDirections(string first, string second)
    {
        var template = new StackTemplate
        {
            Id = "cosmos", Name = "Cosmos DB emulator", Category = "Azure", Description = "",
            Note = "Default credentials: user \"postgres\", password \"postgres\".",
            IsLaunching = true,
        };
        var status = new TemplateStatusMessage();
        var changes = new List<string?>();
        status.PropertyChanged += (_, args) => changes.Add(args.PropertyName);
        UiText.SetLanguage(first);
        status.ShowContainerStarted(template, "database-2");

        string Expected(string language) => language == "en-US"
            ? "Cosmos DB emulator started as \"database-2\". See it in the Containers view. Default credentials: user \"postgres\", password \"postgres\"."
            : "Cosmos DB 模拟器 已以“database-2”启动。可在“容器”页面查看。 默认凭据：用户名“postgres”，密码“postgres”。";

        Assert.Equal(Expected(first), status.Text);
        UiText.SetLanguage(second);
        status.RefreshLanguage();
        Assert.Equal(Expected(second), status.Text);
        UiText.SetLanguage(first);
        status.RefreshLanguage();
        Assert.Equal(Expected(first), status.Text);
        Assert.Equal(3, changes.Count(name => name == nameof(TemplateStatusMessage.Text)));
        Assert.True(template.IsLaunching);
        Assert.Equal("Cosmos DB emulator", template.Name);
        Assert.Equal("Default credentials: user \"postgres\", password \"postgres\".", template.Note);
    }

    [Theory]
    [InlineData("en-US", "zh-Hans")]
    [InlineData("zh-Hans", "en-US")]
    public void AzureSqlCardAndLaunchStatusUseKeysAndPreserveDeploymentName(string first, string second)
    {
        var catalog = new TemplateCatalog(NetworkTestProxy.Create<IUserTemplateStore>((method, _) => method.Name switch
        {
            "get_Templates" => new List<StackTemplate>(),
            "add_Changed" or "remove_Changed" => null,
            _ => throw new InvalidOperationException(method.Name),
        }));
        var template = Assert.Single(catalog.Templates, item => item.Id == "azuresqldb");
        template.IsLaunching = true;
        var status = new TemplateStatusMessage();
        UiText.SetLanguage(first);
        status.ShowContainerStarted(template, "azuresqldb-2");

        void AssertLanguage(string language)
        {
            var resources = language == "en-US" ? _english : _chinese;
            Assert.Equal(resources["Template_AzureSqlDb_Name"], template.DisplayName);
            Assert.Equal(resources["Template_AzureSqlDb_Description"], template.DisplayDescription);
            Assert.Equal(resources["Template_AzureSqlDb_Note"], template.DisplayNote);
            Assert.Contains(resources["Template_AzureSqlDb_Note"], status.Text);
            Assert.Contains("azuresqldb-2", status.Text);
            Assert.True(template.IsLaunching);
        }

        AssertLanguage(first);
        UiText.SetLanguage(second);
        template.RefreshLanguage();
        status.RefreshLanguage();
        AssertLanguage(second);
        UiText.SetLanguage(first);
        template.RefreshLanguage();
        status.RefreshLanguage();
        AssertLanguage(first);

        template.Source = TemplateSource.User;
        template.Name = "User name";
        template.Description = "User description";
        template.Note = "User note";
        Assert.Equal("User name", template.DisplayName);
        Assert.Equal("User description", template.DisplayDescription);
        Assert.Equal("User note", template.DisplayNote);
    }

    [Theory]
    [InlineData(TemplateSource.User)]
    [InlineData(TemplateSource.Imported)]
    public void UserAuthoredNameNoteAndDeploymentNameAreNeverTranslatedOrTrimmed(TemplateSource source)
    {
        var template = new StackTemplate
        {
            Id = "custom", Name = "Cosmos DB emulator", Category = "Custom", Description = "",
            Note = "Default credentials: user \"postgres\", password \"postgres\".  ",
            Source = source,
        };
        var status = new TemplateStatusMessage();
        status.ShowContainerStarted(template, "Cosmos DB emulator");
        template.Name = "Edited later";
        template.Note = "Edited later";
        template.Source = TemplateSource.BuiltIn;
        UiText.SetLanguage("zh-Hans");
        status.RefreshLanguage();

        Assert.Equal(
            "Cosmos DB emulator 已以“Cosmos DB emulator”启动。可在“容器”页面查看。 Default credentials: user \"postgres\", password \"postgres\".  ",
            status.Text);
        UiText.SetLanguage("en-US");
        status.RefreshLanguage();
        Assert.Equal(
            "Cosmos DB emulator started as \"Cosmos DB emulator\". See it in the Containers view. Default credentials: user \"postgres\", password \"postgres\".  ",
            status.Text);
    }

    [Fact]
    public void ContainerLaunchWithoutRenamingOrNoteDoesNotAddExtraText()
    {
        var template = new StackTemplate
        {
            Id = "custom", Name = "Refresh", Category = "Custom", Description = "", Source = TemplateSource.User,
        };
        var status = new TemplateStatusMessage();
        status.ShowContainerStarted(template, null);
        Assert.Equal("Refresh started. See it in the Containers view.", status.Text);
        UiText.SetLanguage("zh-Hans");
        status.RefreshLanguage();
        Assert.Equal("Refresh 已启动。可在“容器”页面查看。", status.Text);
    }

    [Theory]
    [InlineData("launched", "Refresh launched. See it in the Containers view.",
        "Refresh 已启动。可在“容器”页面查看。")]
    [InlineData("reused", "Refresh launched using the existing \"my-runtime\" runtime.",
        "Refresh 已使用现有“my-runtime”运行时启动。")]
    [InlineData("ready", "Refresh is ready with model:v1.",
        "Refresh 已就绪，模型为 model:v1。")]
    [InlineData("ready-gpu", "Refresh is ready with model:v1 using your GPU.",
        "Refresh 已就绪，模型为 model:v1，并使用 GPU。")]
    [InlineData("no-model", "Refresh launched without a model. Add one from the web UI before chatting.",
        "Refresh 已启动，尚无模型。开始对话前请在网页界面中添加模型。")]
    [InlineData("no-model-gpu", "Refresh launched without a model using your GPU. Add one from the web UI before chatting.",
        "Refresh 已使用 GPU 启动，尚无模型。开始对话前请在网页界面中添加模型。")]
    public void ComposeOutcomesReprojectWholeSentencesAndPreserveUserNotes(
        string outcome, string english, string chinese)
    {
        const string note = "Credentials: Refresh.  ";
        var template = new StackTemplate
        {
            Id = "custom", Name = "Refresh", Category = "Custom", Description = "", Note = note,
            Source = TemplateSource.User,
        };
        var status = new TemplateStatusMessage();
        switch (outcome)
        {
            case "launched": status.ShowComposeLaunched(template); break;
            case "reused": status.ShowComposeReused(template, "my-runtime"); break;
            case "ready": status.ShowComposeModelReady(template, "model:v1", false); break;
            case "ready-gpu": status.ShowComposeModelReady(template, "model:v1", true); break;
            case "no-model": status.ShowComposeWithoutModel(template, false); break;
            case "no-model-gpu": status.ShowComposeWithoutModel(template, true); break;
            default: throw new InvalidOperationException(outcome);
        }

        Assert.Equal(english + " " + note, status.Text);
        UiText.SetLanguage("zh-Hans");
        status.RefreshLanguage();
        Assert.Equal(chinese + " " + note, status.Text);
        UiText.SetLanguage("en-US");
        status.RefreshLanguage();
        Assert.Equal(english + " " + note, status.Text);
    }

    [Fact]
    public void RawErrorsAndExportNamesSurviveLanguageChanges()
    {
        var status = new TemplateStatusMessage();
        status.ShowRaw("Launch failed");
        UiText.SetLanguage("zh-Hans");
        status.RefreshLanguage();
        Assert.Equal("Launch failed", status.Text);

        var template = new StackTemplate
        {
            Id = "custom", Name = "Cosmos DB emulator", Category = "Custom", Description = "",
            Source = TemplateSource.User,
        };
        status.ShowExportedTemplate(template, "Launch failed.json");
        template.Name = "Edited later";
        Assert.Equal("已将“Cosmos DB emulator”导出到 Launch failed.json。", status.Text);
        UiText.SetLanguage("en-US");
        status.RefreshLanguage();
        Assert.Equal("Exported \"Cosmos DB emulator\" to Launch failed.json.", status.Text);
        status.ShowExportedAll("Launch failed.json");
        UiText.SetLanguage("zh-Hans");
        status.RefreshLanguage();
        Assert.Equal("已将自定义模板导出到 Launch failed.json。", status.Text);
    }

    [Fact]
    public void EditorAndRemovalStatusesKeepInputsWhileLocalizingTheDefaultSession()
    {
        var status = new TemplateStatusMessage();
        const string name = "Cosmos DB emulator";
        status.Show(() => UiText.Get("Template_Status_Created", "Created: \"{0}\".", name));
        UiText.SetLanguage("zh-Hans");
        status.RefreshLanguage();
        Assert.Equal("已创建模板“Cosmos DB emulator”。", status.Text);
        UiText.SetLanguage("en-US");
        status.RefreshLanguage();
        Assert.Equal("Created: \"Cosmos DB emulator\".", status.Text);

        status.Show(() => UiText.Get("Template_RemovedWithCleanup",
            "{0} removed with the requested volume cleanup.",
            TemplateStatusMessage.DeploymentLabel("db", "Cosmos DB emulator", true)));
        UiText.SetLanguage("zh-Hans");
        status.RefreshLanguage();
        Assert.Equal("已移除 db · 默认 CLI 会话 并完成所请求的卷清理。", status.Text);
        Assert.Equal("db · Cosmos DB emulator",
            TemplateStatusMessage.DeploymentLabel("db", "Cosmos DB emulator", false));
        UiText.SetLanguage("en-US");
        status.RefreshLanguage();
        Assert.Equal("db · Default CLI session removed with the requested volume cleanup.", status.Text);
    }

    public void Dispose()
    {
        UiText.Configure(null);
        UiText.SetLanguage("en-US");
    }
}
#endif
