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

using System.Text.Json.Serialization;

using WslContainerDesktop.Services;

namespace WslContainerDesktop.Models;

/// <summary>High-level grouping used by the activity feed for filtering and iconography.</summary>
public enum ActivityCategory
{
    /// <summary>Represents the engine option.</summary>
    Engine,
    /// <summary>Represents the container option.</summary>
    Container,
    /// <summary>Represents the image option.</summary>
    Image,
    /// <summary>Represents the network option.</summary>
    Network,
    /// <summary>Represents the assistant option.</summary>
    Assistant,
    /// <summary>An engine event without a recognized resource category.</summary>
    Event,
}

/// <summary>The specific thing that happened, used to pick a glyph and phrasing.</summary>
public enum ActivityKind
{
    /// <summary>Represents the engine up option.</summary>
    EngineUp,
    /// <summary>Represents the engine down option.</summary>
    EngineDown,
    /// <summary>Represents the container created option.</summary>
    ContainerCreated,
    /// <summary>Represents the container started option.</summary>
    ContainerStarted,
    /// <summary>Represents the container stopped option.</summary>
    ContainerStopped,
    /// <summary>Represents the container removed option.</summary>
    ContainerRemoved,
    /// <summary>Represents the network created option.</summary>
    NetworkCreated,
    /// <summary>Represents the network connected option.</summary>
    NetworkConnected,
    /// <summary>Represents the network disconnected option.</summary>
    NetworkDisconnected,
    /// <summary>Represents the network removed option.</summary>
    NetworkRemoved,
    /// <summary>Represents the image pulled option.</summary>
    ImagePulled,
    /// <summary>Represents the image built option.</summary>
    ImageBuilt,
    /// <summary>Represents the assistant tool invoked option.</summary>
    AssistantToolInvoked,
    /// <summary>Represents the assistant approval approved option.</summary>
    AssistantApprovalApproved,
    /// <summary>Represents the assistant approval rejected option.</summary>
    AssistantApprovalRejected,
    /// <summary>A container health check changed state (WSL 3.0.2+ <c>health_status</c> events).</summary>
    ContainerHealth,
    /// <summary>A raw engine action with no app-defined success or lifecycle meaning.</summary>
    UnrecognizedEvent,
}

/// <summary>
/// A single entry in the activity feed. Events are synthesized from engine snapshot diffs
/// (container lifecycle + engine up/down) and from image pull/build outcomes. Instances are
/// persisted to JSON so the timeline survives app restarts.
/// </summary>
public sealed class ActivityEvent
{
    /// <summary>
    /// Returns the event title. List controls use this as each row's screen-reader name;
    /// without it Narrator announces the .NET type name instead.
    /// </summary>
    public override string ToString() => string.IsNullOrEmpty(SessionDisplay)
        ? DisplayTitle : $"{DisplayTitle} · {SessionDisplay}";

    /// <summary>Gets or sets the id.</summary>
    public string Id { get; init; } = Guid.NewGuid().ToString("N");

    /// <summary>Gets or sets the timestamp.</summary>
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.Now;

    /// <summary>Nanoseconds below the timestamp's 100 ns tick precision (0-99).</summary>
    public int NanosecondRemainder { get; init; }

    /// <summary>Gets or sets the category.</summary>
    public ActivityCategory Category { get; init; }

    /// <summary>Gets or sets the kind.</summary>
    public ActivityKind Kind { get; init; }

    /// <summary>Primary line, e.g. "nginx started" or "Pulled alpine:latest".</summary>
    public string Title { get; init; } = string.Empty;

    /// <summary>Optional secondary line, e.g. a short id or an error message.</summary>
    public string? Detail { get; init; }

    /// <summary>Localized display projection; the persisted event evidence remains unchanged.</summary>
    [JsonIgnore]
    public string DisplayTitle
    {
        get
        {
            if (SourceType is null || SourceAction is null)
                return UiText.Translate(Title);
            if (Attributes is null)
                return Title;

            var source = new EngineEvent
            {
                Type = SourceType, Action = SourceAction, ActorId = ActorId ?? string.Empty, Attributes = Attributes,
            };
            return source.HealthStatus?.ToLowerInvariant() switch
            {
                "healthy" => UiText.Get("Activity_HealthHealthy", "{0} is healthy", source.DisplayName),
                "unhealthy" => UiText.Get("Activity_HealthUnhealthy", "{0} is unhealthy", source.DisplayName),
                "starting" => UiText.Get("Activity_HealthStarting", "{0} is starting", source.DisplayName),
                { } => UiText.Get("Activity_HealthStatus", "{0} health: {1}", source.DisplayName, source.HealthStatus),
                _ when source.DisplayName.Length == 0 =>
                    UiText.Get("Activity_SourceEventWithoutActor", "{0} {1}", SourceType, SourceAction),
                _ => UiText.Get("Activity_SourceEvent", "{0} {1}: {2}", SourceType, SourceAction, source.DisplayName),
            };
        }
    }

