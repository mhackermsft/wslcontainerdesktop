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
using Microsoft.Extensions.Logging;
using WslContainerDesktop.Models;
using WslContainerDesktop.Services;

namespace WslContainerDesktop.ViewModels;

/// <summary>Copilot CLI selection and installation for the GitHub Copilot provider settings.</summary>
public partial class SettingsViewModel
{
    private readonly Dictionary<string, string?> _copilotCliVersions = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<CopilotCliCandidate> _copilotCliCandidates = [];
    private CancellationTokenSource? _copilotCliInstallCts;
    private readonly CopilotModelLoadTracker _copilotModelLoads = new();
    private CopilotCliSearchState _copilotCliSearchState;

    private enum CopilotCliSearchState { None, Checking, NotFound, Changed, Failed }

    /// <summary>Selected Copilot CLI path; empty selects automatically.</summary>
    [ObservableProperty]
    private string _aiGitHubCopilotCliPath = string.Empty;

    /// <summary>Whether a Copilot CLI download is running.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanInstallGitHubCopilotCli))]
    [NotifyPropertyChangedFor(nameof(CanUseExistingGitHubCopilotCli))]
    [NotifyCanExecuteChangedFor(nameof(InstallGitHubCopilotCliCommand))]
    [NotifyCanExecuteChangedFor(nameof(RefreshGitHubCopilotCliCommand))]
    private bool _isInstallingGitHubCopilotCli;

    /// <summary>Whether the Copilot CLI list is being refreshed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanInstallGitHubCopilotCli))]
    [NotifyPropertyChangedFor(nameof(CanUseExistingGitHubCopilotCli))]
    [NotifyCanExecuteChangedFor(nameof(InstallGitHubCopilotCliCommand))]
    [NotifyCanExecuteChangedFor(nameof(RefreshGitHubCopilotCliCommand))]
    private bool _isRefreshingGitHubCopilotCli;

    /// <summary>Whether an existing Copilot CLI can be checked.</summary>
    public bool CanUseExistingGitHubCopilotCli => !IsRefreshingGitHubCopilotCli && !IsInstallingGitHubCopilotCli;

    /// <summary>Progress text for the Copilot CLI install.</summary>
    [ObservableProperty]
    private string _gitHubCopilotCliInstallStatus = string.Empty;

    /// <summary>Copilot CLI version this build's Copilot SDK expects, or empty when unknown.</summary>
    public string GitHubCopilotCompatibleCliVersion => CopilotCliInstaller.PinnedCliVersion ?? string.Empty;

    /// <summary>Whether the compatible CLI can be downloaded on this machine.</summary>
    public bool CanInstallGitHubCopilotCli =>
        !IsInstallingGitHubCopilotCli && !IsRefreshingGitHubCopilotCli && CopilotCliInstaller.PinnedCliVersion is not null && CopilotCliInstaller.PlatformSuffix is not null;

    /// <summary>Whether this app has installed at least one Copilot CLI that can be removed.</summary>
    public bool HasAppInstalledGitHubCopilotCli => CopilotCliInstaller.ListInstalled().Count > 0;

    /// <summary>Label for the install button, including the version it installs.</summary>
    public string InstallGitHubCopilotCliLabel => CopilotCliInstaller.FindInstalled() is not null
        ? UiText.Get("Settings_Ai_CopilotCli_UseInstalled", "Use recommended setup ({0})", GitHubCopilotCompatibleCliVersion)
        : UiText.Get("Settings_Ai_CopilotCli_Install", "Set up GitHub Copilot (recommended, {0})", GitHubCopilotCompatibleCliVersion);

