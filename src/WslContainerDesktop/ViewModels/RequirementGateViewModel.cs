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

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Windows.System;
using WslContainerDesktop.Services;

namespace WslContainerDesktop.ViewModels;

/// <summary>Backs the requirement gate that blocks container pages when the configured wslc.exe is missing, too old, disabled by policy or unverifiable.</summary>
public partial class RequirementGateViewModel : ObservableObject
{
    private readonly IWslRequirementService _requirements;
    private readonly IWslSystemService _wslSystem;

    /// <summary>Value for status shown or edited by the view.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGateVisible))]
    [NotifyPropertyChangedFor(nameof(IsUpdateVisible))]
    [NotifyPropertyChangedFor(nameof(IsOpenSettingsVisible))]
    [NotifyPropertyChangedFor(nameof(FoundVersionVisibility))]
    [NotifyPropertyChangedFor(nameof(DiagnosticVisibility))]
    [NotifyPropertyChangedFor(nameof(Title))]
    [NotifyPropertyChangedFor(nameof(Explanation))]
    [NotifyPropertyChangedFor(nameof(FoundVersionText))]
    private WslRequirementStatus _status;

    /// <summary>Whether busy for view binding.</summary>
    [ObservableProperty]
    private bool _isBusy;

    /// <summary>Bindable state for progress text used by the view.</summary>
    [ObservableProperty]
    private string _progressText = string.Empty;

    /// <summary>
    /// Why the last "Update WSL" failed. Kept separately from <see cref="ProgressText"/>, which is
    /// only visible while busy, so the reason is still on screen after the re-check finishes.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpdateError))]
    private string _updateError = string.Empty;

    /// <summary>True when <see cref="UpdateError"/> has a message to show.</summary>
    public bool HasUpdateError => !string.IsNullOrWhiteSpace(UpdateError);

    /// <summary>True while <c>wsl --update</c> runs, so the administrator-prompt guidance shows.</summary>
    [ObservableProperty]
    private bool _isUpdating;

    /// <summary>True while the Windows administrator prompt is open during an update.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ElevationTitle))]
    private bool _isAwaitingElevation;

    /// <summary>Title of the administrator-prompt guidance shown during an update.</summary>
    public string ElevationTitle => IsAwaitingElevation
        ? UiText.Translate(WslUpdateElevation.WaitingTitle)
        : UiText.Translate(WslUpdateElevation.ExpectPromptTitle);

    /// <summary>How to find and approve the administrator prompt.</summary>
    public string ElevationGuidance => UiText.Translate(WslUpdateElevation.Guidance);

    /// <summary>Note under the update button that an administrator prompt will follow.</summary>
    public string BeforeUpdateNote => UiText.Translate(WslUpdateElevation.BeforeUpdateNote);

    /// <summary>Creates the RequirementGate view model and stores its injected services.</summary>
    public RequirementGateViewModel(IWslRequirementService requirements, IWslSystemService wslSystem)
    {
        _requirements = requirements;
        _wslSystem = wslSystem;
        _status = requirements.Current;
        UiText.LanguageChanged += (_, _) => RefreshLocalizedText();
        _requirements.Changed += (_, status) => Status = status;
    }

    public event EventHandler? OpenSettingsRequested;

    /// <summary>Refreshes the current gate without rechecking or restarting an update.</summary>
    private void RefreshLocalizedText()
    {
        ProgressText = UiText.Translate(ProgressText);
        UpdateError = UiText.Translate(UpdateError);
        foreach (var name in new[] { nameof(Title), nameof(Explanation), nameof(CompatibilityNotice), nameof(FoundVersionText),
            nameof(ElevationTitle), nameof(ElevationGuidance), nameof(BeforeUpdateNote) })
            OnPropertyChanged(name);
    }

    partial void OnProgressTextChanged(string value)
    {
        var translated = UiText.Translate(value);
        if (translated != value) ProgressText = translated;
    }

    /// <summary>Whether gate visible for view binding.</summary>
    /// <remarks>Hidden until the first check completes, so a normal launch doesn't flash the gate.</remarks>
    public bool IsGateVisible => _requirements.HasCompletedInitialCheck && Status.State != WslRequirementState.Ok;

    /// <summary>Whether update visible for view binding.</summary>
    public bool IsUpdateVisible => Status.State != WslRequirementState.Ok &&
        Status.State != WslRequirementState.DisabledByPolicy;

    /// <summary>Whether open settings visible for view binding.</summary>
    public bool IsOpenSettingsVisible => Status.State == WslRequirementState.NotInstalled;

