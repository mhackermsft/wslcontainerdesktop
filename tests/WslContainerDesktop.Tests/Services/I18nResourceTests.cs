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

using System.Xml.Linq;
using System.Text.RegularExpressions;
using WslContainerDesktop.Helpers;
using WslContainerDesktop.Services;
using Xunit;

namespace WslContainerDesktop.Tests.Services;

public sealed class I18nResourceTests
{
    [Theory]
    [InlineData("en-US", "AI assistant & diagnostics")]
    [InlineData("zh-Hans", "AI 助手与诊断")]
    public void AiSettingsHeadingAndGuidanceUseTheLocalizedSectionName(string locale, string heading)
    {
        var source = SourceDirectory();
        var page = XDocument.Load(Path.Combine(source, "Views", "SettingsPage.xaml"));
        var xaml = XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
        var localization = XNamespace.Get("using:WslContainerDesktop.Helpers");
        var control = Assert.Single(page.Descendants(), element =>
            (string?)element.Attribute(xaml + "Uid") == "Settings_Ai_Header");
        Assert.Equal("TextBlock", control.Name.LocalName);
        Assert.Equal("Settings_Ai_Header", (string?)control.Attribute(localization + "Localization.Uid"));

        var resources = XDocument.Load(Path.Combine(source, "Strings", locale, "Resources.resw"))
            .Root!.Elements("data").ToDictionary(element => element.Attribute("name")!.Value,
                element => element.Element("value")!.Value, StringComparer.Ordinal);
        Assert.Equal(heading, resources["Settings_Ai_Header.Text"]);
        foreach (var key in new[] { "Common_Text0196", "Common_Text0197",
                                   "Common_Complete0049", "Common_Complete0051", "Common_Complete0053" })
            Assert.Contains(heading, resources[key], StringComparison.Ordinal);
    }

    [Fact]
    public void ExistingCopilotCliUsesOneExplicitActionWithoutCandidatePicker()
    {
        var page = XDocument.Load(Path.Combine(SourceDirectory(), "Views", "SettingsPage.xaml"));
        var button = Assert.Single(page.Descendants(), element =>
            (string?)element.Attribute("AutomationProperties.AutomationId") == "UseExistingCopilotCliButton");
        Assert.Equal("UseExistingCopilotCli_Click", (string?)button.Attribute("Click"));
        Assert.DoesNotContain(page.Descendants(), element =>
            (string?)element.Attribute("AutomationProperties.AutomationId") == "AiCopilotCliComboBox");
        Assert.DoesNotContain(page.Descendants(), element =>
            (string?)element.Attribute("AutomationProperties.AutomationId") == "CheckCopilotCliVersionsButton");
        var browse = Assert.Single(page.Descendants(), element =>
            (string?)element.Attribute("AutomationProperties.AutomationId") == "BrowseCopilotCliButton");
        Assert.Contains(browse.Ancestors(), ancestor => ancestor.Name.LocalName == "Expander");
    }

    [Fact]
    public void AiProviderSetupKeepsRequiredControlsOutsideExpanders()
    {
        var page = XDocument.Load(Path.Combine(SourceDirectory(), "Views", "SettingsPage.xaml"));
        var xaml = XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
        var required = new[]
        {
            "Settings_Ai_Provider_Header", "Settings_Ai_Copilot_Model_Header",
            "Settings_Ai_Ollama_Endpoint_Header", "Settings_Ai_Ollama_Model_Header",
            "Settings_Ai_Azure_Endpoint_Header", "Settings_Ai_Azure_Deployment_Header",
            "Settings_Ai_OpenAI_Endpoint_Header", "Settings_Ai_OpenAI_Model_Header",
            "Settings_Ai_ApiKey", "Settings_Ai_RetryCheck",
        };
        foreach (var uid in required)
        {
            var control = Assert.Single(page.Descendants(), element => (string?)element.Attribute(xaml + "Uid") == uid);
            Assert.DoesNotContain(control.Ancestors(), ancestor => ancestor.Name.LocalName == "Expander");
        }

        var setup = Assert.Single(page.Descendants(), element =>
            (string?)element.Attribute("AutomationProperties.AutomationId") == "InstallCopilotCliButton");
        Assert.DoesNotContain(setup.Ancestors(), ancestor => ancestor.Name.LocalName == "Expander");
        var existing = Assert.Single(page.Descendants(), element =>
            (string?)element.Attribute("AutomationProperties.AutomationId") == "UseExistingCopilotCliButton");
        Assert.DoesNotContain(existing.Ancestors(), ancestor => ancestor.Name.LocalName == "Expander");
    }