    /// <summary>Summarizes the saved selection without starting any CLI.</summary>
    public string GitHubCopilotCliSelection
    {
        get
        {
            var selected = _settings.AiGitHubCopilotCliPath;
            if (string.IsNullOrWhiteSpace(selected))
                return UiText.Get("Settings_Ai_CopilotCli_CurrentAutomatic",
                    "Using the recommended app-managed CLI when installed. Otherwise, choose a setup below.");
            if (!File.Exists(selected))
                return UiText.Get("Settings_Ai_CopilotCli_CurrentMissing",
                    "The selected CLI was not found. Use an existing CLI or choose the recommended setup.");
            var recommended = CopilotCliInstaller.FindInstalled();
            return string.Equals(selected, recommended, StringComparison.OrdinalIgnoreCase)
                ? UiText.Get("Settings_Ai_CopilotCli_CurrentRecommended",
                    "Using the recommended app-managed CLI.")
                : _copilotCliVersions.TryGetValue(selected, out var version) && version is not null
                    ? CopilotCliLocator.IsCompatibleVersion(version, CopilotCliInstaller.PinnedCliVersion)
                        ? UiText.Get("Settings_Ai_CopilotCli_ExistingSelected", "Using {0} · {1} (compatible).", DescribeSource(SelectedCandidate(selected)), version)
                        : UiText.Get("Settings_Ai_CopilotCli_ExistingIncompatible", "Using {0} · {1}. This is not the version the app needs; choose the recommended setup.", DescribeSource(SelectedCandidate(selected)), version)
                    : UiText.Get("Settings_Ai_CopilotCli_CurrentOther", "Using an existing Copilot CLI.");
        }
    }

    /// <summary>Outcome of the explicit existing-CLI check.</summary>
    public string GitHubCopilotCliSearchStatus => _copilotCliSearchState switch
    {
        CopilotCliSearchState.Checking => UiText.Get("Settings_Ai_CopilotCli_Searching", "Checking existing Copilot CLIs…"),
        CopilotCliSearchState.NotFound => UiText.Get("Settings_Ai_CopilotCli_NoCompatible", "No compatible existing CLI was found or checked successfully. Use the recommended setup instead."),
        CopilotCliSearchState.Changed => UiText.Get("Settings_Ai_CopilotCli_SelectionChangedMessage", "The available CLI or provider selection changed. Try again."),
        CopilotCliSearchState.Failed => UiText.Get("Settings_Ai_CopilotCli_SearchFailed", "Could not check existing Copilot CLIs. Try again or use the recommended setup."),
        _ => string.Empty,
    };

    /// <summary>Shows the resolved executable separately from the compact picker labels.</summary>
    public string GitHubCopilotCliSelectedPath
    {
        get
        {
            var selected = _settings.AiGitHubCopilotCliPath;
            var path = string.IsNullOrWhiteSpace(selected) ? CopilotCliInstaller.FindInstalled() : selected;
            return path is null
                ? UiText.Get("Settings_Ai_CopilotCli_NoSelectedPath", "No CLI file found.")
                : UiText.Get("Settings_Ai_CopilotCli_TechnicalPath", "Source: {0}\nCLI file: {1}", DescribeSource(SelectedCandidate(path)), path);
        }
    }

    /// <summary>Discovered executable paths for users who need to inspect them before checking.</summary>
    public string GitHubCopilotCliDetectedPaths => _copilotCliCandidates.Count == 0
        ? UiText.Get("Settings_Ai_CopilotCli_NoDetectedPaths", "No CLI files were detected.")
        : UiText.Get("Settings_Ai_CopilotCli_DetectedPaths", "Detected CLI files:\n{0}",
            string.Join("\n", _copilotCliCandidates.Select(candidate => candidate.Path)));

    /// <summary>
    /// Finds Copilot CLI candidates without running them or changing the selection.
    /// </summary>
    public async Task RefreshGitHubCopilotCliCandidatesAsync()
    {
        if (IsRefreshingGitHubCopilotCli)
            return;

        IsRefreshingGitHubCopilotCli = true;
        try
        {
            var candidates = await Task.Run(CopilotCliLocator.FindCandidates).ConfigureAwait(true);
            var configured = _settings.AiGitHubCopilotCliPath;
            var paths = candidates.Select(c => c.Path).ToList();
            if (!string.IsNullOrWhiteSpace(configured) && !paths.Contains(configured, StringComparer.OrdinalIgnoreCase) && File.Exists(configured))
                paths.Add(configured);

            var versions = await Task.WhenAll(paths.Select(async path =>
                (Path: path, Version: await CopilotCliLocator.ReadVersionAsync(path, false, CancellationToken.None).ConfigureAwait(false))))
                .ConfigureAwait(true);
            _copilotCliVersions.Clear();
            foreach (var (path, version) in versions)
                if (version is not null)
                    _copilotCliVersions[path] = version;

            _copilotCliCandidates = candidates;
            RefreshGitHubCopilotCliText();
            OnPropertyChanged(nameof(HasAppInstalledGitHubCopilotCli));
            OnPropertyChanged(nameof(InstallGitHubCopilotCliLabel));
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to list Copilot CLI candidates.");
            RefreshGitHubCopilotCliText();
        }
        finally
        {
            IsRefreshingGitHubCopilotCli = false;
        }
    }