    /// <summary>Bindable state for found version visibility used by the view.</summary>
    public Visibility FoundVersionVisibility =>
        string.IsNullOrWhiteSpace(Status.FoundVersion) ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>Bindable state for diagnostic visibility used by the view.</summary>
    public Visibility DiagnosticVisibility =>
        string.IsNullOrWhiteSpace(Status.Diagnostic) ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>Value for title shown or edited by the view.</summary>
    public string Title => UiText.Get("Common_Text0225", "WSL {0} or later is required", WslcRequirements.MinimumVersionDisplay);

    /// <summary>Explains the compatibility boundary even when the version cannot be detected.</summary>
    public string CompatibilityNotice => UiText.Get("WslRequirement_Compatibility",
        "This version of WSL Container Desktop requires WSL {0} or later. Update with 'wsl --update'. To keep using an older WSL version, install an older release of WSL Container Desktop.",
        WslcRequirements.MinimumVersionDisplay);

    /// <summary>Value for explanation shown or edited by the view.</summary>
    public string Explanation => Status.State switch
    {
        WslRequirementState.DisabledByPolicy =>
            UiText.Get("Common_Text0226", "Your organization disabled WSL containers with computer policy. The app can still show Settings, WSL Engine and Kubernetes pages, but container-engine pages are unavailable until the policy changes."),
        WslRequirementState.NotInstalled =>
            UiText.Get("Common_Text0227", "The configured wslc.exe path does not exist. Install or update WSL with 'wsl --install' / 'wsl --update', or open Settings and correct the container engine path."),
        WslRequirementState.TooOld =>
            UiText.Get("Common_Text0228", "Update WSL to {0} or later to use WSL containers in this app.", WslcRequirements.MinimumVersionDisplay),
        _ =>
            UiText.Get("Common_Text0229", "The app could not verify the configured WSL container engine. Review the diagnostic and re-check after fixing the issue."),
    };

    /// <summary>Bindable state for found version text used by the view.</summary>
    public string FoundVersionText => string.IsNullOrWhiteSpace(Status.FoundVersion)
        ? string.Empty
        : UiText.Get("Common_Text0230", "Found wslc {0}", Status.FoundVersion);

    /// <summary>Command handler for recheck actions triggered from the view.</summary>
    [RelayCommand]
    private async Task RecheckAsync()
    {
        IsBusy = true;
        ProgressText = UiText.Get("Common_Text0231", "Checking WSL container requirements…");
        try
        {
            await _requirements.RecheckAsync();
        }
        finally
        {
            ProgressText = string.Empty;
            IsBusy = false;
        }
    }

    /// <summary>Command handler for update wsl actions triggered from the view.</summary>
    [RelayCommand]
    private async Task UpdateWslAsync()
    {
        IsBusy = true;
        IsUpdating = true;
        UpdateError = string.Empty;
        ProgressText = UiText.Get("Common_Text0232", "Updating WSL…");
        try
        {
            var update = _wslSystem.UpdateWslAsync(includePreRelease: false);
            var sawPrompt = await WslUpdateElevation.WatchAsync(update, open =>
            {
                IsAwaitingElevation = open;
                ProgressText = open ? WslUpdateElevation.WaitingProgress : WslUpdateElevation.InstallingProgress;
            });
            var result = await update;
            IsUpdating = false;
            if (!result.Success)
            {
                var reason = string.IsNullOrWhiteSpace(result.ErrorText)
                    ? UiText.Get("Common_Text0233", "wsl --update did not succeed. Try running it from a terminal to see why.")
                    : result.ErrorText;
                UpdateError = sawPrompt ? $"{reason}\n\n{WslUpdateElevation.DeclinedHint}" : reason;
            }

            ProgressText = result.Success ? UiText.Get("Common_Text0234", "Update finished. Re-checking…") : UiText.Get("Common_Text0235", "Re-checking…");
            await _requirements.RecheckAsync();
        }
        catch (Exception ex)
        {
            // A launch failure (for example wsl.exe missing) must not escape the command.
            UpdateError = ex.Message;
        }
        finally
        {
            IsUpdating = false;
            IsAwaitingElevation = false;
            IsBusy = false;
        }
    }

    /// <summary>Command handler for open settings actions triggered from the view.</summary>
    [RelayCommand]
    private void OpenSettings() => OpenSettingsRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>Command handler for open announcement actions triggered from the view.</summary>
    [RelayCommand]
    private async Task OpenAnnouncementAsync()
    {
        await Launcher.LaunchUriAsync(new Uri(WslcRequirements.AnnouncementUrl));
    }
}
