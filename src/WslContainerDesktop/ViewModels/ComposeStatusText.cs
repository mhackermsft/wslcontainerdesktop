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

using WslContainerDesktop.Models;
using WslContainerDesktop.Services;

namespace WslContainerDesktop.ViewModels;

internal static class ComposeStatusText
{
    internal static string Inventory(int count, bool incomplete, bool sessionChanged,
        string? error, IReadOnlyList<string> warnings)
    {
        var messages = new List<string>
        {
            count == 0
                ? UiText.Get("Workload_Text_No_compose_projects_Import_one_to_5185a1",
                    "No compose projects. Import one to get started.")
                : UiText.Get("Workload_Text_0_project_s_53276f", "{0} project(s)", count),
        };
        if (sessionChanged || error is not null)
            messages.Add(UiText.Get("Compose_StatusContainerUnavailable", "Container status unavailable: {0}",
                sessionChanged ? UiText.Get("CombinedSession_ActionSessionChanged",
                    "The session changed or is no longer available; refresh before taking action.") : error));
        else if (incomplete)
            messages.Add(UiText.Get("Compose_StatusSessionsUnavailable",
                "Some project sessions could not be read; their status is unavailable."));
        if (warnings.Count > 0)
            messages.Add(UiText.Get("Compose_StatusNetworkAttention", "Network attention: {0}", string.Join("; ", warnings)));
        return string.Join(" ", messages);
    }

    internal static string ServiceProgress(ComposeLifecycleOperation operation, string project) => operation switch
    {
        ComposeLifecycleOperation.Up => UiText.Get("Compose_ServiceProgressUp",
            "Applying selected services in \"{0}\"…", project),
        ComposeLifecycleOperation.Restart => UiText.Get("Compose_ServiceProgressRestart",
            "Restarting selected services in \"{0}\"…", project),
        ComposeLifecycleOperation.Stop => UiText.Get("Compose_ServiceProgressStop",
            "Stopping selected services in \"{0}\"…", project),
        ComposeLifecycleOperation.Down => UiText.Get("Compose_ServiceProgressDown",
            "Removing selected service containers in \"{0}\"…", project),
        _ => throw new ArgumentOutOfRangeException(nameof(operation), operation, null),
    };

    internal static string ServiceResult(ComposeLifecycleOperation operation, string project, bool success, int started) =>
        (operation, success) switch
        {
            (ComposeLifecycleOperation.Up, true) => UiText.Get("Compose_ServiceResultUp",
                "Applied selected services in \"{0}\" — {1} instance(s) started.", project, started),
            (ComposeLifecycleOperation.Up, false) => UiText.Get("Compose_ServiceResultUpPartial",
                "Applying selected services in \"{0}\" was incomplete; {1} instance(s) started.", project, started),
            (ComposeLifecycleOperation.Restart, true) => UiText.Get("Compose_ServiceResultRestart",
                "Restarted selected services in \"{0}\" — {1} instance(s) started.", project, started),
            (ComposeLifecycleOperation.Restart, false) => UiText.Get("Compose_ServiceResultRestartPartial",
                "Restarting selected services in \"{0}\" was incomplete; {1} instance(s) started.", project, started),
            (ComposeLifecycleOperation.Stop, true) => UiText.Get("Compose_ServiceResultStop",
                "Stopped selected services in \"{0}\".", project),
            (ComposeLifecycleOperation.Stop, false) => UiText.Get("Compose_ServiceResultStopPartial",
                "Stopping selected services in \"{0}\" was incomplete; some services failed.", project),
            (ComposeLifecycleOperation.Down, true) => UiText.Get("Compose_ServiceResultDown",
                "Removed selected service containers in \"{0}\".", project),
            (ComposeLifecycleOperation.Down, false) => UiText.Get("Compose_ServiceResultDownPartial",
                "Removing selected service containers in \"{0}\" was incomplete; some services failed.", project),
            _ => throw new ArgumentOutOfRangeException(nameof(operation), operation, null),
        };

    internal static string Review(ComposeReviewOutcome outcome) => outcome.Kind switch
    {
        ComposeReviewOutcomeKind.Applied => UiText.Get("Compose_ReviewApplied", "Reviewed plan applied."),
        ComposeReviewOutcomeKind.PartialFailure when outcome.PreparationOrExecutionMayBePartial =>
            UiText.Get("Compose_ReviewFailedPartial",
                "Apply failed. Preparation or execution may have completed partially; refresh actual state and review again. Technical values withheld."),
        ComposeReviewOutcomeKind.PartialFailure => UiText.Get("Compose_ReviewIncomplete",
            "Apply incomplete; review actual state before retrying."),
        ComposeReviewOutcomeKind.Cancelled when outcome.PreparationOrExecutionMayBePartial =>
            UiText.Get("Compose_ReviewCancelledPartial",
                "Apply cancelled. Preparation or execution may have completed partially; refresh actual state before retrying."),
        ComposeReviewOutcomeKind.Cancelled when outcome.Execution is not null =>
            UiText.Get("Compose_ReviewCancelledAfterExecution", "Apply cancelled; refresh actual state before retrying."),
        ComposeReviewOutcomeKind.Cancelled => UiText.Get("Compose_ReviewCancelled",
            "Review cancelled. No new apply was authorized."),
        ComposeReviewOutcomeKind.Stale => UiText.Get("Compose_ReviewStale",
            "Inventory, capabilities or saved settings changed. Nothing applied; review again."),
        ComposeReviewOutcomeKind.Blocked => UiText.Get("Compose_ReviewBlocked",
            "Compatibility checks blocked deployment. Resolve the blockers and review again."),
        ComposeReviewOutcomeKind.AlreadyUsed => UiText.Get("Compose_ReviewAlreadyUsed",
            "This review was already consumed. Create a fresh review."),
        ComposeReviewOutcomeKind.ForeignToken => UiText.Get("Compose_ReviewForeign",
            "This review belongs to another supervisor. Create a fresh review."),
        ComposeReviewOutcomeKind.Expired => UiText.Get("Compose_ReviewExpired",
            "This review expired after ten minutes. Nothing applied; create a fresh review."),
        _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome.Kind, null),
    };
}