    /// <summary>Checks existing external CLIs after the user explicitly requests it.</summary>
    public Task UseExistingGitHubCopilotCliAsync(Func<IReadOnlyList<CopilotCliCandidate>, Task<bool>> confirm) =>
        CheckExistingGitHubCopilotCliAsync(null, confirm);

    /// <summary>Checks one explicitly confirmed custom CLI file.</summary>
    public Task UseCustomGitHubCopilotCliAsync(string path, Func<IReadOnlyList<CopilotCliCandidate>, Task<bool>> confirm) =>
        CheckExistingGitHubCopilotCliAsync(path, confirm);

    private async Task CheckExistingGitHubCopilotCliAsync(string? customPath, Func<IReadOnlyList<CopilotCliCandidate>, Task<bool>> confirm)
    {
        if (!CanUseExistingGitHubCopilotCli)
            return;
        var originalSelection = _settings.AiGitHubCopilotCliPath;
        IsRefreshingGitHubCopilotCli = true;
        SetCopilotCliSearchState(CopilotCliSearchState.Checking);
        try
        {
            var compatibleVersion = CopilotCliInstaller.PinnedCliVersion;
            if (compatibleVersion is null)
            {
                SetCopilotCliSearchState(CopilotCliSearchState.Failed);
                return;
            }
            async Task<IReadOnlyList<CopilotCliCandidate>> DiscoverAsync()
            {
                if (customPath is not null)
                    return [new CopilotCliCandidate(customPath, CopilotCliSource.Custom)];
                var candidates = await Task.Run(CopilotCliLocator.FindCandidates);
                _copilotCliCandidates = candidates;
                RefreshGitHubCopilotCliText();
                return candidates;
            }
            bool IsCurrent() => string.Equals(originalSelection, _settings.AiGitHubCopilotCliPath, StringComparison.OrdinalIgnoreCase)
                && CurrentAiProvider == AiProviderKind.GitHubCopilot;
            var (candidate, changed, cancelled, fingerprint) = await CopilotCliLocator.FindCompatibleExternalAsync(
                DiscoverAsync, compatibleVersion, path => CopilotCliLocator.IsSafeCliPath(path) && File.Exists(path),
                path => CopilotCliInstaller.TryReadInstalledVersion(path) is not null,
                CopilotCliLocator.ProbeCompatibleVersionAsync, IsCurrent, CancellationToken.None, confirm,
                CopilotCliLocator.FileFingerprint);
            if (cancelled)
            {
                SetCopilotCliSearchState(CopilotCliSearchState.None);
                return;
            }
            if (changed)
            {
                SetCopilotCliSearchState(CopilotCliSearchState.Changed);
                return;
            }
            if (candidate is null)
            {
                SetCopilotCliSearchState(CopilotCliSearchState.NotFound);
                return;
            }
            if (!string.Equals(candidate.Path, CopilotCliLocator.Resolve(candidate.Path), StringComparison.OrdinalIgnoreCase)
                || fingerprint != CopilotCliLocator.FileFingerprint(candidate.Path) || !IsCurrent())
            {
                SetCopilotCliSearchState(CopilotCliSearchState.Changed);
                return;
            }
            CopilotCliLocator.ConfirmExternalForSession(candidate.Path, fingerprint!.Value);
            _copilotCliVersions[candidate.Path] = compatibleVersion;
            var alreadySelected = string.Equals(AiGitHubCopilotCliPath, candidate.Path, StringComparison.Ordinal);
            AiGitHubCopilotCliPath = candidate.Path;
            if (alreadySelected) _settings.Save();
            RefreshGitHubCopilotCliText();
            SetCopilotCliSearchState(CopilotCliSearchState.None);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to check existing Copilot CLIs.");
            SetCopilotCliSearchState(CopilotCliSearchState.Failed);
        }
        finally
        {
            IsRefreshingGitHubCopilotCli = false;
        }
    }

