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
using WslContainerDesktop.Models;
using WslContainerDesktop.Helpers;
using System.Globalization;
using System.Text.Json;
using Xunit;

namespace WslContainerDesktop.Tests.Services;

public sealed class LanguageSwitchTests
{
    [Theory]
    [InlineData(null, "zh-CN", "zh-Hans")]
    [InlineData("", "zh-CN", "zh-Hans")]
    [InlineData("   ", "en-GB", "en-US")]
    [InlineData("invalid", "zh-SG", "zh-Hans")]
    [InlineData("", "de-DE", "en-US")]
    [InlineData("", "zh-Hant", "en-US")]
    [InlineData("en-US", "zh-CN", "en-US")]
    [InlineData("zh-Hans", "en-US", "zh-Hans")]
    public void NativeWriterOnlyReceivesEffectiveSupportedTags(string? preference, string system, string expected)
    {
        string? written = null;
        var effective = AppLanguage.Apply(preference, [system], tag =>
        {
            Assert.False(string.IsNullOrWhiteSpace(tag));
            Assert.Equal(tag, AppLanguage.Normalize(tag));
            written = tag;
        });
        Assert.Equal(expected, effective);
        Assert.Equal(expected, written);
    }

    [Fact]
    public void ReturningToSystemAndRelaunchingIgnorePreviousApplicationOverride()
    {
        var written = new List<string>();
        AppLanguage.Apply("en-US", ["zh-CN"], written.Add);
        AppLanguage.Apply(AppLanguage.SystemDefault, ["zh-CN"], written.Add);
        AppLanguage.Apply(AppLanguage.SystemDefault, ["zh-CN"], written.Add);
        Assert.Equal(new[] { "en-US", "zh-Hans", "zh-Hans" }, written);
        Assert.Equal("", AppLanguage.SystemDefault);
    }

    [Fact]
    public void UnsupportedOrEmptySystemListsHaveAnExplicitNonemptyFallback()
    {
        Assert.Equal("en-US", AppLanguage.Resolve("", []));
        Assert.Equal("zh-Hans", AppLanguage.Resolve("", ["fr-FR", "zh-CN", "en-US"]));
    }
}

[CollectionDefinition("UiText", DisableParallelization = true)]
public sealed class UiTextCollection;

[Collection("UiText")]
public sealed class DisplayTranslationTests : IDisposable
{
    private readonly Dictionary<string, string> _resources = new()
    {
        ["Test_Progress"] = "已下载 {0}%，镜像 {1}。",
        ["Test_Label"] = "刷新",
        ["Test_Repeated"] = "{0} 已结束；{0} 已停止。",
        ["Test_Outcome"] = "{0} 个{1}（{2}）",
        ["Template_LaunchAccessibleName"] = "启动 {0}",
        ["Template_LaunchingAccessibleName"] = "正在启动 {0}",
        ["Template_Icon_Folder"] = "文件夹",
        ["Template_Icon_Custom"] = "自定义图标",
        ["Common_Text0323"] = "数据库",
        ["Common_Text0332"] = "Web 与工具",
        ["Common_Text0342"] = "开发人员",
        ["Common_Text0385"] = "堆栈",
        ["Activity_SourceEvent"] = "{0} {1}：{2}",
        ["Activity_SourceEventWithoutActor"] = "{0} {1}",
        ["Activity_HealthHealthy"] = "{0} 状态正常",
        ["Activity_HealthUnhealthy"] = "{0} 状态异常",
        ["Activity_HealthStarting"] = "{0} 正在启动",
        ["Activity_HealthStatus"] = "{0} 健康状态：{1}",
    };

    public DisplayTranslationTests() => UiText.Configure((key, args) => string.Format(_resources[key], args),
    [
        ("Test_Progress", "{0}% downloaded for image {1}.", "已下载 {0}%，镜像 {1}。"),
        ("Test_Label", "Refresh", "刷新"),
        ("Test_Repeated", "{0} finished; {0} stopped.", "{0} 已结束；{0} 已停止。"),
        ("Test_Outcome", "{0} {1} ({2})", "{0} 个{1}（{2}）"),
        ("Test_Button.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name", "Restart", "重启"),
        ("Template_LaunchAccessibleName", "Launch {0}", "启动 {0}"),
        ("Template_LaunchingAccessibleName", "Launching {0}", "正在启动 {0}"),
    ]);

