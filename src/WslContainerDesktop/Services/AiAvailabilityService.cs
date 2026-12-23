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

using Microsoft.Extensions.Logging;
#if !WSLCD_TEST_NO_DISPATCHER
using Microsoft.UI.Dispatching;
#endif
using WslContainerDesktop.Models;

namespace WslContainerDesktop.Services;

/// <inheritdoc cref="IAiAvailabilityService"/>
public sealed class AiAvailabilityService : IAiAvailabilityService, IDisposable
{
    private static readonly TimeSpan DebounceDelay = TimeSpan.FromMilliseconds(750);
    private readonly ISettingsService _settings;
    private readonly IAiCapabilityService _capabilities;
    private readonly IAiCredentialStore _credentials;
    private readonly AiLocalEndpointGuard _endpointGuard;
    private readonly Action<Action> _dispatch;
    private readonly ILogger<AiAvailabilityService> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly AiAutomaticCapabilityCheck _checks;
    private readonly object _scheduleGate = new();

    private CancellationTokenSource? _debounceCts;
    private bool _staleRefreshAttempted;
    private AiCheckIdentity? _identity;

    /// <summary>
    /// Initializes a new <c>AiAvailabilityService</c> with the collaborators it needs from dependency injection.
    /// </summary>
#if !WSLCD_TEST_NO_DISPATCHER
    public AiAvailabilityService(
        ISettingsService settings,
        IAiCapabilityService capabilities,
        IAiCredentialStore credentials,
        AiLocalEndpointGuard endpointGuard,
        DispatcherQueue dispatcher,
        ILogger<AiAvailabilityService> logger)
        : this(settings, capabilities, credentials, endpointGuard,
            action => dispatcher.TryEnqueue(() => action()), logger)
    {
    }
#endif

    internal AiAvailabilityService(
        ISettingsService settings,
        IAiCapabilityService capabilities,
        IAiCredentialStore credentials,
        AiLocalEndpointGuard endpointGuard,
        Action<Action> dispatch,
        ILogger<AiAvailabilityService> logger,
        Func<CancellationToken, Task>? checkDelay = null)
    {
        _settings = settings;
        _capabilities = capabilities;
        _credentials = credentials;
        _endpointGuard = endpointGuard;
        _dispatch = dispatch;
        _logger = logger;
        _checks = new AiAutomaticCapabilityCheck(CheckAsync, checkDelay);
        _checks.Changed += OnCapabilitiesChanged;

        _settings.Changed += OnSettingsChanged;
        // The cache is also refreshed by an assistant turn, which never routes through this service.
        // Without this the badge could show caution while a turn had just observed tool support.
        _capabilities.Changed += OnCapabilitiesChanged;

        // Check metadata first, then test unknown chat and tool support once when needed.
        _identity = CaptureIdentity();
        _checks.Update(_identity, checkChanged: false);
        ScheduleRefresh(replace: true, checkCapabilities: true);
    }

    /// <summary>
    /// Gets whether this service is currently available for callers.
    /// </summary>
    public bool IsAvailable => Observation?.CanChat == true;
    /// <inheritdoc/>
    public bool CanOpenAssistant => Observation?.CanOpenAssistant == true;
    /// <summary>
    /// Gets whether callers can use tools for the current app or engine state.
    /// </summary>
    public bool CanUseTools => Observation?.CanUseTools == true;
    /// <inheritdoc/>
    public bool IsChecking => _checks.State is AiCheckState.Scheduled or AiCheckState.Checking;
    /// <inheritdoc/>
    public bool CanRetryCheck => !NeedsCliConfirmation
        && Observation?.Chat.Support != AiSupport.Unsupported && Observation?.Tools.Support != AiSupport.Unsupported
        && _checks.State is AiCheckState.Unconfirmed or AiCheckState.Failed or AiCheckState.Cancelled;
    /// <inheritdoc/>
    public bool CheckWasCancelled => _checks.State == AiCheckState.Cancelled;
    /// <inheritdoc/>
    public bool NeedsCliConfirmation => IsConfigured() && _settings.AiProvider == AiProviderKind.GitHubCopilot
        && !CopilotCliLocator.IsApprovedForAutomaticUse(
            AiConversationContext.Capture(_settings, AiProviderKind.GitHubCopilot).CopilotCliPath);
    /// <inheritdoc/>
    public bool NeedsSecureCredentialEndpoint
    {
        get
        {
            if (!IsConfigured() || _settings.AiProvider is not (AiProviderKind.OpenAi or AiProviderKind.AzureOpenAi))
                return false;
            var config = AiConversationContext.Capture(_settings, _settings.AiProvider);
            return Uri.TryCreate(config.Endpoint, UriKind.Absolute, out var uri)
                && _credentials.TryReadSecret(config.Kind, out var key)
                && !AiHttpClient.CanSendCredential(uri, key);
        }
    }
    /// <summary>
    /// Gets the latest capability observation when an AI provider is configured.
    /// </summary>
    public AiCapabilitySnapshot? Observation => CaptureIdentity() is { } identity
        ? _capabilities.GetCached(identity.Configuration) : null;

