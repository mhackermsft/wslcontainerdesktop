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
using Microsoft.UI.Dispatching;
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
    private readonly DispatcherQueue _dispatcher;
    private readonly ILogger<AiAvailabilityService> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly AiAutomaticCapabilityCheck _checks;

    private CancellationTokenSource? _debounceCts;
    private AiCheckIdentity? _identity;

    /// <summary>
    /// Initializes a new <c>AiAvailabilityService</c> with the collaborators it needs from dependency injection.
    /// </summary>
    public AiAvailabilityService(
        ISettingsService settings,
        IAiCapabilityService capabilities,
        IAiCredentialStore credentials,
        AiLocalEndpointGuard endpointGuard,
        DispatcherQueue dispatcher,
        ILogger<AiAvailabilityService> logger)
    {
        _settings = settings;
        _capabilities = capabilities;
        _credentials = credentials;
        _endpointGuard = endpointGuard;
        _dispatcher = dispatcher;
        _logger = logger;
        _checks = new AiAutomaticCapabilityCheck(CheckAsync);
        _checks.Changed += OnCapabilitiesChanged;

        _settings.Changed += OnSettingsChanged;
        // The cache is also refreshed by an assistant turn, which never routes through this service.
        // Without this the badge could show caution while a turn had just observed tool support.
        _capabilities.Changed += OnCapabilitiesChanged;

        // Startup only reads metadata; an existing unverified setup is checked when the user opens the assistant.
        _identity = CaptureIdentity();
        _checks.Update(_identity, checkChanged: false);
        ScheduleRefresh();
    }

    /// <summary>
    /// Gets whether this service is currently available for callers.
    /// </summary>
    public bool IsAvailable => Observation?.CanChat == true;
    /// <inheritdoc/>
    public bool CanOpenAssistant => CaptureIdentity() is not null;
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
        _dispatcher.TryEnqueue(() => Changed?.Invoke(this, EventArgs.Empty));

    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        if (SynchronizeIdentity(checkChanged: true)) ScheduleRefresh();
        else _dispatcher.TryEnqueue(() => Changed?.Invoke(this, EventArgs.Empty));
    }

    private bool SynchronizeIdentity(bool checkChanged)
    {
        var current = CaptureIdentity();
        if (current == _identity) return false;
        _identity = current;
        _capabilities.Invalidate();
        _checks.Update(current, checkChanged);
        _dispatcher.TryEnqueue(() => Changed?.Invoke(this, EventArgs.Empty));
        return true;
    }

    private void ScheduleRefresh()
    {
        _debounceCts?.Cancel();
        _debounceCts?.Dispose();
        var cts = new CancellationTokenSource();
        _debounceCts = cts;
        _ = DebouncedRefreshAsync(cts.Token);
    }

    private async Task DebouncedRefreshAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(DebounceDelay, ct).ConfigureAwait(false);
            await RefreshAsync(ct).ConfigureAwait(false);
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
            }
            ct.ThrowIfCancellationRequested();
            _dispatcher.TryEnqueue(() => Changed?.Invoke(this, EventArgs.Empty));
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
        _debounceCts?.Cancel();
        _debounceCts?.Dispose();
        // An in-flight refresh may still release the semaphore after cancellation.
    }
}