    [Fact]
    public void ActivityTimestampUsesEffectiveCultureWithoutChangingInstantOrThreadCulture()
    {
        var oldCulture = CultureInfo.CurrentCulture;
        var oldUiCulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
            var entry = new ActivityEvent { Timestamp = new DateTimeOffset(2026, 12, 1, 21, 34, 56, TimeSpan.Zero) };
            var evidence = JsonSerializer.Serialize(entry);
            foreach (var tag in new[] { "en-US", "zh-Hans", "fr-FR" })
            {
                UiText.SetLanguage(tag);
                Assert.Equal(entry.Timestamp.ToLocalTime().ToString("G", CultureInfo.GetCultureInfo(tag)),
                    entry.TimestampLabel);
                foreach (var format in new[] { "g", "t", "T" })
                    Assert.Equal(entry.Timestamp.ToLocalTime().ToString(format, CultureInfo.GetCultureInfo(tag)),
                        UiText.FormatLocalTime(entry.Timestamp, format));
                Assert.Equal(evidence, JsonSerializer.Serialize(entry));
                Assert.Equal("en-US", CultureInfo.CurrentCulture.Name);
                Assert.Equal("en-US", CultureInfo.CurrentUICulture.Name);
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = oldCulture;
            CultureInfo.CurrentUICulture = oldUiCulture;
        }
    }

    [Fact]
    public void DisplayProjectionPreservesParametersAndCanSwitchBack()
    {
        var original = "42% downloaded for image ghcr.io/example/model:latest.";
        var translated = UiText.Translate(original);
        Assert.Equal("已下载 42%，镜像 ghcr.io/example/model:latest。", translated);
        _resources["Test_Progress"] = "{0}% downloaded for image {1}.";
        Assert.Equal(original, UiText.Translate(translated));
    }

    [Theory]
    [InlineData("volume", "mount", "data", null, "volume mount：data", "volume mount: data")]
    [InlineData("image", "prune", "", null, "image prune", "image prune")]
    [InlineData("container", "exec_start: sh -c exit 7", "abc123", "Refresh", "container exec_start：Refresh", "container exec_start: Refresh")]
    [InlineData("container", "health_status: unhealthy", "abc123", "Refresh", "Refresh 状态异常", "Refresh is unhealthy")]
    public void EngineEventDisplaySwitchesLanguagesWithoutTranslatingProtocolOrChangingEvidence(
        string type, string action, string id, string? name, string chinese, string english)
    {
        Assert.True(WslcEventParser.TryParseLine(
            WslcEventParserTests.EventLine(type, action, id, name is null ? null : new() { ["name"] = name }), out var evt));
        var entry = EngineEventActivity.ToActivityEvent(evt);
        var evidence = JsonSerializer.Serialize(entry);
        UiText.SetLanguage("zh-Hans");
        Assert.Equal(chinese, entry.DisplayTitle);
        Assert.Equal(entry.Detail, entry.DisplayDetail);

        _resources["Activity_SourceEvent"] = "{0} {1}: {2}";
        _resources["Activity_HealthUnhealthy"] = "{0} is unhealthy";
        UiText.SetLanguage("en-US");
        Assert.Equal(english, entry.DisplayTitle);
        Assert.Equal(evidence, JsonSerializer.Serialize(entry));
    }

    [Fact]
    public void UnknownExternalTextIsPreservedAndRepeatedArgumentsMustAgree()
    {
        Assert.Equal("stderr: image not found", UiText.Translate("stderr: image not found"));
        Assert.Equal("one finished; two stopped.", UiText.Translate("one finished; two stopped."));
        Assert.Equal("one 已结束；one 已停止。", UiText.Translate("one finished; one stopped."));
        Assert.Equal("刷新", UiText.Translate("Refresh"));
    }

    [Fact]
    public void PositionalOnlyFormatsCannotCaptureUnknownErrors()
    {
        const string error = "stderr: invalid response (HTTP 502)";
        Assert.Equal(error, UiText.Translate(error));
        Assert.Equal("2 个容器（已停止）", UiText.Get("Test_Outcome", "{0} {1} ({2})", 2, "容器", "已停止"));
    }

    [Fact]
    public void AttachedPropertyLabelsUseExactKeysInBothLocales()
    {
        UiText.SetLanguage("zh-Hans");
        Assert.Equal("重启", UiText.Translate("Restart"));
        UiText.SetLanguage("en-US");
        Assert.Equal("Restart", UiText.Translate("重启"));
    }

