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
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program. If not, see <https://www.gnu.org/licenses/>.

using WslContainerDesktop.Models;

namespace WslContainerDesktop.Services;

internal sealed record AiCheckIdentity(AiChatConfiguration Configuration, string CredentialIdentity, string RuntimeIdentity = "");

internal enum AiCheckState { Idle, Scheduled, Checking, Ready, Unconfirmed, Failed, Cancelled }

/// <summary>Coalesces configuration changes and never publishes an obsolete check.</summary>
internal sealed class AiAutomaticCapabilityCheck(
    Func<AiCheckIdentity, CancellationToken, Task<bool>> check,
    Func<CancellationToken, Task>? delay = null) : IDisposable
{
    private readonly object _gate = new();
    private AiCheckIdentity? _current;
    private CancellationTokenSource? _pending;
    private long _generation;
    private bool _attempted;
    private AiCheckState _state;
    internal event EventHandler? Changed;
    internal AiCheckState State { get { lock (_gate) return _state; } }

    internal static bool NeedsProbe(AiCapabilitySnapshot observation) =>
        !observation.CanUseTools
        && observation.Chat.Support != AiSupport.Unsupported && observation.Tools.Support != AiSupport.Unsupported
        && observation.Endpoint is not (AiEndpointState.Unreachable or AiEndpointState.InvalidConfiguration)
        && observation.Authentication != AiAuthenticationState.RequiredOrRejected
        && observation.Runtime != AiRuntimeState.Unavailable && observation.Model != AiModelState.Missing
        && observation.Download != AiDownloadState.Downloading && observation.Load != AiLoadState.Loading;

    internal bool Update(AiCheckIdentity? identity, bool checkChanged)
    {
        lock (_gate)
        {
            if (identity == _current)
                return false;
            _current = identity;
            _attempted = false;
            _generation++;
            _pending?.Cancel();
            _pending?.Dispose();
            _pending = null;
            _state = AiCheckState.Idle;
            if (identity is not null && checkChanged)
                StartLocked(identity);
        }
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    internal void Ensure(bool retry = false)
    {
        lock (_gate)
        {
            if (_current is null || _pending is not null || (_attempted && !retry))
                return;
            StartLocked(_current);
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    internal void Cancel()
    {
        lock (_gate)
        {
            if (_pending is null) return;
            _generation++;
            _pending.Cancel();
            _pending.Dispose();
            _pending = null;
            _attempted = true;
            _state = AiCheckState.Cancelled;
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void StartLocked(AiCheckIdentity identity)
    {
        var source = new CancellationTokenSource();
        _pending = source;
        _attempted = true;
        _state = AiCheckState.Scheduled;
        var generation = ++_generation;
        _ = RunAsync(identity, generation, source);
    }

    private async Task RunAsync(AiCheckIdentity identity, long generation, CancellationTokenSource source)
    {
        try
        {
            var token = source.Token;
            await (delay?.Invoke(token) ?? Task.Delay(TimeSpan.FromSeconds(2), token)).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (!SetState(generation, AiCheckState.Checking)) return;
            var ready = await check(identity, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            SetState(generation, ready ? AiCheckState.Ready : AiCheckState.Unconfirmed, finished: true);
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested) { }
        catch (Exception)
        {
            SetState(generation, AiCheckState.Failed, finished: true);
        }
    }

    private bool SetState(long generation, AiCheckState state, bool finished = false)
    {
        lock (_gate)
        {
            if (generation != _generation) return false;
            _state = state;
            if (finished)
            {
                _pending?.Dispose();
                _pending = null;
            }
        }
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _generation++;
            _pending?.Cancel();
            _pending?.Dispose();
            _pending = null;
        }
    }
}