    /// <summary>
    /// Raised when stored data changes and bound UI should refresh.
    /// </summary>
    public event EventHandler? Changed;

    private void OnCapabilitiesChanged(object? sender, EventArgs e) =>
        _dispatch(() => Changed?.Invoke(this, EventArgs.Empty));

    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        if (SynchronizeIdentity(checkChanged: true))
            ScheduleRefresh(replace: true, checkCapabilities: true);
        else
        {
            RefreshMetadataIfNeeded();
            _dispatch(() => Changed?.Invoke(this, EventArgs.Empty));
        }
    }

    private bool SynchronizeIdentity(bool checkChanged)
    {
        var current = CaptureIdentity();
        if (current == _identity) return false;
        _identity = current;
        _capabilities.Invalidate();
        _checks.Update(current, checkChanged);
        _dispatch(() => Changed?.Invoke(this, EventArgs.Empty));
        return true;
    }

    /// <inheritdoc/>
    public void RefreshMetadataIfNeeded()
    {
        if (SynchronizeIdentity(checkChanged: true))
        {
            ScheduleRefresh(replace: true, checkCapabilities: true);
            return;
        }
        if (Observation is { ObservedAt: var observedAt } && observedAt == default)
            ScheduleRefresh(replace: false, checkCapabilities: false);
    }

    private void ScheduleRefresh(bool replace, bool checkCapabilities)
    {
        lock (_scheduleGate)
        {
            if (!replace && (_debounceCts is not null || _staleRefreshAttempted))
                return;
            _debounceCts?.Cancel();
            var cts = new CancellationTokenSource();
            _debounceCts = cts;
            _staleRefreshAttempted = true;
            _ = DebouncedRefreshAsync(cts, checkCapabilities);
        }
    }

    private async Task DebouncedRefreshAsync(CancellationTokenSource source, bool checkCapabilities)
    {
        try
        {
            var ct = source.Token;
            await Task.Delay(DebounceDelay, ct).ConfigureAwait(false);
            await RefreshAsync(ct).ConfigureAwait(false);
            if (checkCapabilities && Observation is { } observation
                && AiAutomaticCapabilityCheck.NeedsProbe(observation))
                _checks.Ensure();
        }
        catch (OperationCanceledException)
        {
            // A newer schedule superseded this one (debounce, retry delay, gate wait, or in-flight probe).
        }
        catch (Exception)
        {
            // Never log provider evidence or exception objects from a background observation.
            _logger.LogDebug("AI metadata refresh could not complete.");
        }
        finally
        {
            lock (_scheduleGate)
            {
                if (ReferenceEquals(_debounceCts, source))
                    _debounceCts = null;
            }
            source.Dispose();
        }
    }

    private bool IsConfigured() =>
        _settings.AiFeaturesEnabled && _settings.AiProvider != AiProviderKind.None;

    private AiCheckIdentity? CaptureIdentity()
    {
        if (!IsConfigured()) return null;
        var config = AiConversationContext.Capture(_settings, _settings.AiProvider);
        var runtime = "";
        if (config.Kind == AiProviderKind.GitHubCopilot)
        {
            if (!CopilotCliLocator.IsApprovedForAutomaticUse(config.CopilotCliPath)) return null;
            var fingerprint = CopilotCliLocator.FileFingerprint(config.CopilotCliPath);
            if (fingerprint is null) return null;
            runtime = $"{fingerprint.Value.Length}:{fingerprint.Value.LastWriteUtc.Ticks}";
        }
        else if (string.IsNullOrWhiteSpace(config.Model)
            || !Uri.TryCreate(config.Endpoint, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(uri.UserInfo))
            return null;
        var secret = "";
        if (config.Kind is AiProviderKind.OpenAi or AiProviderKind.AzureOpenAi)
        {
            _credentials.TryReadSecret(config.Kind, out var value);
            secret = value ?? "";
            if (config.Kind == AiProviderKind.AzureOpenAi && string.IsNullOrWhiteSpace(secret)) return null;
            if (!AiHttpClient.CanSendCredential(new Uri(config.Endpoint), secret)) return null;
        }
        return new AiCheckIdentity(config, AiCapabilityService.HashIdentity(secret), runtime);
    }

    private async Task<bool> CheckAsync(AiCheckIdentity identity, CancellationToken ct)
    {
        if (CaptureIdentity() != identity) throw new OperationCanceledException(ct);
        var metadata = await _capabilities.GetAsync(identity.Configuration, ct: ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (CaptureIdentity() != identity) throw new OperationCanceledException(ct);
        if (metadata.CanUseTools) return true;
        if (!AiAutomaticCapabilityCheck.NeedsProbe(metadata)) return false;
        var result = await _capabilities.GetAsync(identity.Configuration, probe: true, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (CaptureIdentity() != identity) throw new OperationCanceledException(ct);
        return result.CanUseTools;
    }

    /// <inheritdoc/>
    public void EnsureCheckWhenNeeded()
    {
        SynchronizeIdentity(checkChanged: false);
        if (Observation?.CanUseTools != true)
            _checks.Ensure(retry: _checks.State == AiCheckState.Ready);
    }
    /// <inheritdoc/>
    public void RetryCheck()
    {
        SynchronizeIdentity(checkChanged: false);
        if (!CanRetryCheck) return;
        _capabilities.Invalidate();
        _checks.Ensure(retry: true);
    }
    /// <inheritdoc/>
    public void CancelCheck() => _checks.Cancel();

    /// <summary>
    /// Refreshes the cached AI availability observation.
    /// </summary>
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        // Serialize metadata reads; never call the diagnosis-style TestAsync here.
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var generation = _endpointGuard.CaptureGeneration();
            var identity = CaptureIdentity();
            if (identity is not null)
            {
                var configuration = identity.Configuration;
                using var lease = await _endpointGuard.EnterAsync(configuration, generation, ct).ConfigureAwait(false);
                if (CaptureIdentity() != identity)
                    throw new OperationCanceledException("AI configuration changed.");
                await _capabilities.GetAsync(configuration, ct: lease.Token).ConfigureAwait(false);
                lease.Token.ThrowIfCancellationRequested();
                if (CaptureIdentity() != identity)
                    throw new OperationCanceledException("AI configuration changed.");
                if (Observation is { ObservedAt: var observedAt } && observedAt != default)
                {
                    lock (_scheduleGate) _staleRefreshAttempted = false;
                }
            }
            ct.ThrowIfCancellationRequested();
            _dispatch(() => Changed?.Invoke(this, EventArgs.Empty));
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Releases long-lived resources owned by this service.
    /// </summary>
    public void Dispose()
    {
        _settings.Changed -= OnSettingsChanged;
        _capabilities.Changed -= OnCapabilitiesChanged;
        _checks.Changed -= OnCapabilitiesChanged;
        _checks.Dispose();
        lock (_scheduleGate) _debounceCts?.Cancel();
        // An in-flight refresh may still release the semaphore after cancellation.
    }
}