    [Fact]
    public void LocalizedPreviewFieldsDoNotChangeTheSerializedEvidence()
    {
        var setting = new ComposeCompatibilitySetting("Refresh", "image",
            ComposeSettingDisposition.Supported, "nginx:latest", "external explanation", "compose.yaml");
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(setting));
        Assert.Equal("Refresh", json.RootElement.GetProperty("Service").GetString());
        Assert.Equal("nginx:latest", json.RootElement.GetProperty("EffectiveValue").GetString());
        Assert.Equal("external explanation", json.RootElement.GetProperty("Explanation").GetString());
        Assert.False(json.RootElement.TryGetProperty("DisplaySummary", out _));
        Assert.False(json.RootElement.TryGetProperty("DisplayDetail", out _));
    }

    [Fact]
    public void TemplateIconNamesFollowLanguageWithoutChangingTheirGlyphs()
    {
        var folder = TemplateIconPalette.WithSelected("\uE8B7").Single(choice => choice.Glyph == "\uE8B7");
        var custom = TemplateIconPalette.WithSelected("\uF123").First();
        UiText.SetLanguage("zh-Hans");
        Assert.Equal("文件夹", folder.AccessibleName);
        Assert.Equal("自定义图标", custom.AccessibleName);

        _resources["Template_Icon_Folder"] = "Folder";
        _resources["Template_Icon_Custom"] = "Custom icon";
        UiText.SetLanguage("en-US");
        Assert.Equal("Folder", folder.AccessibleName);
        Assert.Equal("Custom icon", custom.AccessibleName);
        Assert.Equal("\uE8B7", folder.Glyph);
        Assert.Equal("\uF123", custom.Glyph);
    }

#if WINDOWS
    [Theory]
    [InlineData("Databases", "数据库", "Common_Text0323")]
    [InlineData("Web & tools", "Web 与工具", "Common_Text0332")]
    [InlineData("Developer", "开发人员", "Common_Text0342")]
    [InlineData("Stacks", "堆栈", "Common_Text0385")]
    public void BuiltInTemplateCategoriesLocalizeWithoutChangingUserCategories(
        string category, string translated, string key)
    {
        var template = new StackTemplate
        {
            Id = "example", Name = "Example", Category = category, Description = "",
            Source = TemplateSource.BuiltIn,
        };
        UiText.SetLanguage("zh-Hans");
        Assert.Equal(translated, template.DisplayCategory);
        template.Source = TemplateSource.User;
        Assert.Equal(category, template.DisplayCategory);
        template.Source = TemplateSource.BuiltIn;
        _resources[key] = category;
        UiText.SetLanguage("en-US");
        Assert.Equal(category, template.DisplayCategory);
        Assert.Equal(category, template.Category);
    }

    [Fact]
    public void TemplateLaunchNameFollowsLanguageAndBusyStateWithoutChangingUserData()
    {
        var template = new StackTemplate
        {
            Id = "custom",
            Name = "Refresh",
            Category = "Custom",
            Description = "User description",
            Source = TemplateSource.User,
        };
        var changed = new List<string?>();
        template.PropertyChanged += (_, args) => changed.Add(args.PropertyName);
        UiText.SetLanguage("zh-Hans");
        Assert.Equal("启动 Refresh", template.LaunchAccessibleName);

        template.IsLaunching = true;
        Assert.Equal("正在启动 Refresh", template.LaunchAccessibleName);
        Assert.Contains(nameof(StackTemplate.LaunchAccessibleName), changed);
        changed.Clear();
        _resources["Template_LaunchAccessibleName"] = "Launch {0}";
        _resources["Template_LaunchingAccessibleName"] = "Launching {0}";
        UiText.SetLanguage("en-US");
        template.RefreshLanguage();
        Assert.Equal("Launching Refresh", template.LaunchAccessibleName);
        Assert.True(template.IsLaunching);
        Assert.Contains(nameof(StackTemplate.LaunchAccessibleName), changed);

        template.IsLaunching = false;
        Assert.Equal("Launch Refresh", template.LaunchAccessibleName);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(template));
        Assert.Equal("Refresh", json.RootElement.GetProperty("Name").GetString());
        Assert.False(json.RootElement.TryGetProperty("LaunchAccessibleName", out _));
    }
#endif

    public void Dispose()
    {
        UiText.Configure(null);
        UiText.SetLanguage("en-US");
    }
}