    [Fact]
    public void CapabilityCheckOffersOnlyContextualRetryAndCancel()
    {
        var page = XDocument.Load(Path.Combine(SourceDirectory(), "Views", "SettingsPage.xaml"));
        Assert.DoesNotContain(page.Descendants(), element =>
            (string?)element.Attribute("AutomationProperties.AutomationId") == "TestAiProviderButton");
        var retry = Assert.Single(page.Descendants(), element =>
            (string?)element.Attribute("AutomationProperties.AutomationId") == "RetryAiCapabilityCheckButton");
        var cancel = Assert.Single(page.Descendants(), element =>
            (string?)element.Attribute("AutomationProperties.AutomationId") == "CancelAiCapabilityTestButton");
        Assert.Contains("CanRetryAiCapabilities", (string?)retry.Attribute("Visibility"));
        Assert.Contains("IsCheckingAiCapabilities", (string?)cancel.Attribute("Visibility"));
    }

    [Fact]
    public void AiSetupExpanderAccessibleNamesMatchLocalizedHeaders()
    {
        foreach (var language in new[] { "en-US", "zh-Hans" })
        {
            var resources = XDocument.Load(Path.Combine(SourceDirectory(), "Strings", language, "Resources.resw"))
                .Root!.Elements("data").ToDictionary(element => element.Attribute("name")!.Value,
                    element => element.Element("value")!.Value, StringComparer.Ordinal);
            foreach (var uid in new[] { "Settings_Ai_CapabilityDetails", "Settings_Ai_CopilotCli_Advanced" })
                Assert.Equal(resources[uid + ".Header"],
                    resources[uid + ".[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name"]);
        }
    }

    [Fact]
    public void SettingsUidsDoNotApplyPropertiesToDifferentControlTypes()
    {
        var source = SourceDirectory();
        var page = XDocument.Load(Path.Combine(source, "Views", "SettingsPage.xaml"));
        var uid = XName.Get("Uid", "http://schemas.microsoft.com/winfx/2006/xaml");
        var controls = page.Descendants()
            .Where(element => element.Attribute(uid) is not null)
            .GroupBy(element => element.Attribute(uid)!.Value);

        foreach (var group in controls)
        {
            Assert.True(group.Select(element => element.Name.LocalName).Distinct().Count() == 1,
                $"x:Uid '{group.Key}' is shared by different control types. Give each type its own resource key so WinUI never applies an unsupported property.");
        }

        Assert.All(page.Descendants().Where(element => element.Name.LocalName == "ToggleSwitch"),
            element => Assert.NotNull(element.Attribute(uid)));
    }

