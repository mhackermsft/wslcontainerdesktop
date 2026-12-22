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

using System.Net;
using System.Net.Sockets;
using WslContainerDesktop.Models;

namespace WslContainerDesktop.Services;

/// <summary>Stops requests to a loopback port before an app-managed AI runtime releases it.</summary>
public sealed class AiLocalEndpointGuard
{
    private readonly object _gate = new();
    private readonly Dictionary<int, PortState> _ports = [];
    private readonly Func<string, CancellationToken, Task<IPAddress[]>> _resolve;
    private long _generation;

    /// <summary>Creates a guard using the system host-name resolver.</summary>
    public AiLocalEndpointGuard() : this((host, ct) => Dns.GetHostAddressesAsync(host, ct)) { }

    internal AiLocalEndpointGuard(Func<string, CancellationToken, Task<IPAddress[]>> resolve) => _resolve = resolve;

    internal long CaptureGeneration()
    {
        lock (_gate) return _generation;
    }

    internal async Task<RequestLease> EnterAsync(AiChatConfiguration configuration, long generation, CancellationToken ct)
    {
        var port = LocalAiSetupService.Port;
        if (!await MatchesPortAsync(configuration.Endpoint, port, ct).ConfigureAwait(false))
            return new RequestLease(ct);

        lock (_gate)
        {
            var state = GetPort(port);
            if (state.Suspended || generation < state.LastSuspendedGeneration)
                throw new OperationCanceledException("The local AI endpoint is being removed.");

            var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct, state.Cancellation.Token);
            if (state.ActiveRequests++ == 0)
                state.Drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
            return new RequestLease(this, state, cancellation);
        }
    }

    internal async Task<IDisposable> SuspendAsync(int port, TimeSpan timeout, CancellationToken ct = default)
    {
        PortState state;
        Task drained;
        lock (_gate)
        {
            state = GetPort(port);
            if (state.Suspended)
                throw new InvalidOperationException("The local AI endpoint is already being removed.");
            state.Suspended = true;
            state.LastSuspendedGeneration = ++_generation;
            drained = state.Drained?.Task ?? Task.CompletedTask;
        }

        try
        {
            state.Cancellation.Cancel();
            await drained.WaitAsync(timeout, ct).ConfigureAwait(false);
            return new Suspension(this, state);
        }
        catch
        {
            // A timed-out request must finish before this port can accept new work again.
            _ = drained.ContinueWith(_ => Resume(state), CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            throw;
        }
    }

    internal async Task<bool> MatchesPortAsync(string endpoint, int port, CancellationToken ct)
    {
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || uri.Port != port)
            return false;
        if (uri.IsLoopback)
            return true;
        if (uri.HostNameType != UriHostNameType.Dns)
            return false;

        try
        {
            var addresses = await _resolve(uri.DnsSafeHost, ct)
                .WaitAsync(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
            if (addresses.Length == 0)
                throw new SocketException((int)SocketError.HostNotFound);
            return addresses.Any(IPAddress.IsLoopback);
        }
        catch (Exception ex) when (ex is SocketException or TimeoutException)
        {
            throw new AiEndpointResolutionException(ex);
        }
    }

    private PortState GetPort(int port)
    {
        if (!_ports.TryGetValue(port, out var state))
            _ports.Add(port, state = new PortState());
        return state;
    }

    private void Leave(PortState state)
    {
        TaskCompletionSource? drained = null;
        lock (_gate)
        {
            if (--state.ActiveRequests == 0)
            {
                drained = state.Drained;
                state.Drained = null;
            }
        }
        drained?.TrySetResult();
    }

    private void Resume(PortState state)
    {
        CancellationTokenSource previous;
        lock (_gate)
        {
            previous = state.Cancellation;
            state.Cancellation = new CancellationTokenSource();
            state.Suspended = false;
        }
        previous.Dispose();
    }

    internal sealed class PortState
    {
        internal CancellationTokenSource Cancellation = new();
        internal TaskCompletionSource? Drained;
        internal int ActiveRequests;
        internal long LastSuspendedGeneration;
        internal bool Suspended;
    }

    internal sealed class RequestLease : IDisposable
    {
        private readonly AiLocalEndpointGuard? _owner;
        private readonly PortState? _state;
        private CancellationTokenSource? _cancellation;
        private readonly CancellationToken _token;

        internal RequestLease(CancellationToken token) => _token = token;

        internal RequestLease(AiLocalEndpointGuard owner, PortState state, CancellationTokenSource cancellation)
        {
            _owner = owner;
            _state = state;
            _cancellation = cancellation;
            _token = cancellation.Token;
        }

        internal CancellationToken Token => _token;

        public void Dispose()
        {
            var cancellation = Interlocked.Exchange(ref _cancellation, null);
            if (cancellation is null) return;
            cancellation.Dispose();
            _owner!.Leave(_state!);
        }
    }

    private sealed class Suspension(AiLocalEndpointGuard owner, PortState state) : IDisposable
    {
        private AiLocalEndpointGuard? _owner = owner;
        public void Dispose() => Interlocked.Exchange(ref _owner, null)?.Resume(state);
    }
}

internal sealed class AiEndpointResolutionException(Exception innerException)
    : InvalidOperationException("The AI endpoint address could not be verified.", innerException);
