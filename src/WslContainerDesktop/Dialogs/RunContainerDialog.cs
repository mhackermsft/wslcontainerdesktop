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

/// <summary>
/// Rich "Run a container" form mirroring the common docker/podman run options.
/// Populates <see cref="Options"/> when the user confirms.
/// </summary>
public sealed class RunContainerDialog : ContentDialog
{
    private readonly IWslcService _wslc;
    private readonly IReadOnlyList<RegistryEntry> _registries;
    private readonly IRunProfileStore _profiles;

    private readonly ComboBox _profileBox;
    private readonly TextBox _profileNameBox;
    private readonly TextBlock _profileStatus;
    private readonly ComboBox _imageBox;
    private readonly ComboBox _registryBox;
    private readonly TextBox _nameBox;
    private readonly ComboBox _networkBox;
    private readonly TextBox _portsBox;
    private readonly TextBox _envBox;
    private readonly TextBox _volumesBox;
    private readonly ComboBox _existingVolumeBox;
    private readonly TextBox _volumeMountPathBox;
    private readonly Button _addVolumeButton;
    private readonly TextBox _commandBox;
    private readonly TextBox _capAddBox;
    private readonly TextBox _capDropBox;
    private readonly CheckBox _detached;
    private readonly CheckBox _removeOnExit;
    private readonly CheckBox _interactive;
    private readonly CheckBox _gpus;
    private readonly TextBox _stopTimeoutBox;
    private readonly TextBlock _interactiveWarning;
    private readonly ComboBox _restartPolicyBox;
    private readonly TextBox _restartRetriesBox;
    private readonly TextBlock _restartDescription;

    private readonly List<RunProfile> _profileItems = new();
    private bool _applyingProfile;

    // Fields captured on import/profile-apply that the form doesn't surface (workdir, user,
    // entrypoint, dns, ulimits, labels, …). Carried through BuildOptions so a Run keeps them.
    private RunContainerOptions? _appliedExtras;

    // Options to prefill once the dialog is Opened. Editable ComboBoxes (image/network) only accept
    // their Text after they're loaded, so a constructor-time ApplyOptions would drop them.
    private RunContainerOptions? _pendingPrefill;
    private IReadOnlyList<string>? _pendingWarnings;

    /// <summary>Gets or sets the options.</summary>
    public RunContainerOptions? Options { get; private set; }