    [Fact]
    public void EnglishAndChineseResourceKeysStayInSync()
    {
        var strings = Path.Combine(SourceDirectory(), "Strings");
        var english = ResourceKeys(Path.Combine(strings, "en-US", "Resources.resw"));
        var chinese = ResourceKeys(Path.Combine(strings, "zh-Hans", "Resources.resw"));

        Assert.Equal(english, chinese);
        Assert.Equal(english.Length, english.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(chinese.Length, chinese.Distinct(StringComparer.Ordinal).Count());
        // PRI names are case insensitive even though XML permits differently cased data keys.
        Assert.Equal(english.Length, english.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(chinese.Length, chinese.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void CapabilitySetupDoesNotMentionRemovedTestButton()
    {
        var catalog = XDocument.Load(Path.Combine(SourceDirectory(), "Strings", "en-US", "Resources.resw"));
        Assert.DoesNotContain(catalog.Root!.Elements("data"), element =>
            element.Element("value")!.Value.Contains("Test capabilities", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void AiConfigurationTextIsCommittedOnFocusLoss()
    {
        var page = XDocument.Load(Path.Combine(SourceDirectory(), "Views", "SettingsPage.xaml"));
        var xaml = XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
        foreach (var uid in new[] { "Settings_Ai_Ollama_Endpoint_Header", "Settings_Ai_Azure_Endpoint_Header",
            "Settings_Ai_Azure_Deployment_Header", "Settings_Ai_OpenAI_Endpoint_Header", "Settings_Ai_OpenAI_Model_Header" })
        {
            var control = Assert.Single(page.Descendants(), element => (string?)element.Attribute(xaml + "Uid") == uid);
            Assert.Contains("UpdateSourceTrigger=LostFocus", (string?)control.Attribute("Text"));
        }
    }

    [Fact]
    public void ChineseContainerRegistryMessagesUseRegistryTerminology()
    {
        var resources = XDocument.Load(Path.Combine(SourceDirectory(), "Strings", "zh-Hans", "Resources.resw"))
            .Root!.Elements("data").ToDictionary(element => element.Attribute("name")!.Value,
                element => element.Element("value")!.Value, StringComparer.Ordinal);
        foreach (var key in new[]
        {
            "Resource_Text_242b7214af2f", "Registry_StatusNotChecked", "Registry_StatusCheckFailed",
            "Registry_LogoutTitle", "Registry_LogoutSessionConfirmation", "Registry_RemoveSessionConfirmation",
            "Registry_StatusUnavailable", "Registry_StatusUpdated", "Registry_AddedWithoutSignIn",
            "Catalog_BrowseUnsupported", "Catalog_AzureCliMissing", "Catalog_TagsUnsupported",
            "Catalog_CredentialsRejected", "Catalog_LoginRequired", "Catalog_RequestRejected",
            "Catalog_CatalogUnsupported", "Catalog_HttpError", "Catalog_Unreachable",
        })
        {
            Assert.Contains("镜像仓库", resources[key]);
            Assert.DoesNotContain("注册表", resources[key]);
        }
    }

    [Fact]
    public void EndpointLayoutsExposeLocalizedHttpsAction()
    {
        var source = SourceDirectory();
        var xaml = XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
        var localization = XNamespace.Get("using:WslContainerDesktop.Helpers");
        var page = XDocument.Load(Path.Combine(source, "Views", "EndpointsPage.xaml"));
        var buttons = page.Descendants().Where(element =>
            (string?)element.Attribute(xaml + "Uid") == "Resource_Endpoints_Https").ToArray();
        Assert.Equal(2, buttons.Length);
        Assert.All(buttons, button =>
        {
            Assert.Equal("Button", button.Name.LocalName);
            Assert.Equal("Resource_Endpoints_Https", (string?)button.Attribute(localization + "Localization.Uid"));
            Assert.Equal("OpenHttps_Click", (string?)button.Attribute("Click"));
            Assert.Equal("{x:Bind IsHttp}", (string?)button.Attribute("IsEnabled"));
        });
        foreach (var locale in new[] { "en-US", "zh-Hans" })
        {
            var resources = XDocument.Load(Path.Combine(source, "Strings", locale, "Resources.resw"));
            var entries = resources.Root!.Elements("data").ToDictionary(element => element.Attribute("name")!.Value,
                element => element.Element("value")!.Value, StringComparer.Ordinal);
            foreach (var suffix in new[] { ".Content", ".[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
                         ".[using:Microsoft.UI.Xaml.Controls]ToolTipService.ToolTip" })
                Assert.False(string.IsNullOrWhiteSpace(entries["Resource_Endpoints_Https" + suffix]));
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void EnglishSessionSummariesHandleSingularCounts(int count)
    {
        var resources = XDocument.Load(Path.Combine(SourceDirectory(), "Strings", "en-US", "Resources.resw"))
            .Root!.Elements("data").ToDictionary(element => element.Attribute("name")!.Value,
                element => element.Element("value")!.Value, StringComparer.Ordinal);
        var arguments = Enumerable.Repeat<object>(count, 6).ToArray();
        foreach (var key in new[]
        {
            "CombinedSession_Summary", "Containers_CombinedSummary", "Images_CombinedSummary",
            "Volumes_CombinedSummary", "Networks_CombinedSummary", "Endpoints_CombinedSummary",
            "Dashboard_AllSessionsFreshness", "Dashboard_AllSessionsCount", "Shell_SessionsAttention",
            "Shell_SessionsUnconfirmed", "Shell_SessionsPaused", "Shell_SessionsRemoving", "Shell_SessionCounts",
        })
        {
            var displayed = string.Format(resources[key], arguments);
            Assert.DoesNotMatch(@"\b1\s+(?:active\s+)?(?:containers|images|volumes|networks|endpoints|sessions)\b", displayed);
        }
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("zh-Hans")]
    public void SettingsExpanderNamesMatchTheirVisibleHeaders(string locale)
    {
        var resources = XDocument.Load(Path.Combine(SourceDirectory(), "Strings", locale, "Resources.resw"))
            .Root!.Elements("data").ToDictionary(element => element.Attribute("name")!.Value,
                element => element.Element("value")!.Value, StringComparer.Ordinal);
        foreach (var uid in new[]
        {
            "Settings_Ai_WhatSetup_Header", "Settings_Ai_Technical_Header", "Settings_Ai_Privacy_Header",
            "Settings_Ai_ProviderSettings_Header", "Settings_Ai_Permissions_Header",
        })
            Assert.Equal(resources[uid + ".Header"],
                resources[uid + ".[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name"]);
    }

    [Fact]
    public void CompositeButtonsHaveLocalizedAccessibleNames()
    {
        var source = SourceDirectory();
        var xaml = XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
        var resources = new[] { "en-US", "zh-Hans" }.Select(locale =>
            XDocument.Load(Path.Combine(source, "Strings", locale, "Resources.resw"))
                .Root!.Elements("data").ToDictionary(element => element.Attribute("name")!.Value,
                    element => element.Element("value")!.Value, StringComparer.Ordinal)).ToArray();
        var actions = new[] { "Views", "Dialogs" }
            .SelectMany(folder => Directory.EnumerateFiles(Path.Combine(source, folder), "*.xaml", SearchOption.AllDirectories))
            .SelectMany(path => XDocument.Load(path).Descendants()
                .Where(element => element.Name.LocalName is "Button" or "ToggleButton" &&
                    element.Elements().Any(child => child.Name.LocalName == "StackPanel" &&
                        child.Elements().Any(item => item.Name.LocalName == "FontIcon") &&
                        child.Elements().Any(item => item.Name.LocalName == "TextBlock")))
                .Select(element => (Path: path, Action: element)))
            .ToArray();

        Assert.NotEmpty(actions);
        foreach (var (path, action) in actions)
        {
            var fileName = Path.GetRelativePath(source, path);
            var uid = (string?)action.Attribute(xaml + "Uid");
            var nameKey = uid + ".[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name";
            string key;
            if (uid is not null && resources.All(locale => locale.ContainsKey(nameKey)))
            {
                key = nameKey;
            }
            else
            {
                var binding = (string?)action.Attribute("AutomationProperties.Name") ?? "";
                var match = Regex.Match(binding, @"^\{x:Bind (\w+)\.Text, Mode=OneWay\}$");
                Assert.True(match.Success, $"{fileName}: accessible name must follow its localized label.");
                var label = action.Descendants().Single(element =>
                    (string?)element.Attribute(xaml + "Name") == match.Groups[1].Value);
                key = label.Attribute(xaml + "Uid")!.Value + ".Text";
            }
            Assert.All(resources, locale => Assert.True(locale.TryGetValue(key, out var value) &&
                !string.IsNullOrWhiteSpace(value), $"{fileName}: {key}"));
        }
    }

    [Theory]
    [InlineData("ActivityPage.xaml", "ActivityFilterLabel")]
    [InlineData("KubernetesPage.xaml", "KubernetesNamespaceLabel")]
    public void SelectorsFollowTheirLocalizedLabels(string fileName, string labelName)
    {
        var source = SourceDirectory();
        var xaml = XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
        var page = XDocument.Load(Path.Combine(source, "Views", fileName));
        var label = page.Descendants().Single(element => (string?)element.Attribute(xaml + "Name") == labelName);
        var uid = label.Attribute(xaml + "Uid")!.Value;
        Assert.Contains(page.Descendants(), element => element.Name.LocalName == "ComboBox" &&
            (string?)element.Attribute("AutomationProperties.Name") == $"{{x:Bind {labelName}.Text, Mode=OneWay}}");
        foreach (var locale in new[] { "en-US", "zh-Hans" })
        {
            var resources = XDocument.Load(Path.Combine(source, "Strings", locale, "Resources.resw"));
            Assert.Contains(resources.Root!.Elements("data"), element =>
                (string?)element.Attribute("name") == uid + ".Text" &&
                !string.IsNullOrWhiteSpace((string?)element.Element("value")));
        }
    }

    [Fact]
    public void EndpointLinksExposeTheirAddressAndLocalizedAction()
    {
        var source = SourceDirectory();
        var xaml = XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
        var page = XDocument.Load(Path.Combine(source, "Views", "EndpointsPage.xaml"));
        foreach (var uid in new[] { "Resource_Endpoints_008", "Resource_Endpoints_014" })
        {
            var link = page.Descendants().Single(element => (string?)element.Attribute(xaml + "Uid") == uid);
            Assert.Equal("{x:Bind HostAddress}", (string?)link.Attribute("Content"));
            Assert.Equal("{x:Bind HostAddress}", (string?)link.Attribute("AutomationProperties.Name"));
            foreach (var locale in new[] { "en-US", "zh-Hans" })
            {
                var resources = XDocument.Load(Path.Combine(source, "Strings", locale, "Resources.resw"));
                var entries = resources.Root!.Elements("data").ToDictionary(element => element.Attribute("name")!.Value,
                    element => element.Element("value")!.Value, StringComparer.Ordinal);
                Assert.False(string.IsNullOrWhiteSpace(entries[uid + ".[using:Microsoft.UI.Xaml.Automation]AutomationProperties.HelpText"]));
                Assert.DoesNotContain(uid + ".[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name", entries.Keys);
            }
        }
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("zh-Hans")]
    public void EndpointNavigationMatchesThePageTitle(string locale)
    {
        var resources = XDocument.Load(Path.Combine(SourceDirectory(), "Strings", locale, "Resources.resw"))
            .Root!.Elements("data").ToDictionary(element => element.Attribute("name")!.Value,
                element => element.Element("value")!.Value, StringComparer.Ordinal);
        Assert.Equal(resources["Resource_Endpoints_001.Text"], resources["Nav_Endpoints.Content"]);
    }

    [Fact]
    public void KubernetesSectionsKeepStableValuesAndLocalizedLabels()
    {
        var source = SourceDirectory();
        var xaml = XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
        var page = XDocument.Load(Path.Combine(source, "Views", "KubernetesPage.xaml"));
        var sections = page.Descendants().Single(element =>
            (string?)element.Attribute("AutomationProperties.AutomationId") == "KubernetesSections");
        Assert.Equal("Tag", (string?)sections.Attribute("SelectedValuePath"));
        Assert.Equal("{x:Bind ViewModel.SelectedSection, Mode=TwoWay}", (string?)sections.Attribute("SelectedValue"));
        var items = sections.Elements().Where(element => element.Name.LocalName == "ListViewItem").ToArray();
        Assert.Equal(12, items.Length);
        var english = XDocument.Load(Path.Combine(source, "Strings", "en-US", "Resources.resw"))
            .Root!.Elements("data").ToDictionary(element => element.Attribute("name")!.Value,
                element => element.Element("value")!.Value, StringComparer.Ordinal);
        var chinese = XDocument.Load(Path.Combine(source, "Strings", "zh-Hans", "Resources.resw"))
            .Root!.Elements("data").ToDictionary(element => element.Attribute("name")!.Value,
                element => element.Element("value")!.Value, StringComparer.Ordinal);
        foreach (var item in items)
        {
            var key = item.Attribute(xaml + "Uid")!.Value + ".Content";
            Assert.Equal((string?)item.Attribute("Tag"), english[key]);
            Assert.False(string.IsNullOrWhiteSpace(chinese[key]));
            Assert.NotEqual(english[key], chinese[key]);
        }
    }

    [Fact]
    public void TemplateLaunchButtonUsesItsLiveAccessibleName()
    {
        var page = XDocument.Load(Path.Combine(SourceDirectory(), "Views", "TemplatesPage.xaml"));
        var button = page.Descendants().Single(element =>
            (string?)element.Attribute("Click") == "LaunchButton_Click");
        Assert.Equal("{x:Bind LaunchAccessibleName, Mode=OneWay}",
            (string?)button.Attribute("AutomationProperties.Name"));
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("zh-Hans")]
    public void TemplateIconChoicesHaveDistinctLocalizedNames(string locale)
    {
        var resources = XDocument.Load(Path.Combine(SourceDirectory(), "Strings", locale, "Resources.resw"))
            .Root!.Elements("data").ToDictionary(element => element.Attribute("name")!.Value,
                element => element.Element("value")!.Value, StringComparer.Ordinal);
        var choices = TemplateIconPalette.WithSelected("\uF123").ToArray();
        var names = choices.Select(choice => resources[choice.ResourceKey]).ToArray();

        Assert.All(names, name => Assert.False(string.IsNullOrWhiteSpace(name)));
        Assert.Equal(names.Length, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        foreach (var choice in choices)
        {
            if (locale == "en-US")
                Assert.Equal(choice.EnglishName, resources[choice.ResourceKey]);
            else
                Assert.NotEqual(choice.EnglishName, resources[choice.ResourceKey]);
        }
    }

    [Fact]
    public void TemplateIconChoicesKeepExistingCustomGlyphsWithoutDuplicatingBuiltIns()
    {
        var builtIns = TemplateIconPalette.WithSelected("\uE8B7").ToArray();
        var withCustom = TemplateIconPalette.WithSelected("\uF123").ToArray();

        Assert.Single(builtIns, choice => choice.Glyph == "\uE8B7");
        Assert.Equal("\uF123", withCustom[0].Glyph);
        Assert.Equal("Template_Icon_Custom", withCustom[0].ResourceKey);
        Assert.Equal(builtIns, withCustom.Skip(1));
    }

    [Fact]
    public void AllXamlUidsHaveResourcesAndCompatibleControlTypes()
    {
        var source = SourceDirectory();
        var keys = ResourceKeys(Path.Combine(source, "Strings", "en-US", "Resources.resw"));
        var uid = XName.Get("Uid", "http://schemas.microsoft.com/winfx/2006/xaml");
        var liveUid = XName.Get("Localization.Uid", "using:WslContainerDesktop.Helpers");
        var assignments = Directory.EnumerateFiles(source, "*.xaml", SearchOption.AllDirectories)
            .Where(path => !path.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)
                && !path.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar))
            .SelectMany(path => XDocument.Load(path).Descendants()
                .Where(element => element.Attribute(uid) is not null)
                .Select(element =>
                {
                    Assert.Equal(element.Attribute(uid)!.Value, element.Attribute(liveUid)?.Value);
                    return (Uid: element.Attribute(uid)!.Value, Type: element.Name.LocalName);
                }));
        foreach (var group in assignments.GroupBy(item => item.Uid))
        {
            Assert.Single(group.Select(item => item.Type).Distinct());
            Assert.Contains(keys, key => key.StartsWith(group.Key + ".", StringComparison.Ordinal));
            if (group.First().Type is "TextBlock" or "TextBox" or "PasswordBox" or "Run")
                Assert.DoesNotContain(group.Key + ".Content", keys);
        }
    }

    [Fact]
    public void StaticEnglishUiTextHasResourcesAndLiveLanguageRefresh()
    {
        var source = SourceDirectory();
        var keys = ResourceKeys(Path.Combine(source, "Strings", "en-US", "Resources.resw"))
            .ToHashSet(StringComparer.Ordinal);
        var uid = XName.Get("Uid", "http://schemas.microsoft.com/winfx/2006/xaml");
        var liveUid = XName.Get("Localization.Uid", "using:WslContainerDesktop.Helpers");
        var textProperties = new HashSet<string>(StringComparer.Ordinal)
        {
            "Text", "Header", "Content", "PlaceholderText", "Title", "Description", "Message",
            "OnContent", "OffContent", "Label", "PaneTitle", "PrimaryButtonText", "SecondaryButtonText",
            "CloseButtonText", "ToolTipService.ToolTip", "AutomationProperties.Name",
        };
        // Exact technical labels and product names stay English. Do not exempt prose merely
        // because it contains one of these words (such as an untranslated WSL error message).
        var technicalLabels = new HashSet<string>(StringComparer.Ordinal)
        {
            "CPU", "GPU", "IP", "IPV4", "IPv4", "IPV6", "IPv6", "ID", "PID", "API", "Aa",
            "TCP", "UDP", "HTTP", "HTTPS", "DNS", "URL", "YAML", "JSON", "STDIN", "TTY",
            "Kubernetes", "k3s", "Compose", "Docker", "WSL", "WSLC", "WSL Container Desktop",
            "OpenAI", "Azure OpenAI", "Ollama", "Foundry Local", "GitHub Copilot", "MiniMax",
        };
        var missing = new List<string>();
        foreach (var folder in new[] { "Views", "Dialogs" })
            foreach (var file in Directory.EnumerateFiles(Path.Combine(source, folder), "*.xaml", SearchOption.AllDirectories))
                foreach (var element in XDocument.Load(file).Descendants())
                    foreach (var attribute in element.Attributes().Where(attribute =>
                        attribute.Name.NamespaceName.Length == 0 && textProperties.Contains(attribute.Name.LocalName)))
                    {
                        var value = attribute.Value.Trim();
                        if (value.StartsWith("{}", StringComparison.Ordinal)) value = value[2..];
                        else if (value.StartsWith('{')) continue; // Binding, x:Bind and other markup extensions.
                        if (!value.Any(char.IsAsciiLetter) || technicalLabels.Contains(value) ||
                            Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
                            continue;

                        var property = attribute.Name.LocalName switch
                        {
                            "AutomationProperties.Name" => "[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
                            "ToolTipService.ToolTip" => "[using:Microsoft.UI.Xaml.Controls]ToolTipService.ToolTip",
                            var name => name,
                        };
                        var resourceUid = element.Attribute(uid)?.Value;
                        if (string.IsNullOrWhiteSpace(resourceUid) || element.Attribute(liveUid)?.Value != resourceUid ||
                            !keys.Contains(resourceUid + "." + property))
                            missing.Add($"{Path.GetRelativePath(source, file)}: {element.Name.LocalName}.{attribute.Name.LocalName} = '{value}'");
                    }

        Assert.True(missing.Count == 0,
            "Static UI prose needs x:Uid, matching Localization.Uid and a resource for its exact property:\n" +
            string.Join("\n", missing));
    }

    [Fact]
    public void LocalesKeepTheSameFormatArgumentsAndEveryExplicitLookupExists()
    {
        var source = SourceDirectory();
        Dictionary<string, string> Read(string locale) => XDocument.Load(Path.Combine(source, "Strings", locale, "Resources.resw"))
            .Root!.Elements("data").ToDictionary(element => element.Attribute("name")!.Value,
                element => element.Element("value")!.Value, StringComparer.Ordinal);
        var english = Read("en-US");
        var chinese = Read("zh-Hans");
        Assert.DoesNotContain(english.Keys, key => key.EndsWith(".Tag", StringComparison.Ordinal));
        Assert.All(english.Keys.Where(key => key.Contains("ToolTipService.ToolTip")),
            key => Assert.Contains(".[using:Microsoft.UI.Xaml.Controls]ToolTipService.ToolTip", key));
        Assert.All(english.Keys.Where(key => key.Contains("AutomationProperties.Name")),
            key => Assert.Contains(".[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name", key));
        var placeholders = new Regex(@"(?<!\{)\{(\d+)(?:,-?\d+)?(?::[^{}]*)?\}(?!\})");
        string[] Args(string value) => placeholders.Matches(value).Select(match => match.Groups[1].Value).Distinct().Order().ToArray();
        foreach (var entry in english)
            Assert.Equal(Args(entry.Value), Args(chinese[entry.Key]));

        var lookups = new Regex("UiText\\.Get\\(\\s*\"([^\"]+)\"");
        foreach (var file in Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)
                && !path.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar)))
            foreach (Match match in lookups.Matches(File.ReadAllText(file)))
                Assert.True(english.ContainsKey(match.Groups[1].Value), $"Missing resource {match.Groups[1].Value} used in {file}.");
    }

    /// <summary>
    /// Guards the crash where "follow the system" was written into a WinRT language property as an
    /// empty string. Both FrameworkElement.Language and ApplicationLanguages.PrimaryLanguageOverride
    /// reject it as a malformed BCP-47 tag and throw, ending the launch. An empty tag must stay
    /// empty through normalization so callers can branch on it instead of forwarding it.
    /// </summary>
    [Fact]
    public void FollowingTheSystemLanguageNormalizesToEmptyRatherThanAMalformedTag()
    {
        Assert.Equal(string.Empty, AppLanguage.Normalize(null));
        Assert.Equal(string.Empty, AppLanguage.Normalize(string.Empty));
        Assert.Equal(string.Empty, AppLanguage.Normalize("   "));

        // An unrecognized tag also falls back to the system rather than reaching WinUI unvalidated.
        Assert.Equal(string.Empty, AppLanguage.Normalize("not a tag"));
        Assert.Equal(string.Empty, AppLanguage.Normalize("fr-FR"));

        // Real tags survive untouched.
        Assert.Equal("zh-Hans", AppLanguage.Normalize("zh-Hans"));
        Assert.Equal("en-US", AppLanguage.Normalize("EN-US"));
    }

    /// <summary>
    /// Maps independent Windows UI preferences to the shipped resources. The script subtag decides:
    /// a traditional Chinese language must not land on the simplified resources.
    /// </summary>
    [Theory]
    [InlineData("en-US", "en-US")]        // exact
    [InlineData("EN-us", "en-US")]        // case-insensitive
    [InlineData("en-GB", "en-US")]        // same language, no script claimed either side
    [InlineData("en", "en-US")]
    [InlineData("zh-Hans", "zh-Hans")]
    [InlineData("zh-CN", "zh-Hans")]      // simplified Chinese script
    [InlineData("zh-SG", "zh-Hans")]      // same, different region
    [InlineData("zh-TW", "")]             // traditional script must not pick simplified resources
    [InlineData("zh-Hant", "")]
    [InlineData("zh", "")]                // ambiguous script: decline rather than guess
    [InlineData("de-DE", "")]             // unsupported: Resolve checks the next preference or falls back
    [InlineData("fr", "")]
    [InlineData("", "")]
    [InlineData("   ", "")]
    [InlineData(null, "")]
    public void SystemLanguagesMapOntoTheShippedResource(string? languageTag, string expected)
    {
        Assert.Equal(expected, AppLanguage.MatchSupported(languageTag));
    }

    /// <summary>
    /// <see cref="AppLanguage.MatchSupported"/> skips the "follow the system" placeholder by testing
    /// for an empty tag, so the placeholder has to stay first and stay empty. Reordering the list
    /// would make it match profile languages as if it were a real language.
    /// </summary>
    [Fact]
    public void TheSystemPlaceholderStaysFirstAndEmpty()
    {
        Assert.Equal(AppLanguage.SystemDefault, AppLanguage.Supported[0].Tag);
        Assert.Equal(string.Empty, AppLanguage.Supported[0].Tag);

        // Every other entry is a real BCP-47 tag that could be written to the MRT override.
        foreach (var option in AppLanguage.Supported.Skip(1))
        {
            Assert.NotEqual(AppLanguage.SystemDefault, option.Tag);
            Assert.Equal(option.Tag, AppLanguage.Normalize(option.Tag));
        }
    }

    private static string[] ResourceKeys(string path) => XDocument.Load(path).Root!
        .Elements("data")
        .Select(element => (string)element.Attribute("name")!)
        .OrderBy(name => name, StringComparer.Ordinal)
        .ToArray();

    internal static string SourceDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "WslContainerDesktop.slnx")))
            directory = directory.Parent;

        Assert.NotNull(directory);
        return Path.Combine(directory.FullName, "src", "WslContainerDesktop");
    }
}