    private void SetCopilotCliSearchState(CopilotCliSearchState state)
    {
        _copilotCliSearchState = state;
        OnPropertyChanged(nameof(GitHubCopilotCliSearchStatus));
    }

    [RelayCommand(CanExecute = nameof(CanUseExistingGitHubCopilotCli))]
    private Task RefreshGitHubCopilotCliAsync() => RefreshGitHubCopilotCliCandidatesAsync();

    /// <summary>Downloads the compatible Copilot CLI (or reuses an existing download) and selects it.</summary>
    [RelayCommand(CanExecute = nameof(CanInstallGitHubCopilotCli))]
    private async Task InstallGitHubCopilotCliAsync()
    {
        if (!CanInstallGitHubCopilotCli)
            return;

        _copilotCliInstallCts?.Dispose();
        _copilotCliInstallCts = new CancellationTokenSource();
        IsInstallingGitHubCopilotCli = true;
        var version = GitHubCopilotCompatibleCliVersion;
        var progress = new Progress<CopilotCliInstallProgress>(p => GitHubCopilotCliInstallStatus = DescribeInstallProgress(p, version));
        try
        {
            var path = await _copilotCliInstaller.InstallAsync(progress, _copilotCliInstallCts.Token).ConfigureAwait(true);
            var alreadySelected = string.Equals(AiGitHubCopilotCliPath, path, StringComparison.Ordinal);
            AiGitHubCopilotCliPath = path;
            if (alreadySelected) _settings.Save();
            await RefreshGitHubCopilotCliCandidatesAsync().ConfigureAwait(true);
            OnPropertyChanged(nameof(InstallGitHubCopilotCliLabel));
            ProviderFeedback = AiFeedback.Success(
                UiText.Get("Settings_Ai_CopilotCli_InstalledTitle", "Copilot CLI installed"),
                UiText.Get("Settings_Ai_CopilotCli_InstalledMessage", "Copilot CLI {0} is installed and selected.", version));
            await LoadGitHubCopilotModelsAsync().ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            GitHubCopilotCliInstallStatus = string.Empty;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Copilot CLI install failed.");
            ProviderFeedback = AiFeedback.Error(
                UiText.Get("Settings_Ai_CopilotCli_InstallFailedTitle", "Copilot CLI install failed"),
                UiText.Get("Settings_Ai_CopilotCli_InstallFailedMessage", "Could not install Copilot CLI {0}. See details for the reason.", version),
                ex.Message);
        }
        finally
        {
            IsInstallingGitHubCopilotCli = false;
            GitHubCopilotCliInstallStatus = string.Empty;
        }
    }

    /// <summary>
    /// Removes every Copilot CLI this app installed. If one of them was selected, the selection returns to Automatic.
    /// </summary>
    public async Task RemoveAppInstalledGitHubCopilotCliAsync()
    {
        if (IsInstallingGitHubCopilotCli || IsRefreshingGitHubCopilotCli)
            return;

        var root = Path.GetFullPath(CopilotCliLocator.DefaultAppManagedRoot);
        var rootWithSeparator = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var selected = _settings.AiGitHubCopilotCliPath;
        var selectedWasRemoved = !string.IsNullOrWhiteSpace(selected)
            && Path.GetFullPath(selected).StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase);

