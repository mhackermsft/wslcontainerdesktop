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

using System.Text.Json;
using Microsoft.Extensions.Logging;
using WslContainerDesktop.Models;

namespace WslContainerDesktop.Services;

/// <summary>
/// JSON-backed implementation of app settings. It loads from the packaged app's local data area,
/// falls back to safe defaults on corrupt files, and raises <see cref="Changed"/> after saves.
/// </summary>
public sealed class SettingsService : ISettingsService
{
    /// <summary>Default installed location for the <c>wslc.exe</c> WSL containers CLI.</summary>
    private const string DefaultWslcPath = @"C:\Program Files\WSL\wslc.exe";

    private readonly ILogger<SettingsService> _logger;
    private readonly string _settingsDirectory;
    private readonly string _settingsFile;

    /// <summary>Creates the user settings service using the normal app-data directory.</summary>
    public SettingsService(ILogger<SettingsService> logger) : this(logger, Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WslContainerDesktop")) { }

    // Allows deterministic persistence tests without reading/writing the user's settings.
    /// <summary>Creates the service with an explicit directory for tests and migration checks.</summary>
    internal SettingsService(ILogger<SettingsService> logger, string settingsDirectory)
    {
        _logger = logger;
        _settingsDirectory = settingsDirectory;
        _settingsFile = Path.Combine(settingsDirectory, "settings.json");
    }

    /// <inheritdoc/>
    public string WslcPath { get; set; } = ResolveDefaultWslcPath();
    /// <inheritdoc/>
    public int RefreshIntervalSeconds { get; set; } = 5;
    /// <inheritdoc/>
    public bool CloseToTray { get; set; } = true;
    /// <inheritdoc/>
    public bool PageAnimations { get; set; } = true;
    /// <inheritdoc/>
    public bool StartMinimized { get; set; }
    /// <inheritdoc/>
    public bool RestartRunningContainersOnLaunch { get; set; } = true;
    /// <inheritdoc/>
    public string Theme { get; set; } = "Default";
    /// <inheritdoc/>
    public string Language { get; set; } = AppLanguage.SystemDefault;
    /// <inheritdoc/>
    public bool NotificationsEnabled { get; set; } = true;
    /// <inheritdoc/>
    public bool NotifyImageEvents { get; set; } = true;
    /// <inheritdoc/>
    public bool NotifyContainerEvents { get; set; } = true;
    /// <inheritdoc/>
    public bool NotifyEngineEvents { get; set; } = true;
    /// <inheritdoc/>
    public bool CheckForUpdatesOnLaunch { get; set; } = true;
    /// <inheritdoc/>
    public bool AiFeaturesEnabled { get; set; }
    /// <inheritdoc/>
    public AiProviderKind AiProvider { get; set; }
    /// <inheritdoc/>
    public string AiOllamaEndpoint { get; set; } = "http://localhost:11434";
    /// <inheritdoc/>
    public string AiOllamaModel { get; set; } = "llama3.1";
    /// <inheritdoc/>
    public string AiAzureOpenAiEndpoint { get; set; } = string.Empty;
    /// <inheritdoc/>
    public string AiAzureOpenAiDeployment { get; set; } = string.Empty;
    /// <inheritdoc/>
    public string AiOpenAiEndpoint { get; set; } = "https://api.openai.com/v1";
    /// <inheritdoc/>
    public string AiOpenAiModel { get; set; } = "gpt-4o-mini";
    /// <inheritdoc/>
    public string AiFoundryLocalEndpoint { get; set; } = string.Empty;
    /// <inheritdoc/>
    public string AiFoundryLocalModel { get; set; } = string.Empty;
    /// <inheritdoc/>
    public string AiGitHubCopilotModel { get; set; } = "auto";
    /// <inheritdoc/>
    public string AiGitHubCopilotCliPath { get; set; } = string.Empty;
    /// <inheritdoc/>
    public bool AiAssistantAutoCreateRun { get; set; }
    /// <inheritdoc/>
    public bool AiAssistantAutoLifecycle { get; set; }
    /// <inheritdoc/>
    public bool AiAssistantAutoComposeTemplate { get; set; }
    /// <inheritdoc/>
    public bool AiAssistantAutoKubernetes { get; set; }
    /// <inheritdoc/>
    public bool AiAssistantApproveEverything { get; set; }
    /// <inheritdoc/>
    public bool AiAssistantAllowDestructive { get; set; }
    /// <inheritdoc/>
    public string? WslDistro { get; set; }
    /// <inheritdoc/>
    public bool KubernetesStoppedByUser { get; set; }
    /// <inheritdoc/>
    public bool WslUpdatePreRelease { get; set; }
    /// <inheritdoc/>
    public string? DevContainerNpmRegistry { get; set; }

    private HashSet<string> _autoApprovedTools = new(StringComparer.Ordinal);

    /// <inheritdoc/>
    public IReadOnlyCollection<string> AiAssistantAutoApprovedTools => _autoApprovedTools;

    /// <inheritdoc/>
    public bool IsAssistantToolAutoApproved(string toolName) =>
        !string.IsNullOrWhiteSpace(toolName) && _autoApprovedTools.Contains(toolName);

    /// <inheritdoc/>
    public void SetAssistantToolAutoApproved(string toolName, bool autoApprove)
    {
        if (string.IsNullOrWhiteSpace(toolName))
        {
            return;
        }

        var changed = autoApprove ? _autoApprovedTools.Add(toolName) : _autoApprovedTools.Remove(toolName);
        if (changed)
        {
            Save();
        }
    }

    /// <inheritdoc/>
    public event EventHandler? Changed;

    /// <inheritdoc/>
    public bool HasSaveError { get; private set; }

    /// <inheritdoc/>
    public bool HasLoadError { get; private set; }

    /// <inheritdoc/>
    public string? K3sInstallerSha256 { get; set; }
    /// <inheritdoc/>
    public List<RegistryEntry> Registries { get; set; } = new() { RegistryEntry.DockerHub() };
    /// <inheritdoc/>
    public List<HealthCheckConfig> HealthChecks { get; set; } = new();
    /// <inheritdoc/>
    public List<RestartPolicyConfig> RestartPolicies { get; set; } = new();

    /// <inheritdoc/>
    public void Load()
    {
        try
        {
            var json = File.ReadAllText(_settingsFile);
            var dto = JsonSerializer.Deserialize<SettingsDto>(json);
            if (dto is null)
                throw new InvalidDataException("Saved settings are empty.");

            if (!string.IsNullOrWhiteSpace(dto.WslcPath))
            {
                WslcPath = dto.WslcPath;
            }

            RefreshIntervalSeconds = Math.Clamp(dto.RefreshIntervalSeconds, AppConstants.RefreshIntervalMinSeconds, AppConstants.RefreshIntervalMaxSeconds);
            CloseToTray = dto.CloseToTray;
            PageAnimations = dto.PageAnimations;
            StartMinimized = dto.StartMinimized;
            RestartRunningContainersOnLaunch = dto.RestartRunningContainersOnLaunch;
            Theme = string.IsNullOrWhiteSpace(dto.Theme) ? "Default" : dto.Theme;
            // A hand-edited or stale settings file must not be able to pin the app to a language
            // that has no Strings\<tag> folder; unknown tags fall back to following the system.
            Language = AppLanguage.Normalize(dto.Language);
            NotificationsEnabled = dto.NotificationsEnabled;
            NotifyImageEvents = dto.NotifyImageEvents;
            NotifyContainerEvents = dto.NotifyContainerEvents;
            NotifyEngineEvents = dto.NotifyEngineEvents;
            CheckForUpdatesOnLaunch = dto.CheckForUpdatesOnLaunch;
            AiFeaturesEnabled = dto.AiFeaturesEnabled;
            AiProvider = Enum.IsDefined(typeof(AiProviderKind), dto.AiProvider)
                ? (AiProviderKind)dto.AiProvider
                : AiProviderKind.None;
            AiOllamaEndpoint = string.IsNullOrWhiteSpace(dto.AiOllamaEndpoint) ? "http://localhost:11434" : dto.AiOllamaEndpoint;
            AiOllamaModel = string.IsNullOrWhiteSpace(dto.AiOllamaModel) ? "llama3.1" : dto.AiOllamaModel;
            AiAzureOpenAiEndpoint = dto.AiAzureOpenAiEndpoint ?? string.Empty;
            AiAzureOpenAiDeployment = dto.AiAzureOpenAiDeployment ?? string.Empty;
            AiOpenAiEndpoint = string.IsNullOrWhiteSpace(dto.AiOpenAiEndpoint) ? "https://api.openai.com/v1" : dto.AiOpenAiEndpoint;
            AiOpenAiModel = string.IsNullOrWhiteSpace(dto.AiOpenAiModel) ? "gpt-4o-mini" : dto.AiOpenAiModel;
            AiFoundryLocalEndpoint = dto.AiFoundryLocalEndpoint ?? string.Empty;
            AiFoundryLocalModel = dto.AiFoundryLocalModel ?? string.Empty;
            AiGitHubCopilotModel = string.IsNullOrWhiteSpace(dto.AiGitHubCopilotModel) ? "auto" : dto.AiGitHubCopilotModel;
            AiGitHubCopilotCliPath = dto.AiGitHubCopilotCliPath?.Trim() ?? string.Empty;
            AiAssistantAutoCreateRun = dto.AiAssistantAutoCreateRun;
            AiAssistantAutoLifecycle = dto.AiAssistantAutoLifecycle;
            AiAssistantAutoComposeTemplate = dto.AiAssistantAutoComposeTemplate;
            AiAssistantAutoKubernetes = dto.AiAssistantAutoKubernetes;
            AiAssistantApproveEverything = dto.AiAssistantApproveEverything;
            AiAssistantAllowDestructive = dto.AiAssistantAllowDestructive;
            _autoApprovedTools = dto.AiAssistantAutoApprovedTools is { } approvedTools
                ? new HashSet<string>(approvedTools.Where(t => !string.IsNullOrWhiteSpace(t)), StringComparer.Ordinal)
                : MigrateLegacyToolApprovals(dto);
            WslDistro = string.IsNullOrWhiteSpace(dto.WslDistro) ? null : dto.WslDistro;
            KubernetesStoppedByUser = dto.KubernetesStoppedByUser;
            // Before WSL 3.0.1 containers were only on the pre-release channel, so many users enabled it.
            // GA ships on the stable channel: switch those users back once; later choices are kept.
            WslUpdatePreRelease = dto.WslUpdateChannelGaMigrated && dto.WslUpdatePreRelease;
            DevContainerNpmRegistry = string.IsNullOrWhiteSpace(dto.DevContainerNpmRegistry) ? null : dto.DevContainerNpmRegistry.Trim();
            K3sInstallerSha256 = string.IsNullOrWhiteSpace(dto.K3sInstallerSha256) ? null : dto.K3sInstallerSha256.Trim().ToLowerInvariant();

            // Load registries, always keeping a single Docker Hub default at the top.
            var registries = new List<RegistryEntry> { RegistryEntry.DockerHub() };
            if (dto.Registries is not null)
            {
                foreach (var r in dto.Registries)
                {
                    if (r is null || r.IsDefault || string.IsNullOrWhiteSpace(r.Host))
                    {
                        continue;
                    }

                    registries.Add(new RegistryEntry
                    {
                        Name = string.IsNullOrWhiteSpace(r.Name) ? r.Host! : r.Name!,
                        Host = r.Host!.Trim(),
                        Username = string.IsNullOrWhiteSpace(r.Username) ? null : r.Username,
                        IsAzure = r.IsAzure,
                        SubscriptionId = string.IsNullOrWhiteSpace(r.SubscriptionId) ? null : r.SubscriptionId,
                        AzureAcrName = string.IsNullOrWhiteSpace(r.AzureAcrName) ? null : r.AzureAcrName,
                    });
                }
            }

            Registries = registries;

            // Load persisted health-check policies (skip malformed / incomplete entries).
            var healthChecks = new List<HealthCheckConfig>();
            if (dto.HealthChecks is not null)
            {
                foreach (var h in dto.HealthChecks)
                {
                    if (h is null)
                        throw new InvalidDataException("A saved health check is missing.");
                    if (string.IsNullOrWhiteSpace(h.ContainerName) ||
                        !Enum.IsDefined(typeof(HealthProbeKind), h.Kind))
                    {
                        if (h.Enabled)
                            throw new InvalidDataException("An enabled health check has an invalid container or probe type.");
                        continue;
                    }

                    var config = new HealthCheckConfig
                    {
                        ContainerName = h.ContainerName!.Trim(),
                        SessionOwner = h.SessionOwner,
                        Kind = h.Kind == (int)HealthProbeKind.Tcp ? HealthProbeKind.Tcp : HealthProbeKind.Command,
                        Command = h.Command ?? string.Empty,
                        TcpPort = h.TcpPort,
                        IntervalSeconds = Math.Clamp(
                            h.IntervalSeconds <= 0 ? 30 : h.IntervalSeconds,
                            HealthCheckConfig.MinIntervalSeconds,
                            HealthCheckConfig.MaxIntervalSeconds),
                        MaxRestarts = Math.Clamp(h.MaxRestarts, 0, HealthCheckConfig.MaxRestartLimit),
                        Enabled = h.Enabled,
                        DesiredHealth = h.DesiredHealth?.Clone(),
                    };

                    if (config.IsValid)
                    {
                        healthChecks.Add(config);
                    }
                    else if (config.Enabled)
                    {
                        throw new InvalidDataException("An enabled health check is incomplete.");
                    }
                }
            }

            HealthChecks = healthChecks;

            // Load persisted restart policies (skip malformed / "no" entries).
            var restartPolicies = new List<RestartPolicyConfig>();
            if (dto.RestartPolicies is not null)
            {
                foreach (var r in dto.RestartPolicies)
                {
                    if (r is null)
                        throw new InvalidDataException("A saved restart policy is missing.");
                    if (string.IsNullOrWhiteSpace(r.ContainerName) ||
                        !Enum.IsDefined(typeof(RestartPolicyKind), r.Policy))
                    {
                        if (r.Enabled)
                            throw new InvalidDataException("An enabled restart policy has an invalid container or policy.");
                        continue;
                    }

                    var policy = new RestartPolicyConfig
                    {
                        ContainerName = r.ContainerName!.Trim(),
                        SessionOwner = r.SessionOwner,
                        Policy = Enum.IsDefined(typeof(RestartPolicyKind), r.Policy)
                            ? (RestartPolicyKind)r.Policy
                            : RestartPolicyKind.No,
                        MaxRestarts = Math.Clamp(r.MaxRestarts, 0, RestartPolicyConfig.MaxRestartLimit),
                        Enabled = r.Enabled,
                    };

                    if (policy.IsValid)
                    {
                        restartPolicies.Add(policy);
                    }
                }
            }

            RestartPolicies = restartPolicies;
            HasLoadError = false;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            HasLoadError = false;
        }
        catch (Exception ex)
        {
            HasLoadError = true;
            _logger.LogWarning(ex, "Could not load complete settings from {Path}; automatic actions are paused.", _settingsFile);
        }
    }

    /// <inheritdoc/>
    public void Save()
    {
        try
        {
            if (HasLoadError)
                throw new InvalidOperationException("Saved settings must be repaired before they can be overwritten.");
            Directory.CreateDirectory(_settingsDirectory);
            var dto = new SettingsDto
            {
                WslcPath = WslcPath,
                RefreshIntervalSeconds = RefreshIntervalSeconds,
                CloseToTray = CloseToTray,
                PageAnimations = PageAnimations,
                StartMinimized = StartMinimized,
                RestartRunningContainersOnLaunch = RestartRunningContainersOnLaunch,
                Theme = Theme,
                Language = Language,
                NotificationsEnabled = NotificationsEnabled,
                NotifyImageEvents = NotifyImageEvents,
                NotifyContainerEvents = NotifyContainerEvents,
                NotifyEngineEvents = NotifyEngineEvents,
                CheckForUpdatesOnLaunch = CheckForUpdatesOnLaunch,
                AiFeaturesEnabled = AiFeaturesEnabled,
                AiProvider = (int)AiProvider,
                AiOllamaEndpoint = AiOllamaEndpoint,
                AiOllamaModel = AiOllamaModel,
                AiAzureOpenAiEndpoint = AiAzureOpenAiEndpoint,
                AiAzureOpenAiDeployment = AiAzureOpenAiDeployment,
                AiOpenAiEndpoint = AiOpenAiEndpoint,
                AiOpenAiModel = AiOpenAiModel,
                AiFoundryLocalEndpoint = AiFoundryLocalEndpoint,
                AiFoundryLocalModel = AiFoundryLocalModel,
                AiGitHubCopilotModel = AiGitHubCopilotModel,
                AiGitHubCopilotCliPath = AiGitHubCopilotCliPath,
                AiAssistantAutoCreateRun = AiAssistantAutoCreateRun,
                AiAssistantAutoLifecycle = AiAssistantAutoLifecycle,
                AiAssistantAutoComposeTemplate = AiAssistantAutoComposeTemplate,
                AiAssistantAutoKubernetes = AiAssistantAutoKubernetes,
                AiAssistantApproveEverything = AiAssistantApproveEverything,
                AiAssistantAllowDestructive = AiAssistantAllowDestructive,
                AiAssistantAutoApprovedTools = _autoApprovedTools.ToList(),
                WslDistro = WslDistro,
                KubernetesStoppedByUser = KubernetesStoppedByUser,
                WslUpdatePreRelease = WslUpdatePreRelease,
                WslUpdateChannelGaMigrated = true,
                DevContainerNpmRegistry = DevContainerNpmRegistry,
                K3sInstallerSha256 = K3sInstallerSha256,
                Registries = Registries
                    .Where(r => !r.IsDefault && !string.IsNullOrWhiteSpace(r.Host))
                    .Select(r => new RegistryDto
                    {
                        Name = r.Name,
                        Host = r.Host,
                        Username = r.Username,
                        IsAzure = r.IsAzure,
                        SubscriptionId = r.SubscriptionId,
                        AzureAcrName = r.AzureAcrName,
                    })
                    .ToList(),
                HealthChecks = HealthChecks
                    .Where(h => h.IsValid)
                    .Select(h => new HealthCheckDto
                    {
                        ContainerName = h.ContainerName,
                        SessionOwner = h.SessionOwner,
                        Kind = (int)h.Kind,
                        Command = h.Command,
                        TcpPort = h.TcpPort,
                        IntervalSeconds = h.IntervalSeconds,
                        MaxRestarts = h.MaxRestarts,
                        Enabled = h.Enabled,
                        DesiredHealth = h.DesiredHealth?.Clone(),
                    })
                    .ToList(),
                RestartPolicies = RestartPolicies
                    .Where(r => r.IsValid)
                    .Select(r => new RestartPolicyDto
                    {
                        ContainerName = r.ContainerName,
                        SessionOwner = r.SessionOwner,
                        Policy = (int)r.Policy,
                        MaxRestarts = r.MaxRestarts,
                        Enabled = r.Enabled,
                    })
                    .ToList(),
            };

            var json = JsonSerializer.Serialize(dto, new JsonSerializerOptions { WriteIndented = true });
            var temporary = Path.Combine(_settingsDirectory, $".settings-{Guid.NewGuid():N}.tmp");
            try
            {
                File.WriteAllText(temporary, json);
                File.Move(temporary, _settingsFile, overwrite: true);
            }
            finally
            {
                if (File.Exists(temporary))
                {
                    try { File.Delete(temporary); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        _logger.LogWarning(ex, "Failed to remove temporary settings file.");
                    }
                }
            }
            HasSaveError = false;
        }
        catch (Exception ex)
        {
            HasSaveError = true;
            _logger.LogWarning(ex, "Failed to save settings to {Path}.", _settingsFile);
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Converts older category-level approval switches into the current per-tool approval set.</summary>
    private static HashSet<string> MigrateLegacyToolApprovals(SettingsDto dto)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        if (dto.AiAssistantAutoCreateRun)
        {
            set.UnionWith(AssistantToolCatalog.CreateRunTools);
        }

        if (dto.AiAssistantAutoLifecycle)
        {
            set.UnionWith(AssistantToolCatalog.LifecycleTools);
        }

        if (dto.AiAssistantAutoComposeTemplate)
        {
            set.UnionWith(AssistantToolCatalog.ComposeTemplateTools);
        }

        if (dto.AiAssistantAutoKubernetes)
        {
            set.UnionWith(AssistantToolCatalog.KubernetesTools);
        }

        return set;
    }

    /// <summary>Uses the installed WSL path when present, otherwise leaves resolution to PATH at launch time.</summary>
    private static string ResolveDefaultWslcPath()
    {
        if (File.Exists(DefaultWslcPath))
        {
            return DefaultWslcPath;
        }

        // Fall back to whatever is on PATH.
        return "wslc.exe";
    }

    /// <summary>Persisted JSON shape. Nullable fields allow older settings files to load safely.</summary>
    private sealed class SettingsDto
    {
        public string? WslcPath { get; set; }
        public int RefreshIntervalSeconds { get; set; } = 5;
        public bool CloseToTray { get; set; } = true;
        public bool PageAnimations { get; set; } = true;
        public bool StartMinimized { get; set; }
        public bool RestartRunningContainersOnLaunch { get; set; } = true;
        public string? Theme { get; set; }
        public string? Language { get; set; }
        public bool NotificationsEnabled { get; set; } = true;
        public bool NotifyImageEvents { get; set; } = true;
        public bool NotifyContainerEvents { get; set; } = true;
        public bool NotifyEngineEvents { get; set; } = true;
        public bool CheckForUpdatesOnLaunch { get; set; } = true;
        public bool AiFeaturesEnabled { get; set; }
        public int AiProvider { get; set; }
        public string? AiOllamaEndpoint { get; set; }
        public string? AiOllamaModel { get; set; }
        public string? AiAzureOpenAiEndpoint { get; set; }
        public string? AiAzureOpenAiDeployment { get; set; }
        public string? AiOpenAiEndpoint { get; set; }
        public string? AiOpenAiModel { get; set; }
        public string? AiFoundryLocalEndpoint { get; set; }
        public string? AiFoundryLocalModel { get; set; }
        public string? AiGitHubCopilotModel { get; set; }
        public string? AiGitHubCopilotCliPath { get; set; }
        public bool AiAssistantAutoCreateRun { get; set; }
        public bool AiAssistantAutoLifecycle { get; set; }
        public bool AiAssistantAutoComposeTemplate { get; set; }
        public bool AiAssistantAutoKubernetes { get; set; }
        public bool AiAssistantApproveEverything { get; set; }
        public bool AiAssistantAllowDestructive { get; set; }
        public List<string>? AiAssistantAutoApprovedTools { get; set; }
        public string? WslDistro { get; set; }
        public bool KubernetesStoppedByUser { get; set; }
        public bool WslUpdatePreRelease { get; set; }
        public bool WslUpdateChannelGaMigrated { get; set; }
        public string? DevContainerNpmRegistry { get; set; }
        public string? K3sInstallerSha256 { get; set; }
        public List<RegistryDto>? Registries { get; set; }
        public List<HealthCheckDto>? HealthChecks { get; set; }
        public List<RestartPolicyDto>? RestartPolicies { get; set; }
    }

    /// <summary>Serializable restart-policy entry stored in <c>settings.json</c>.</summary>
    private sealed class RestartPolicyDto
    {
        public string? ContainerName { get; set; }
        public AutomationSessionOwner? SessionOwner { get; set; }
        public int Policy { get; set; }
        public int MaxRestarts { get; set; } = 3;
        public bool Enabled { get; set; } = true;
    }

    /// <summary>Serializable health-check entry stored in <c>settings.json</c>.</summary>
    private sealed class HealthCheckDto
    {
        public NativeHealthOptions? DesiredHealth { get; set; }
        public string? ContainerName { get; set; }
        public AutomationSessionOwner? SessionOwner { get; set; }
        public int Kind { get; set; }
        public string? Command { get; set; }
        public int TcpPort { get; set; }
        public int IntervalSeconds { get; set; } = 30;
        public int MaxRestarts { get; set; } = 3;
        public bool Enabled { get; set; } = true;
    }

    /// <summary>Serializable registry entry; credentials are intentionally stored elsewhere.</summary>
    private sealed class RegistryDto
    {
        public string? Name { get; set; }
        public string? Host { get; set; }
        public string? Username { get; set; }
        public bool IsDefault { get; set; }
        public bool IsAzure { get; set; }
        public string? SubscriptionId { get; set; }
        public string? AzureAcrName { get; set; }
    }
}
