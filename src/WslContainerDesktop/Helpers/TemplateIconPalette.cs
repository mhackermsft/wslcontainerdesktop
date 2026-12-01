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

using WslContainerDesktop.Services;

namespace WslContainerDesktop.Helpers;

internal static class TemplateIconPalette
{
    internal readonly record struct Choice(string Glyph, string ResourceKey, string EnglishName)
    {
        internal string AccessibleName => UiText.Get(ResourceKey, EnglishName);
    }

    private static readonly Choice[] Choices =
    [
        new("\uE7B8", "Template_Icon_Package", "Package"),
        new("\uE8B7", "Template_Icon_Folder", "Folder"),
        new("\uE8F1", "Template_Icon_Library", "Library"),
        new("\uE7C3", "Template_Icon_Page", "Page"),
        new("\uE8A5", "Template_Icon_Document", "Document"),
        new("\uE753", "Template_Icon_Cloud", "Cloud"),
        new("\uE774", "Template_Icon_Globe", "Globe"),
        new("\uE80F", "Template_Icon_Home", "Home"),
        new("\uE945", "Template_Icon_Lightning", "Lightning bolt"),
        new("\uE734", "Template_Icon_Star", "Star"),
        new("\uE72E", "Template_Icon_Lock", "Lock"),
        new("\uE90F", "Template_Icon_Wrench", "Wrench"),
        new("\uE713", "Template_Icon_Gear", "Gear"),
        new("\uE71D", "Template_Icon_AppList", "App list"),
        new("\uE896", "Template_Icon_Download", "Download"),
        new("\uE898", "Template_Icon_Upload", "Upload"),
        new("\uE895", "Template_Icon_Sync", "Sync"),
        new("\uE946", "Template_Icon_Information", "Information"),
        new("\uE768", "Template_Icon_Play", "Play"),
        new("\uE8C8", "Template_Icon_Copy", "Copy"),
        new("\uE710", "Template_Icon_Plus", "Plus"),
        new("\uE839", "Template_Icon_Ethernet", "Ethernet"),
        new("\uE704", "Template_Icon_InternetSharing", "Internet sharing"),
        new("\uE968", "Template_Icon_Network", "Network"),
        new("\uE9D9", "Template_Icon_Diagnostics", "Diagnostics"),
        new("\uEB05", "Template_Icon_PieChart", "Pie chart"),
        new("\uE72C", "Template_Icon_Refresh", "Refresh"),
        new("\uE787", "Template_Icon_Calendar", "Calendar"),
        new("\uE716", "Template_Icon_People", "People"),
        new("\uE77B", "Template_Icon_Contact", "Contact"),
        new("\uE115", "Template_Icon_AlternateGear", "Gear (alternate)"),
        new("\uE7C1", "Template_Icon_Flag", "Flag"),
    ];

    internal static IEnumerable<Choice> WithSelected(string selectedGlyph)
    {
        if (!Choices.Any(choice => string.Equals(choice.Glyph, selectedGlyph, StringComparison.Ordinal)))
            yield return new Choice(selectedGlyph, "Template_Icon_Custom", "Custom icon");

        foreach (var choice in Choices)
            yield return choice;
    }
}
