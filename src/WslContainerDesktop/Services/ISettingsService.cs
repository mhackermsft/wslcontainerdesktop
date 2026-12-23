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

namespace WslContainerDesktop.Services;

/// <summary>App-wide settings shared by view models and services and persisted as JSON.</summary>
public interface ISettingsService
{
    /// <summary>Whether the most recent attempt to persist settings failed.</summary>
    bool HasSaveError => false;

    /// <summary>Whether saved settings could not be read safely.</summary>
    bool HasLoadError => false;

    /// <summary>Full path to wslc.exe.</summary>
    string WslcPath { get; set; }

    /// <summary>Auto-refresh interval for lists in seconds.</summary>
    int RefreshIntervalSeconds { get; set; }

    /// <summary>Hide the window to the tray instead of exiting when closed.</summary>
    bool CloseToTray { get; set; }

    /// <summary>Play UI animations: page slides, list item entrances and the nav highlight slide.</summary>
    bool PageAnimations { get; set; }

    /// <summary>Start the app minimized to the tray.</summary>
    bool StartMinimized { get; set; }

    /// <summary>
    /// When true, containers that were running the last time the app observed them are
    /// automatically started again on launch (e.g. after a host reboot or WSL shutdown, which
    /// stops all containers). Containers the user explicitly stopped are not restarted.
    /// </summary>
    bool RestartRunningContainersOnLaunch { get; set; }

    /// <summary>App theme: "Default", "Light", or "Dark".</summary>
    string Theme { get; set; }

    /// <summary>
    /// BCP-47 tag of the UI language, or empty to follow the system's display language. Values not
    /// listed in <see cref="AppLanguage.Supported"/> are normalized away on load. Applied at startup,
    /// so a change takes effect the next time the app launches.
    /// </summary>
    string Language { get; set; }

    /// <summary>Master switch for Windows toast notifications. When false, all toasts are muted.</summary>
    bool NotificationsEnabled { get; set; }

    /// <summary>Emit toasts for image pull/build completion and failures.</summary>
    bool NotifyImageEvents { get; set; }

    /// <summary>Emit toasts when a container exits/crashes unexpectedly.</summary>
    bool NotifyContainerEvents { get; set; }

    /// <summary>Emit toasts when the container engine becomes unavailable or recovers.</summary>
    bool NotifyEngineEvents { get; set; }

    /// <summary>
    /// Check GitHub for a newer release each time the app starts, and offer to install it. Defaults on.
    /// </summary>
    bool CheckForUpdatesOnLaunch { get; set; }

    /// <summary>Master opt-in switch for AI diagnostics. Defaults off.</summary>
    bool AiFeaturesEnabled { get; set; }

    /// <summary>Selected AI provider.</summary>
    Models.AiProviderKind AiProvider { get; set; }

    /// <summary>Endpoint URL for a local or remote Ollama server.</summary>
    string AiOllamaEndpoint { get; set; }

    /// <summary>Ollama model name used for assistant requests.</summary>
    string AiOllamaModel { get; set; }

    /// <summary>Azure OpenAI resource endpoint used for chat completions.</summary>
    string AiAzureOpenAiEndpoint { get; set; }

    /// <summary>Azure OpenAI deployment name selected for the assistant.</summary>
    string AiAzureOpenAiDeployment { get; set; }

    /// <summary>OpenAI-compatible endpoint used by the generic OpenAI provider.</summary>
    string AiOpenAiEndpoint { get; set; }

    /// <summary>OpenAI-compatible model name selected for the assistant.</summary>
    string AiOpenAiModel { get; set; }

    /// <summary>Loopback endpoint for an externally prepared Foundry Local runtime.</summary>
    string AiFoundryLocalEndpoint { get; set; }

    /// <summary>Foundry Local model identifier selected in settings.</summary>
    string AiFoundryLocalModel { get; set; }

    /// <summary>GitHub Copilot model identifier selected for assistant chat.</summary>
    string AiGitHubCopilotModel { get; set; }

    /// <summary>
    /// Copilot CLI executable selected in settings. Empty selects automatically from <c>COPILOT_CLI_PATH</c>, an
    /// app-installed CLI, WinGet, npm and <c>PATH</c>.
    /// </summary>
    string AiGitHubCopilotCliPath { get; set; }

    /// <summary>Whether the assistant may create and run containers after approval.</summary>
    bool AiAssistantAutoCreateRun { get; set; }