        try
        {
            await Task.Run(() => _copilotCliInstaller.UninstallAll()).ConfigureAwait(true);
            ProviderFeedback = AiFeedback.Success(
                UiText.Get("Settings_Ai_CopilotCli_RemovedTitle", "Copilot CLI removed"),
                selectedWasRemoved
                    ? UiText.Get("Settings_Ai_CopilotCli_RemovedSelectedMessage", "The Copilot CLI installed by this app was removed. Copilot CLI selection is back to Automatic.")
                    : UiText.Get("Settings_Ai_CopilotCli_RemovedMessage", "The Copilot CLI installed by this app was removed."));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not remove the app-installed Copilot CLI.");
            ProviderFeedback = AiFeedback.Error(
                UiText.Get("Settings_Ai_CopilotCli_RemoveFailedTitle", "Copilot CLI not removed"),
                UiText.Get("Settings_Ai_CopilotCli_RemoveFailedMessage", "Some files are still in use. Wait for any Copilot request to finish, then try again."),
                ex.Message);
        }
        finally
        {
            if (selectedWasRemoved && !File.Exists(selected))
                AiGitHubCopilotCliPath = string.Empty;
            await RefreshGitHubCopilotCliCandidatesAsync().ConfigureAwait(true);
            OnPropertyChanged(nameof(HasAppInstalledGitHubCopilotCli));
            OnPropertyChanged(nameof(InstallGitHubCopilotCliLabel));
        }
    }

    /// <summary>Persists a CLI change and reloads models from the newly selected CLI.</summary>
    partial void OnAiGitHubCopilotCliPathChanged(string value)
    {
        var normalized = value?.Trim() ?? string.Empty;
        if (string.Equals(normalized, _settings.AiGitHubCopilotCliPath, StringComparison.Ordinal))
            return;

        _settings.AiGitHubCopilotCliPath = normalized;
        _settings.Save();
        RefreshGitHubCopilotCliText();
        if (CurrentAiProvider == AiProviderKind.GitHubCopilot)
            _ = LoadGitHubCopilotModelsAsync();
    }

    private void RefreshGitHubCopilotCliText()
    {
        OnPropertyChanged(nameof(GitHubCopilotCliSelection));
        OnPropertyChanged(nameof(GitHubCopilotCliSelectedPath));
        OnPropertyChanged(nameof(GitHubCopilotCliDetectedPaths));
        OnPropertyChanged(nameof(GitHubCopilotCliSearchStatus));
    }

    private CopilotCliCandidate SelectedCandidate(string path) =>
        _copilotCliCandidates.FirstOrDefault(c => string.Equals(c.Path, path, StringComparison.OrdinalIgnoreCase))
        ?? new CopilotCliCandidate(path, CopilotCliSource.Custom);

    private static string DescribeSource(CopilotCliCandidate candidate)
    {
        var source = candidate.Source switch
        {
            CopilotCliSource.Environment => UiText.Get("Settings_Ai_CopilotCli_SourceEnvironment", "COPILOT_CLI_PATH"),
            CopilotCliSource.AppManaged => UiText.Get("Settings_Ai_CopilotCli_SourceApp", "Installed by this app"),
            CopilotCliSource.WinGetLinks or CopilotCliSource.WinGetInstall => UiText.Get("Settings_Ai_CopilotCli_SourceWinGet", "WinGet"),
            CopilotCliSource.Npm => UiText.Get("Settings_Ai_CopilotCli_SourceNpm", "npm"),
            CopilotCliSource.Path => UiText.Get("Settings_Ai_CopilotCli_SourcePath", "PATH"),
            _ => UiText.Get("Settings_Ai_CopilotCli_SourceCustom", "Selected file"),
        };

        return source;
    }

    private static string DescribeInstallProgress(CopilotCliInstallProgress progress, string version) => progress.Stage switch
    {
        CopilotCliInstallStage.FetchingChecksums or CopilotCliInstallStage.Downloading when progress.BytesReceived == 0 =>
            UiText.Get("Settings_Ai_CopilotCli_Downloading", "Downloading Copilot CLI {0}…", version),
        CopilotCliInstallStage.Downloading when progress.TotalBytes is > 0 =>
            UiText.Get("Settings_Ai_CopilotCli_DownloadingProgress", "Downloading Copilot CLI {0}… {1} of {2} MB", version,
                Math.Round(progress.BytesReceived / 1048576d, 1), Math.Round(progress.TotalBytes.Value / 1048576d, 1)),
        CopilotCliInstallStage.Downloading =>
            UiText.Get("Settings_Ai_CopilotCli_DownloadingBytes", "Downloading Copilot CLI {0}… {1} MB", version,
                Math.Round(progress.BytesReceived / 1048576d, 1)),
        CopilotCliInstallStage.Verifying => UiText.Get("Settings_Ai_CopilotCli_Verifying", "Verifying the download…"),
        CopilotCliInstallStage.Extracting => UiText.Get("Settings_Ai_CopilotCli_Extracting", "Extracting Copilot CLI…"),
        _ => string.Empty,
    };
}