    /// <summary>Known app-owned messages are localized; unknown external diagnostic lines are preserved.</summary>
    [JsonIgnore]
    public string? DisplayDetail => SourceType is not null || Detail is null ? Detail : UiText.TranslateLines(Detail);

    /// <summary>Gets or sets the source event key.</summary>
    public string? SourceEventKey { get; init; }

    /// <summary>Gets or sets the source type.</summary>
    public string? SourceType { get; init; }

    /// <summary>Gets or sets the source action.</summary>
    public string? SourceAction { get; init; }

    /// <summary>Gets or sets the actor id.</summary>
    public string? ActorId { get; init; }

    /// <summary>Gets or sets the container id.</summary>
    public string? ContainerId { get; init; }

    /// <summary>Originating engine and session for a session-qualified engine event.</summary>
    public AutomationSessionOwner? SessionOwner { get; init; }

    /// <summary>Originating session, when known, without altering persisted event evidence.</summary>
    [JsonIgnore]
    public string SessionDisplay => SessionOwner?.IsValid == true
        ? UiText.Get("Activity_EventSession", "Session: {0}", SessionOwner.SessionName ??
            UiText.Get("WslEngine_Session_Default", "Default CLI session"))
        : string.Empty;

    /// <summary>Gets or sets the attributes.</summary>
    public IReadOnlyDictionary<string, string> Attributes { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>True for failures (pull/build errors), which render with an error accent.</summary>
    public bool IsError { get; init; }

    /// <summary>Segoe MDL2 glyph for the row icon.</summary>
    [JsonIgnore]
    public string Glyph => Kind switch
    {
        ActivityKind.EngineUp => "\uE73E",        // completed check
        ActivityKind.EngineDown => "\uEB90",      // error badge
        ActivityKind.ContainerCreated => "\uE710", // add
        ActivityKind.ContainerStarted => "\uE768", // play
        ActivityKind.ContainerStopped => "\uE71A", // stop
        ActivityKind.ContainerRemoved => "\uE74D", // delete
        ActivityKind.NetworkCreated => "\uE968",
        ActivityKind.NetworkConnected => "\uE839",
        ActivityKind.NetworkDisconnected => "\uE711",
        ActivityKind.NetworkRemoved => "\uE74D",
        ActivityKind.ImagePulled => "\uE896",      // download
        ActivityKind.ImageBuilt => "\uE9F9",       // build
        ActivityKind.AssistantToolInvoked => "\uE8D4", // robot
        ActivityKind.AssistantApprovalApproved => "\uE8FB", // accept
        ActivityKind.AssistantApprovalRejected => "\uE711", // cancel
        ActivityKind.ContainerHealth => "\uEB52",  // heart
        _ => "\uE9D9",
    };

    /// <summary>Short category label shown as a chip.</summary>
    [JsonIgnore]
    public string CategoryLabel => Category switch
    {
        ActivityCategory.Engine => UiText.Get("Common_Text0237", "Engine"),
        ActivityCategory.Container => UiText.Get("Common_Text0238", "Container"),
        ActivityCategory.Image => UiText.Get("Common_Text0240", "Image"),
        ActivityCategory.Network => UiText.Get("Common_Text0239", "Network"),
        ActivityCategory.Assistant => UiText.Get("Common_Text0428", "AI assistant"),
        _ => UiText.Get("Common_Text0429", "Event"),
    };

    /// <summary>Absolute local date and time shown on the row (e.g. "Jul 15, 2026 2:00:21 PM").</summary>
    [JsonIgnore]
    public string TimestampLabel => Timestamp.ToLocalTime().ToString("G", System.Globalization.CultureInfo.CurrentUICulture);

    /// <summary>
    /// Where an event with <paramref name="timestamp"/> belongs in a newest-first list: after every
    /// strictly newer entry, so events that arrive late (back-filled history, a replay after the
    /// live stream reconnects) still land in time order. At equal times, newer arrivals go first.
    /// </summary>
    public static int NewestFirstInsertIndex(IReadOnlyList<ActivityEvent> events, DateTimeOffset timestamp,
        int nanosecondRemainder = 0)
    {
        var index = 0;
        while (index < events.Count && (events[index].Timestamp > timestamp ||
            (events[index].Timestamp == timestamp && events[index].NanosecondRemainder > nanosecondRemainder)))
        {
            index++;
        }

        return index;
    }
}
