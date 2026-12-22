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

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WslContainerDesktop.Helpers;
using WslContainerDesktop.Models;
using WslContainerDesktop.Views.Controls;

using WslContainerDesktop.Services;

namespace WslContainerDesktop.Dialogs;

/// <summary>WinUI 3 content dialog that collects or confirms connect network input before a view model calls the underlying service.</summary>
public sealed class ConnectNetworkDialog : ContentDialog
{
    private readonly ComboBox _networkBox;
    private readonly TextBox _aliasesBox;
    private readonly TextBox _ipv4Box;
    private readonly TextBlock _errorText;
    private readonly IReadOnlyList<NetworkInfo> _networks;
    private readonly HashSet<string> _alreadyConnected;

    /// <summary>Creates a new &lt;c&gt;ConnectNetworkDialog&lt;/c&gt; and wires the state used by the dialog or model.</summary>
    /// <param name="networks">The networks value supplied by the caller.</param>
    /// <param name="alreadyConnected">The already connected value supplied by the caller.</param>
    public ConnectNetworkDialog(IEnumerable<NetworkInfo> networks, IEnumerable<string> alreadyConnected)
    {
        _networks = NetworkDisplayList.Create(networks);
        _alreadyConnected = alreadyConnected.ToHashSet(StringComparer.Ordinal);
        Title = UiText.Get("Workload_Text_Connect_to_network_13927e", "Connect to network");
        PrimaryButtonText = UiText.Get("Workload_Text_Connect_1a2303", "Connect");
        CloseButtonText = UiText.Get("Workload_Text_Cancel_19766e", "Cancel");
        DefaultButton = ContentDialogButton.Primary;

        _networkBox = new ComboBox
        {
            Header = UiText.Get("Workload_Text_Network_1744b9", "Network"),
            IsEditable = true,
            MinWidth = 420,
            PlaceholderText = UiText.Get("Workload_Text_Select_a_network_4257f6", "Select a network…"),
        };
        foreach (var name in _networks.Select(n => n.Name).Where(n => !string.IsNullOrWhiteSpace(n))
                     .Distinct(StringComparer.Ordinal).Where(n => !_alreadyConnected.Contains(n)))
        {
            _networkBox.Items.Add(name);
        }

        if (_networkBox.Items.Count > 0)
        {
            _networkBox.SelectedIndex = 0;
        }

        _aliasesBox = new TextBox
        {
            Header = InfoTip.Header(UiText.Get("Workload_Text_Aliases_optional_comma_or_line_separated_73fe58", "Aliases (optional, comma or line separated)"), FlagHelp.NetworkAliases),
            PlaceholderText = "web, api",
            AcceptsReturn = true,
            MinHeight = 64,
        };
        _ipv4Box = new TextBox { Header = UiText.Get("Workload_Text_IPv4_address_optional_540519", "IPv4 address (optional)"), PlaceholderText = "172.28.0.10" };
        _errorText = new TextBlock
        {
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SystemFillColorCriticalBrush"],
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };

        Content = new StackPanel { Spacing = 10, Children = { _networkBox, _aliasesBox, _ipv4Box, _errorText } };
        Loaded += (_, _) => _networkBox.Focus(FocusState.Programmatic);
        PrimaryButtonClick += OnPrimary;
    }

    /// <summary>Gets or sets the attachment.</summary>
    public NetworkAttachment? Attachment { get; private set; }

    private void OnPrimary(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var network = (_networkBox.Text ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(network) && _networkBox.SelectedItem is string selected)
        {
            network = selected.Trim();
        }

        if (string.IsNullOrWhiteSpace(network))
        {
            Fail(args, UiText.Get("Workload_Text_Select_or_enter_a_network_name_6b4aae", "Select or enter a network name."));
            return;
        }

        var canonicalNetwork = NetworkInfo.ResolveName(_networks, network, out var ambiguousPrefix);
        if (canonicalNetwork is null)
        {
            if (ambiguousPrefix is not null)
            {
                Fail(args, UiText.Get("Workload_Text_Network_ID_prefix_is_ambiguous_d9c51e",
                    "Network ID prefix \"{0}\" matches more than one network. Enter a complete ID or network name.", ambiguousPrefix));
            }
            else
            {
                Fail(args, UiText.Get("Workload_Text_Network_name_or_ID_not_found_8e4fd4",
                    "Network name or ID was not found."));
            }
            return;
        }
        if (_alreadyConnected.Contains(canonicalNetwork))
        {
            Fail(args, UiText.Get("Workload_Text_Container_already_connected_a42b10",
                "The container is already connected to network \"{0}\".", canonicalNetwork));
            return;
        }

        var ipv4 = (_ipv4Box.Text ?? string.Empty).Trim();
        if (!string.IsNullOrWhiteSpace(ipv4) &&
            (!System.Net.IPAddress.TryParse(ipv4, out var address) ||
             address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork))
        {
            Fail(args, UiText.Get("Workload_Text_IPv4_address_must_be_a_valid_6ae20f", "IPv4 address must be a valid IPv4 literal."));
            return;
        }

        Attachment = new NetworkAttachment
        {
            Network = canonicalNetwork,
            Ipv4Address = string.IsNullOrWhiteSpace(ipv4) ? null : ipv4,
            Aliases = (_aliasesBox.Text ?? string.Empty)
                .Split([',', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.Ordinal)
                .ToList(),
        };
    }

    private void Fail(ContentDialogButtonClickEventArgs args, string message)
    {
        args.Cancel = true;
        _errorText.Text = message;
        _errorText.Visibility = Visibility.Visible;
    }
}