    /// <summary>Creates the run dialog with services used to validate images, registries, and saved profiles.</summary>
    public RunContainerDialog(
        IWslcService wslc,
        IReadOnlyList<RegistryEntry> registries,
        IRunProfileStore profiles,
        string? prefillImage = null,
        RunContainerOptions? prefillOptions = null,
        IReadOnlyList<string>? importWarnings = null)
    {
        _wslc = wslc;
        _registries = registries;
        _profiles = profiles;

        Title = UiText.Get("Workload_Text_Run_a_container_946d60", "Run a container");
        PrimaryButtonText = UiText.Get("Workload_Text_Run_00d60e", "Run");
        CloseButtonText = UiText.Get("Workload_Text_Cancel_19766e", "Cancel");
        DefaultButton = ContentDialogButton.Primary;

        // Widen the dialog so option labels are never clipped.
        Resources["ContentDialogMaxWidth"] = 720.0;
        Resources["ContentDialogMinWidth"] = 620.0;

        _imageBox = new ComboBox
        {
            Header = UiText.Get("Workload_Final_1aa4cb0bcc", "Image"),
            IsEditable = true,
            MinWidth = 460,
            PlaceholderText = UiText.Get("Workload_Text_e_g_ubuntu_latest_d7980e", "e.g. ubuntu:latest"),
        };

        _registryBox = new ComboBox
        {
            Header = UiText.Get("Workload_Text_Registry_qualifies_a_bare_image_name_dd2377", "Registry (qualifies a bare image name)"),
            MinWidth = 460,
        };
        foreach (var r in registries)
        {
            _registryBox.Items.Add(r.HasHost ? $"{r.Name} ({r.Host})" : r.Name);
        }

        _registryBox.SelectedIndex = 0;

        _nameBox = new TextBox { Header = UiText.Get("Workload_Text_Name_optional_e09b37", "Name (optional)"), PlaceholderText = "my-container" };

        _networkBox = new ComboBox
        {
            Header = InfoTip.Header(UiText.Get("Workload_Text_Network_1744b9", "Network"), FlagHelp.RunNetwork),
            IsEditable = true,
            MinWidth = 460,
            PlaceholderText = UiText.Get("Workload_Text_Default_bridge_83f3d5", "Default (bridge)"),
        };
        // First entry is the engine default; user networks are added on open.
        _networkBox.Items.Add(UiText.Get("Workload_Text_Default_bridge_83f3d5", "Default (bridge)"));
        _networkBox.SelectedIndex = 0;

        _portsBox = new TextBox
        {
            Header = UiText.Get("Workload_Text_Port_mappings_one_per_line_host_a15d8a", "Port mappings (one per line: host:container[/proto])"),
            PlaceholderText = "8080:80\n5432:5432/tcp",
            AcceptsReturn = true,
            TextWrapping = Microsoft.UI.Xaml.TextWrapping.Wrap,
            MinHeight = 60,
        };

        _envBox = new TextBox
        {
            Header = InfoTip.Header(
                UiText.Get("Workload_Text_Environment_variables_one_KEY_VALUE_per_73ca3b", "Environment variables (one KEY=VALUE per line)"),
                FlagHelp.RunEnvironment),
            PlaceholderText = "POSTGRES_PASSWORD=secret",
            AcceptsReturn = true,
            MinHeight = 60,
        };

        _volumesBox = new TextBox
        {
            Header = UiText.Get("Workload_Text_Volumes_binds_one_per_line_source_e95df3", "Volumes / binds (one per line: source:destination)"),
            PlaceholderText = "my-data:/var/lib/data",
            AcceptsReturn = true,
            MinHeight = 50,
        };

        // Attaching existing storage is common and easy to get wrong by hand, so offer the engine's
        // actual volume list instead of requiring the user to recall exact names.
        _existingVolumeBox = new ComboBox
        {
            Header = UiText.Get("Workload_Text_Attach_an_existing_volume_5d60f4", "Attach an existing volume"),
            PlaceholderText = UiText.Get("Workload_Text_Select_a_volume_1e833c", "Select a volume…"),
            MinWidth = 220,
        };
        _volumeMountPathBox = new TextBox
        {
            Header = UiText.Get("Workload_Text_Mount_at_18caee", "Mount at"),
            PlaceholderText = "/var/lib/data",
            MinWidth = 180,
        };
        _addVolumeButton = new Button { Content = UiText.Get("Workload_Text_Add_9fd728", "Add"), VerticalAlignment = VerticalAlignment.Bottom };
        _addVolumeButton.Click += (_, _) =>
        {
            if (_existingVolumeBox.SelectedItem is not string volume || string.IsNullOrWhiteSpace(volume))
                return;
            var path = _volumeMountPathBox.Text?.Trim();
            if (string.IsNullOrWhiteSpace(path))
            {
                _volumeMountPathBox.PlaceholderText = UiText.Get("Workload_Text_Enter_the_path_inside_the_container_a6f12a", "Enter the path inside the container");
                return;
            }
            var entry = $"{volume}:{path}";
            var existing = SplitLines(_volumesBox.Text);
            if (!existing.Contains(entry, StringComparer.OrdinalIgnoreCase))
            {
                _volumesBox.Text = existing.Count == 0
                    ? entry
                    : _volumesBox.Text.TrimEnd('\n', '\r') + "\n" + entry;
            }
            _volumeMountPathBox.Text = string.Empty;
        };

        _commandBox = new TextBox
        {
            Header = UiText.Get("Workload_Text_Command_arguments_optional_410b03", "Command / arguments (optional)"),
            PlaceholderText = "sleep infinity",
        };
        _capAddBox = new TextBox
        {
            Header = InfoTip.Header(UiText.Get("LinuxCapability_AddLabel", "Linux capabilities to add"), FlagHelp.RunCapAdd),
            PlaceholderText = "NET_ADMIN\nSYS_TIME",
            AcceptsReturn = true,
            MinHeight = 50,
        };
        _capDropBox = new TextBox
        {
            Header = InfoTip.Header(UiText.Get("LinuxCapability_DropLabel", "Linux capabilities to drop"), FlagHelp.RunCapDrop),
            PlaceholderText = "MKNOD\nNET_RAW",
            AcceptsReturn = true,
            MinHeight = 50,
        };

        _detached = new CheckBox { Content = OptionLabel(UiText.Get("Workload_Text_Run_in_background_d_6edd7f", "Run in background (-d)"), FlagHelp.RunDetach), IsChecked = true };
        _removeOnExit = new CheckBox { Content = OptionLabel(UiText.Get("Workload_Text_Remove_when_it_exits_rm_695a93", "Remove when it exits (--rm)"), FlagHelp.RunRemove) };
        _interactive = new CheckBox { Content = OptionLabel(UiText.Get("Workload_Text_Keep_STDIN_open_i_780e70", "Keep STDIN open (-i)"), FlagHelp.RunInteractive) };
        _gpus = new CheckBox { Content = OptionLabel(UiText.Get("Workload_Text_Pass_all_GPUs_gpus_all_9b7a66", "Pass all GPUs (--gpus all)"), FlagHelp.RunGpus) };
        _stopTimeoutBox = new TextBox
        {
            Header = InfoTip.Header(UiText.Get("Workload_Text_Stop_timeout_seconds_706777", "Stop timeout (seconds)"), FlagHelp.RunStopTimeout),
            PlaceholderText = UiText.Get("Workload_Text_Engine_default_1_never_kills_035f40", "Engine default; -1 never kills"),
            MinWidth = 220,
        };
        _restartPolicyBox = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var policy in new[] { "no", "on-failure", "always", "unless-stopped" })
            _restartPolicyBox.Items.Add(new ComboBoxItem { Tag = policy });
        _restartRetriesBox = new TextBox { Visibility = Visibility.Collapsed };
        _restartDescription = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
        };
        _restartPolicyBox.SelectedIndex = 0;
        RefreshRestartText();

        // 2x2 grid so long checkbox labels never clip on the dialog width.
        var toggles = new Grid { ColumnSpacing = 16, RowSpacing = 2 };
        toggles.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        toggles.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        toggles.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        toggles.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(_detached, 0);
        Grid.SetColumn(_detached, 0);
        Grid.SetRow(_removeOnExit, 0);
        Grid.SetColumn(_removeOnExit, 1);
        Grid.SetRow(_interactive, 1);
        Grid.SetColumn(_interactive, 0);
        Grid.SetRow(_gpus, 1);
        Grid.SetColumn(_gpus, 1);
        toggles.Children.Add(_detached);
        toggles.Children.Add(_removeOnExit);
        toggles.Children.Add(_interactive);
        toggles.Children.Add(_gpus);

        // -i without -d would leave `wslc run` waiting on input nobody can type, so Run is disabled.
        _interactiveWarning = new TextBlock
        {
            Text = UiText.Get("Root_Audit_Run_ForegroundInteractive", RunContainerOptions.ForegroundInteractiveError),
            FontSize = 12,
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SystemFillColorCautionBrush"],
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };
        _detached.Checked += (_, _) => UpdateInteractiveWarning();
        _detached.Unchecked += (_, _) => UpdateInteractiveWarning();
        _interactive.Checked += (_, _) => UpdateInteractiveWarning();
        _interactive.Unchecked += (_, _) => UpdateInteractiveWarning();
        _restartPolicyBox.SelectionChanged += (_, _) =>
        {
            _restartRetriesBox.Visibility = SelectedRestartPolicy == "on-failure" ? Visibility.Visible : Visibility.Collapsed;
            RefreshRestartText();
        };
        _removeOnExit.Checked += (_, _) => RefreshRestartText();
        _removeOnExit.Unchecked += (_, _) => RefreshRestartText();

        // Saved run profiles: pick one to prefill the form, or save/delete the current settings.
        _profileBox = new ComboBox
        {
            Header = UiText.Get("Workload_Text_Saved_profile_52c48e", "Saved profile"),
            MinWidth = 460,
            PlaceholderText = UiText.Get("Workload_Text_None_dc937b", "None"),
        };
        _profileBox.SelectionChanged += OnProfileSelected;

        _profileNameBox = new TextBox
        {
            PlaceholderText = UiText.Get("Workload_Text_Profile_name_d36632", "Profile name"),
            MinWidth = 220,
            VerticalAlignment = VerticalAlignment.Bottom,
        };

        var saveProfileButton = new Button
        {
            Content = UiText.Get("Workload_Text_Save_as_profile_69abb4", "Save as profile"),
            VerticalAlignment = VerticalAlignment.Bottom,
        };
        saveProfileButton.Click += OnSaveProfile;

        var deleteProfileButton = new Button
        {
            Content = UiText.Get("Workload_Text_Delete_e2d0a5", "Delete"),
            VerticalAlignment = VerticalAlignment.Bottom,
        };
        deleteProfileButton.Click += OnDeleteProfile;

        var profileButtons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children = { _profileNameBox, saveProfileButton, deleteProfileButton },
        };

        _profileStatus = new TextBlock
        {
            FontSize = 12,
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorTertiaryBrush"],
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };

        var profileSection = new StackPanel
        {
            Spacing = 8,
            Children = { _profileBox, profileButtons, _profileStatus },
        };

        var panel = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                profileSection,
                _imageBox,
                _registryBox,
                _nameBox,
                _restartPolicyBox,
                _restartRetriesBox,
                _restartDescription,
                _networkBox,
                toggles,
                _interactiveWarning,
                _stopTimeoutBox,
                _portsBox,
                _envBox,
                _volumesBox,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    Children = { _existingVolumeBox, _volumeMountPathBox, _addVolumeButton },
                },
                _commandBox,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    Children = { _capAddBox, _capDropBox },
                },
            },
        };

        Content = new ScrollViewer
        {
            Content = panel,
            MaxHeight = 560,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };

        if (!string.IsNullOrWhiteSpace(prefillImage))
        {
            _imageBox.Items.Add(prefillImage);
            _imageBox.SelectedItem = prefillImage;
            _imageBox.Text = prefillImage;
        }

        ReloadProfiles(null);

        // Defer prefill from a parsed `docker run` command until Opened (see OnOpened) so the
        // editable image/network combos are ready to receive their values.
        _pendingPrefill = prefillOptions;
        _pendingWarnings = importWarnings;

        Opened += OnOpened;
        Opened += (_, _) => UiText.LanguageChanged += OnRestartLanguageChanged;
        Closed += (_, _) => UiText.LanguageChanged -= OnRestartLanguageChanged;
        PrimaryButtonClick += OnPrimary;
    }

    private string SelectedRestartPolicy => (string)((ComboBoxItem)_restartPolicyBox.SelectedItem).Tag;

    private void OnRestartLanguageChanged(object? sender, EventArgs e) => RefreshRestartText();

    private void RefreshRestartText()
    {
        _restartPolicyBox.Header = InfoTip.Header(UiText.Get("RestartPolicy_Label", "Restart policy"), FlagHelp.RunRestart);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_restartPolicyBox, UiText.Get("RestartPolicy_Label", "Restart policy"));
        foreach (ComboBoxItem item in _restartPolicyBox.Items)
            item.Content = (string)item.Tag switch
            {
                "on-failure" => UiText.Get("RestartPolicy_OnFailure", "On failure"),
                "always" => UiText.Get("RestartPolicy_Always", "Always"),
                "unless-stopped" => UiText.Get("RestartPolicy_UnlessStopped", "Unless stopped"),
                _ => UiText.Get("RestartPolicy_None", "None"),
            };
        _restartRetriesBox.Header = UiText.Get("RestartPolicy_Retries", "Maximum retries (optional)");
        _restartRetriesBox.PlaceholderText = UiText.Get("RestartPolicy_Unlimited", "Unlimited when blank or 0");
        _restartDescription.Text = _removeOnExit.IsChecked == true && SelectedRestartPolicy != "no"
            ? UiText.Get("RestartPolicy_RemoveConflict", "Remove on exit (--rm) cannot be combined with a restart policy other than no.")
            : SelectedRestartPolicy switch
            {
                "on-failure" => UiText.Get("RestartPolicy_OnFailureHelp", "WSLC restarts the container only after a nonzero exit, even when this app is closed."),
                "always" => UiText.Get("RestartPolicy_AlwaysHelp", "WSLC restarts the container after it exits. A manual stop pauses restarts until it is started again or the WSLC session restarts."),
                "unless-stopped" => UiText.Get("RestartPolicy_UnlessStoppedHelp", "WSLC restarts the container after it exits, unless you explicitly stop it. Works while this app is closed."),
                _ => UiText.Get("RestartPolicy_NoneHelp", "The container stays stopped after it exits."),
            };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(_restartPolicyBox, _restartDescription.Text);
    }

    /// <summary>Repopulates the profile picker; when <paramref name="selectName"/> is set, selects it.</summary>
    private void ReloadProfiles(string? selectName)
    {
        _applyingProfile = true;
        try
        {
            _profileItems.Clear();
            _profileItems.AddRange(_profiles.GetAll());

            _profileBox.Items.Clear();
            _profileBox.Items.Add(UiText.Get("Workload_Text_None_dc937b", "None"));
            foreach (var profile in _profileItems)
            {
                _profileBox.Items.Add(FormatProfile(profile));
            }

            var index = string.IsNullOrWhiteSpace(selectName)
                ? -1
                : _profileItems.FindIndex(p => string.Equals(p.Name, selectName, StringComparison.OrdinalIgnoreCase));
            _profileBox.SelectedIndex = index >= 0 ? index + 1 : 0;
        }
        finally
        {
            _applyingProfile = false;
        }
    }

    private static string FormatProfile(RunProfile profile) =>
        string.IsNullOrWhiteSpace(profile.Options.Image)
            ? profile.Name
            : $"{profile.Name}  ·  {profile.Options.Image}";

    private void OnProfileSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_applyingProfile)
        {
            return;
        }

        var index = _profileBox.SelectedIndex - 1;
        if (index < 0 || index >= _profileItems.Count)
        {
            return;
        }

        ApplyProfile(_profileItems[index]);
    }

    /// <summary>Prefills every field from a saved profile so the user can tweak and run it.</summary>
    private void ApplyProfile(RunProfile profile) => ApplyOptions(profile.Options, profile.Name);

    /// <summary>
    /// Prefills the form from a set of options (a saved profile or a parsed <c>docker run</c>
    /// command). Fields the form doesn't surface are retained in <see cref="_appliedExtras"/> so a
    /// subsequent Run preserves them.
    /// </summary>
    private void ApplyOptions(RunContainerOptions options, string? profileName)
    {
        if (options.RestartPolicy is { } policy && !RunContainerOptions.IsValidRestartPolicy(policy))
        {
            ShowProfileStatus(UiText.Get("RestartPolicy_Invalid",
                "Restart policy must be no, always, unless-stopped, or on-failure[:max-retries] with a nonnegative integer retry count."));
            return;
        }
        _appliedExtras = options;

        if (!string.IsNullOrWhiteSpace(options.Image) && !_imageBox.Items.Contains(options.Image))
        {
            _imageBox.Items.Add(options.Image);
        }

        _imageBox.SelectedItem = string.IsNullOrWhiteSpace(options.Image) ? null : options.Image;
        _imageBox.Text = options.Image ?? string.Empty;
        // An imported/saved image is already fully qualified; keep the default registry so it isn't re-qualified.
        _registryBox.SelectedIndex = 0;
        _nameBox.Text = options.Name ?? string.Empty;
        _networkBox.Text = options.Network ?? string.Empty;
        _detached.IsChecked = options.Detached;
        _removeOnExit.IsChecked = options.RemoveOnExit;
        var restart = (options.RestartPolicy ?? "no").Split(':', 2);
        _restartPolicyBox.SelectedItem = _restartPolicyBox.Items.Cast<ComboBoxItem>()
            .Single(item => (string)item.Tag == restart[0]);
        _restartRetriesBox.Text = restart.ElementAtOrDefault(1) ?? string.Empty;
        RefreshRestartText();
        _interactive.IsChecked = options.Interactive;
        _gpus.IsChecked = options.AllGpus;
        _commandBox.Text = options.Command ?? string.Empty;
        _stopTimeoutBox.Text = options.StopTimeoutSeconds?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
        _portsBox.Text = string.Join('\n', options.PortMappings);
        _envBox.Text = string.Join('\n', options.EnvironmentVariables);
        _volumesBox.Text = string.Join('\n', options.Volumes);
        _capAddBox.Text = string.Join('\n', options.AddedCapabilities);
        _capDropBox.Text = string.Join('\n', options.DroppedCapabilities);
        _profileNameBox.Text = profileName ?? string.Empty;
    }

    private void OnSaveProfile(object sender, RoutedEventArgs e)
    {
        var options = BuildOptions(out var validationFailed);
        if (options is null)
        {
            // Invalid options have already shown their own message and taken focus.
            if (!validationFailed)
            {
                _imageBox.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
                ShowProfileStatus(UiText.Get("Workload_Text_Enter_an_image_before_saving_a_74526e", "Enter an image before saving a profile."));
            }

            return;
        }

        var name = (_profileNameBox.Text ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(name))
        {
            _profileNameBox.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
            ShowProfileStatus(UiText.Get("Workload_Text_Enter_a_profile_name_before_saving_3c1897", "Enter a profile name before saving."));
            return;
        }

        _profiles.Save(new RunProfile { Name = name, Options = options });
        ReloadProfiles(name);
        ShowProfileStatus(UiText.Get("Workload_Text_Saved_profile_0_4f05ac", "Saved profile \"{0}\".", name));
    }

    private void OnDeleteProfile(object sender, RoutedEventArgs e)
    {
        var index = _profileBox.SelectedIndex - 1;
        if (index < 0 || index >= _profileItems.Count)
        {
            ShowProfileStatus(UiText.Get("Workload_Text_Select_a_saved_profile_to_delete_0e9283", "Select a saved profile to delete."));
            return;
        }

        var name = _profileItems[index].Name;
        _profiles.Delete(name);
        ReloadProfiles(null);
        _profileNameBox.Text = string.Empty;
        ShowProfileStatus(UiText.Get("Workload_Text_Deleted_profile_0_c56639", "Deleted profile \"{0}\".", name));
    }

    private void ShowProfileStatus(string message)
    {
        _profileStatus.Text = message;
        _profileStatus.Visibility = Visibility.Visible;
    }

    private bool WaitsForTerminalInput =>
        new RunContainerOptions { Detached = _detached.IsChecked == true, Interactive = _interactive.IsChecked == true }
            .WaitsForTerminalInput();

    private void UpdateInteractiveWarning()
    {
        var blocked = WaitsForTerminalInput;
        _interactiveWarning.Visibility = blocked ? Visibility.Visible : Visibility.Collapsed;
        IsPrimaryButtonEnabled = !blocked;
    }

    private async void OnOpened(ContentDialog sender, ContentDialogOpenedEventArgs args)
    {
        try
        {
            var images = await _wslc.ListImagesAsync();
            var current = _imageBox.Text;
            foreach (var reference in images.Select(i => i.Reference).Distinct())
            {
                if (!_imageBox.Items.Contains(reference))
                {
                    _imageBox.Items.Add(reference);
                }
            }

            if (!string.IsNullOrWhiteSpace(current))
            {
                _imageBox.Text = current;
            }
        }
        catch
        {
            // Non-fatal; the user can still type an image reference.
        }

        try
        {
            var networks = await _wslc.ListNetworksAsync();
            foreach (var name in networks.Select(n => n.Name).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct())
            {
                if (!_networkBox.Items.Contains(name))
                {
                    _networkBox.Items.Add(name);
                }
            }
        }
        catch
        {
            // Non-fatal; the user can still type a network name or use the default.
        }

        try
        {
            var volumes = await _wslc.ListVolumesAsync();
            foreach (var name in volumes.Select(v => v.Name).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct())
            {
                _existingVolumeBox.Items.Add(name);
            }
        }
        catch
        {
            // Non-fatal; volumes can still be typed directly in the volumes box.
        }

        // Now that the editable combos are loaded, apply any pending docker-run prefill.
        if (_pendingPrefill is not null)
        {
            var prefill = _pendingPrefill;
            var warnings = _pendingWarnings;
            _pendingPrefill = null;
            _pendingWarnings = null;

            ApplyOptions(prefill, null);
            if (warnings is { Count: > 0 })
            {
                ShowProfileStatus(UiText.Get("Workload_Text_Imported_from_docker_run_Notes_7e3213", "Imported from docker run. Notes: ") + string.Join("  •  ", warnings.Select(UiText.TranslateLines)));
            }
        }
    }

    private void OnPrimary(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        if (WaitsForTerminalInput)
        {
            args.Cancel = true;
            UpdateInteractiveWarning();
            return;
        }

        var options = BuildOptions(out var validationFailed);
        if (options is null)
        {
            args.Cancel = true;
            if (!validationFailed)
                _imageBox.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
            return;
        }

        Options = options;
    }

    /// <summary>
    /// Reads the current form into a <see cref="RunContainerOptions"/>, or returns null when no
    /// image is entered or an option is invalid (<paramref name="validationFailed"/> tells
    /// which). Shared by "Run" and "Save as profile".
    /// </summary>
    private RunContainerOptions? BuildOptions(out bool validationFailed)
    {
        validationFailed = false;
        var image = (_imageBox.Text ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(image) && _imageBox.SelectedItem is string sel)
        {
            image = sel;
        }

        if (string.IsNullOrWhiteSpace(image))
        {
            return null;
        }

        // Qualify a bare image name with the selected registry's host.
        var registry = _registryBox.SelectedIndex >= 0 && _registryBox.SelectedIndex < _registries.Count
            ? _registries[_registryBox.SelectedIndex]
            : _registries.Count > 0 ? _registries[0] : null;
        if (registry is not null)
        {
            image = registry.Qualify(image);
        }

        var resolvedNetwork = ResolveNetwork();
        var restartPolicy = SelectedRestartPolicy;
        if (restartPolicy == "on-failure" && !string.IsNullOrWhiteSpace(_restartRetriesBox.Text))
            restartPolicy += ":" + _restartRetriesBox.Text.Trim();
        var invalidRetries = !RunContainerOptions.IsValidRestartPolicy(restartPolicy);
        if (invalidRetries ||
            _removeOnExit.IsChecked == true && restartPolicy != "no")
        {
            validationFailed = true;
            ShowProfileStatus(UiText.Get(
                invalidRetries ? "RestartPolicy_RetriesInvalid" : "RestartPolicy_RemoveConflict",
                invalidRetries
                    ? "Enter a nonnegative whole number of retries, or leave it blank for unlimited retries."
                    : "Remove on exit (--rm) cannot be combined with a restart policy other than no."));
            if (invalidRetries)
                _restartRetriesBox.Focus(FocusState.Programmatic);
            else
                _restartPolicyBox.Focus(FocusState.Programmatic);
            return null;
        }
        if (!TryReadStopTimeout(out var stopTimeout))
        {
            validationFailed = true;
            _stopTimeoutBox.Focus(FocusState.Programmatic);
            ShowProfileStatus(UiText.Get("Workload_Text_Stop_timeout_must_be_blank_1_0c4dc3", "Stop timeout must be blank, -1, or a nonnegative whole number of seconds."));
            return null;
        }

        return new RunContainerOptions
        {
            Image = image,
            Name = string.IsNullOrWhiteSpace(_nameBox.Text) ? null : _nameBox.Text.Trim(),
            Network = resolvedNetwork,
            Detached = _detached.IsChecked == true,
            RemoveOnExit = _removeOnExit.IsChecked == true,
            RestartPolicy = restartPolicy,
            Interactive = _interactive.IsChecked == true,
            AllGpus = _gpus.IsChecked == true,
            Command = string.IsNullOrWhiteSpace(_commandBox.Text) ? null : _commandBox.Text.Trim(),
            PortMappings = SplitLines(_portsBox.Text),
            EnvironmentVariables = SplitLines(_envBox.Text),
            Volumes = SplitLines(_volumesBox.Text),
            AddedCapabilities = SplitLines(_capAddBox.Text),
            DroppedCapabilities = SplitLines(_capDropBox.Text),

            // Fields the form doesn't surface but were imported/loaded are preserved verbatim.
            Entrypoint = _appliedExtras?.Entrypoint,
            Health = _appliedExtras?.Health?.Clone(),
            User = _appliedExtras?.User,
            WorkingDir = _appliedExtras?.WorkingDir,
            Hostname = _appliedExtras?.Hostname,
            CpuLimit = _appliedExtras?.CpuLimit,
            MemoryLimit = _appliedExtras?.MemoryLimit,
            ShmSize = _appliedExtras?.ShmSize,
            StopSignal = _appliedExtras?.StopSignal,
            StopTimeoutSeconds = stopTimeout,
            Domainname = _appliedExtras?.Domainname,

            // Networks/Aliases are network-scoped; only keep them when a non-default network is
            // actually selected in the form, so clearing the network box truly means "default bridge"
            // (ToArguments falls back to Networks.First() when Network is empty).
            Networks = resolvedNetwork is null ? new List<string>() : new List<string> { resolvedNetwork },
            Aliases = resolvedNetwork is null
                ? new List<string>()
                : new List<string>(_appliedExtras?.Aliases ?? new List<string>()),
            Dns = new List<string>(_appliedExtras?.Dns ?? new List<string>()),
            DnsSearch = new List<string>(_appliedExtras?.DnsSearch ?? new List<string>()),
            DnsOptions = new List<string>(_appliedExtras?.DnsOptions ?? new List<string>()),
            Tmpfs = new List<string>(_appliedExtras?.Tmpfs ?? new List<string>()),
            Ulimits = new List<string>(_appliedExtras?.Ulimits ?? new List<string>()),
            Mounts = _appliedExtras?.Mounts.Select(m => m.Clone()).ToList() ?? new List<RunContainerMount>(),
            Labels = new Dictionary<string, string>(_appliedExtras?.Labels ?? new Dictionary<string, string>()),
        };
    }

    private bool TryReadStopTimeout(out int? value)
    {
        value = null;
        var text = (_stopTimeoutBox.Text ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(text))
        {
            value = _appliedExtras?.StopTimeoutSeconds;
            return true;
        }

        if (!int.TryParse(text, System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out var parsed) || parsed < -1)
        {
            return false;
        }

        value = parsed;
        return true;
    }

    /// <summary>Returns the chosen network name, or null for the engine default bridge.</summary>
    private string? ResolveNetwork()
    {
        var value = (_networkBox.Text ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(value) && _networkBox.SelectedItem is string sel)
        {
            value = sel;
        }

        if (string.IsNullOrWhiteSpace(value) ||
            string.Equals(value, UiText.Get("Workload_Text_Default_bridge_83f3d5", "Default (bridge)"), StringComparison.OrdinalIgnoreCase) ||
            value.StartsWith("Default", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return value;
    }

    // WinUI multi-line TextBoxes report line breaks as '\r'; accept '\r', '\n' and "\r\n".
    private static List<string> SplitLines(string text) =>
        text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();

    private static StackPanel OptionLabel(string label, FlagHelpEntry help) =>
        InfoTip.Labeled(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center }, InfoTip.Create(help));
}
