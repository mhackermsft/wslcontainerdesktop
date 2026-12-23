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

/// <summary>
/// Projects independent capability observations for UI entry points.
/// </summary>
public interface IAiAvailabilityService
{
    /// <summary>Chat/diagnosis readiness, NOT proof of tool support.</summary>
    bool IsAvailable { get; }

    /// <summary>Provider and model availability established by current metadata, independent of tool support.</summary>
    bool CanOpenAssistant { get; }

    /// <summary>True when the currently selected provider can run assistant tool calls.</summary>
    bool CanUseTools { get; }

    /// <summary>Whether an automatic capability check is scheduled or running.</summary>
    bool IsChecking { get; }

    /// <summary>Whether an unsuccessful check can be retried explicitly.</summary>
    bool CanRetryCheck { get; }
    /// <summary>Whether the current check was cancelled by the user.</summary>
    bool CheckWasCancelled { get; }

    /// <summary>Whether the selected Copilot CLI needs explicit confirmation.</summary>
    bool NeedsCliConfirmation { get; }
    /// <summary>Whether a saved credential is blocked from an insecure remote endpoint.</summary>
    bool NeedsSecureCredentialEndpoint { get; }

    /// <summary>Checks an unverified configuration once when the assistant is opened.</summary>
    void EnsureCheckWhenNeeded();

    /// <summary>Revalidates expired metadata when the UI is revisited, without generating a response.</summary>
    void RefreshMetadataIfNeeded();

    /// <summary>Retries an unsuccessful check at the user's request.</summary>
    void RetryCheck();

    /// <summary>Cancels a scheduled or active check.</summary>
    void CancelCheck();

    /// <summary>Most recent capability probe, used by Settings and assistant entry points to explain availability.</summary>
    Models.AiCapabilitySnapshot? Observation { get; }

    /// <summary>Raised (on the UI thread) whenever <see cref="IsAvailable"/> changes.</summary>
    event EventHandler? Changed;

    /// <summary>Re-verifies connectivity to the configured provider. Coalesces rapid calls.</summary>
    Task RefreshAsync(CancellationToken ct = default);
}