    /// <summary>Whether the assistant may start, stop, restart, or remove containers after approval.</summary>
    bool AiAssistantAutoLifecycle { get; set; }

    /// <summary>Whether the assistant may generate Compose templates from prompts after approval.</summary>
    bool AiAssistantAutoComposeTemplate { get; set; }

    /// <summary>Whether the assistant may run Kubernetes actions after approval.</summary>
    bool AiAssistantAutoKubernetes { get; set; }

    /// <summary>Names of assistant tools the user has opted to run automatically (no approval prompt).</summary>
    System.Collections.Generic.IReadOnlyCollection<string> AiAssistantAutoApprovedTools { get; }

    /// <summary>
    /// Runs every assistant action without asking, including Compose deployment, which is otherwise
    /// always reviewed. Off by default and deliberately all-or-nothing so enabling it is a conscious
    /// choice rather than something that accumulates one toggle at a time. Blocked plans are still
    /// blocked: this waives the prompt, never the validation.
    /// </summary>
    bool AiAssistantApproveEverything { get; set; }

    /// <summary>
    /// Whether the assistant may perform destructive actions at all — removing containers, volumes
    /// and networks, or deleting Kubernetes resources. Off by default: these are not merely
    /// state-changing but unrecoverable, so they require a deliberate visit to Settings rather than
    /// a single in-conversation click that is easy to make by reflex.
    /// </summary>
    bool AiAssistantAllowDestructive { get; set; }

    /// <summary>Whether the given assistant tool runs automatically without an approval prompt.</summary>
    bool IsAssistantToolAutoApproved(string toolName);

    /// <summary>Sets (and persists) whether the given assistant tool runs automatically.</summary>
    void SetAssistantToolAutoApproved(string toolName, bool autoApprove);

    /// <summary>WSL distro to host the k3s cluster. Null/empty uses the WSL default distro.</summary>
    string? WslDistro { get; set; }

    /// <summary>
    /// True after the user stopped Kubernetes from the app, so the app doesn't keep the k3s
    /// distribution running until they start it again. Cleared by Start, Install and Uninstall.
    /// </summary>
    bool KubernetesStoppedByUser { get; set; }

    /// <summary>Include WSL pre-release versions when checking for and applying updates (<c>wsl --update --pre-release</c>).</summary>
    bool WslUpdatePreRelease { get; set; }

    /// <summary>
    /// Optional npm registry URL injected into Dev Container feature builds (as
    /// <c>NPM_CONFIG_REGISTRY</c>). Lets node/npm-based features build behind a corporate
    /// proxy that blocks the public registry (e.g. <c>https://packagefeedproxy.microsoft.io/npm/</c>).
    /// Null/empty leaves the feature's default registry untouched.
    /// </summary>
    string? DevContainerNpmRegistry { get; set; }

    /// <summary>
    /// SHA-256 (lowercase hex) of the last k3s installer script (get.k3s.io) the user has
    /// approved. Used to detect if the remote installer changes between installs/upgrades.
    /// Null until the first install establishes the trust-on-first-use pin.
    /// </summary>
    string? K3sInstallerSha256 { get; set; }

    /// <summary>
    /// User-registered container registries (Docker Hub is always present as the default).
    /// Credentials are never stored here; login is delegated to `wslc login`.
    /// </summary>
    System.Collections.Generic.List<Models.RegistryEntry> Registries { get; set; }

    /// <summary>
    /// Per-container health probe and restart policies enforced by the health watchdog.
    /// Keyed by container name so they survive stop/start and recreation.
    /// </summary>
    System.Collections.Generic.List<Models.HealthCheckConfig> HealthChecks { get; set; }

    /// <summary>
    /// Per-container restart policies for containers without a health check (compose services with
    /// a <c>restart:</c> policy). Enforced in-process by the restart watchdog while the app runs.
    /// </summary>
    System.Collections.Generic.List<Models.RestartPolicyConfig> RestartPolicies { get; set; }

    /// <summary>Loads settings from disk, falling back to defaults when the file is missing or invalid.</summary>
    void Load();
    /// <summary>Persists current settings and raises <c>Changed</c> for observers.</summary>
    void Save();

    /// <summary>Raised after settings are persisted, so observers (e.g. the title-bar assistant button) can refresh.</summary>
    event EventHandler? Changed;
}
