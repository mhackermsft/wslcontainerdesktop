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

using System.Collections.ObjectModel;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using WslContainerDesktop.Models;
using WslContainerDesktop.Tray;

namespace WslContainerDesktop.Services;

/// <summary>
/// File-backed <see cref="IActivityLog"/>. Events live in
/// <c>%LOCALAPPDATA%\WslContainerDesktop\activity.json</c> next to the other app state and are
/// capped to the most recent <see cref="MaxEvents"/> entries. <see cref="Events"/> is bound to the
/// Activity page, so every mutation is marshalled to the UI thread by <see cref="Record"/> itself —
/// background callers such as the assistant's tool callback do not need to marshal first.
/// Load/persist failures never crash the app.
/// </summary>
public sealed class ActivityLog : IActivityLog
{
    private const int MaxEvents = 500;
    private const int MaxClearedFutureEvents = 10000;
    private const int MaxClearFileBytes = MaxClearedFutureEvents * 1024;

    private readonly string _settingsDirectory;
    private readonly string _activityFile;
    private readonly string _clearFile;
    private readonly Func<DateTimeOffset> _utcNow;
    private DateTimeOffset? _clearedAt;
    private List<ClearedIdentity> _clearedFutureEvents = [];

    // Retain only digests and timing/equivalence metadata, never cleared event evidence.
    private sealed record ClearedIdentity
    {
        public required string IdFingerprint { get; init; }
        public required DateTimeOffset Timestamp { get; init; }
        public int NanosecondRemainder { get; init; }
        public string? SourceFingerprint { get; init; }
        public string? LegacyFingerprint { get; init; }
        public string? StopFingerprint { get; init; }
        public ExitPairKind StopKind { get; init; }
    }

    private enum ExitPairKind { None, Die, BareStop }

    private sealed class ClearState
    {
        public DateTimeOffset? ClearedAt { get; set; }
        public List<ClearedIdentity>? ClearedFutureEvents { get; set; }
    }

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    private readonly StatusMonitor _monitor;
    private readonly IEngineEventStream _events;
    private readonly ILogger<ActivityLog> _logger;
    private readonly WslcSessionContext _sessionContext;

    // Baseline for snapshot diffing: last-seen state per container id, and last engine health.
    private readonly Dictionary<string, ContainerState> _lastContainerStates = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _lastContainerNames = new(StringComparer.Ordinal);
    private EngineHealth? _lastHealth;
    private AutomationSessionOwner? _lastOwner;
    private bool _attached;
    private bool _seeded;

    /// <summary>
    /// Gets the recent activity events displayed by the activity log UI.
    /// </summary>
    public ObservableCollection<ActivityEvent> Events { get; } = new();

    /// <summary>
    /// Initializes a new <c>ActivityLog</c> with the collaborators it needs from dependency injection.
    /// </summary>
    public ActivityLog(StatusMonitor monitor, IEngineEventStream events, ILogger<ActivityLog> logger,
        WslcSessionContext sessionContext)
        : this(monitor, events, logger, sessionContext, Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WslContainerDesktop"))
    {
    }

    internal ActivityLog(StatusMonitor monitor, IEngineEventStream events, ILogger<ActivityLog> logger,
        WslcSessionContext sessionContext, string settingsDirectory, Func<DateTimeOffset>? utcNow = null)
    {
        _monitor = monitor;
        _events = events;
        _logger = logger;
        _sessionContext = sessionContext;
        _settingsDirectory = settingsDirectory;
        _activityFile = Path.Combine(settingsDirectory, "activity.json");
        _clearFile = Path.Combine(settingsDirectory, "activity-clear.json");
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        Load();
    }

    /// <summary>
    /// Subscribes the activity log to monitor and engine event notifications.
    /// </summary>
    public void Attach()
    {
        if (_attached)
        {
            return;
        }

        _attached = true;
        _monitor.StatusChanged += OnStatusChanged;
        _events.EventReceived += OnEngineEventReceived;
        _sessionContext.SelectionChanged += OnSessionChanged;
        _sessionContext.EngineSettingChanged += OnSessionChanged;

        // Seed the baseline from the latest snapshot (if any) without emitting events, so the
        // first real transition after launch is what surfaces rather than a burst of "started".
        if (_monitor.Latest is { } latest)
        {
            SeedBaseline(latest);
            _seeded = true;
        }
    }

    /// <summary>
    /// Adds a general activity entry to the in-memory and persisted activity history.
    /// </summary>
    public void Record(ActivityEvent evt)
    {
        if (evt is null)
        {
            return;
        }

        // Events is bound directly to the Activity page, so mutating it off the UI thread raises
        // CollectionChanged into XAML on the wrong thread and throws a message-free COMException.
        // The assistant records tool approvals and outcomes from its background tool callback, so
        // marshal here rather than relying on every caller to remember.
        var dispatcher = _monitor.Dispatcher;
        if (dispatcher is not null && !dispatcher.HasThreadAccess)
        {
            if (dispatcher.TryEnqueue(() => RecordOnDispatcher(evt)))
            {
                return;
            }

            // The UI is gone (shutting down); keep the event out of the bound collection.
            _logger.LogDebug("Activity event dropped: the UI dispatcher is no longer accepting work.");
            return;
        }

        RecordOnDispatcher(evt);
    }

    private void RecordOnDispatcher(ActivityEvent evt)
    {
        if (IsAfterClear(evt.Timestamp, evt.NanosecondRemainder) && !WasCleared(evt) &&
            ActivityEventBatch.Insert(Events, evt, MaxEvents))
            Persist();
    }

    /// <summary>
    /// Adds an activity entry for an image pull.
    /// </summary>
    public void RecordImagePull(string reference, bool success, string? error = null, AutomationSessionOwner? owner = null)
    {
        var name = string.IsNullOrWhiteSpace(reference) ? "image" : reference.Trim();
        Record(new ActivityEvent
        {
            Category = ActivityCategory.Image,
            Kind = ActivityKind.ImagePulled,
            Title = success ? $"Pulled {name}" : $"Pull failed: {name}",
            Detail = success ? null : Trim(error),
            IsError = !success,
            SessionOwner = owner,
        });
    }

    /// <summary>
    /// Adds an activity entry for an image build.
    /// </summary>
    public void RecordImageBuild(string tag, bool success, string? error = null, AutomationSessionOwner? owner = null)
    {
        var name = string.IsNullOrWhiteSpace(tag) ? "image" : tag.Trim();
        Record(new ActivityEvent
        {
            Category = ActivityCategory.Image,
            Kind = ActivityKind.ImageBuilt,
            Title = success ? $"Built {name}" : $"Build failed: {name}",
            Detail = success ? null : Trim(error),
            IsError = !success,
            SessionOwner = owner,
        });
    }

    /// <summary>
    /// Adds an activity entry translated from a raw engine event.
    /// </summary>
    public void RecordEngineEvent(EngineEvent evt)
    {
        if (evt is not null)
            RecordEngineEvents([evt]);
    }

    /// <summary>Records multiple session-qualified engine events with one persistence operation.</summary>
    public void RecordEngineEvents(IReadOnlyList<EngineEvent> events)
    {
        ArgumentNullException.ThrowIfNull(events);
        var dispatcher = _monitor.Dispatcher;
        if (dispatcher is not null && !dispatcher.HasThreadAccess)
        {
            var snapshot = events.ToArray();
            if (!dispatcher.TryEnqueue(() => RecordEngineEventsOnDispatcher(snapshot)))
                _logger.LogDebug("Activity events dropped: the UI dispatcher is no longer accepting work.");
            return;
        }
        RecordEngineEventsOnDispatcher(events);
    }

    private void RecordEngineEventsOnDispatcher(IReadOnlyList<EngineEvent> events)
    {
        if (ActivityEventBatch.Apply(Events,
            events.Where(evt => IsAfterClear(evt.Timestamp, evt.NanosecondRemainder) && !WasCleared(evt)).ToArray(), MaxEvents))
            Persist();
    }

    /// <summary>
    /// Clears the in-memory and persisted activity history.
    /// </summary>
    public void Clear()
    {
        var now = _utcNow();
        var cutoff = _clearedAt is { } previous && previous > now ? previous : now;
        // Keep the adjacent tick so legacy rounding cannot make a cleared event look new.
        var oldestIdentityTicks = cutoff.UtcTicks - 1;
        var cleared = _clearedFutureEvents.Where(evt => evt.Timestamp.UtcTicks >= oldestIdentityTicks)
            .Concat(Events.Where(evt => evt.Timestamp.UtcTicks >= oldestIdentityTicks).Select(ClearIdentity))
            .DistinctBy(evt => evt.IdFingerprint).Take(MaxClearedFutureEvents + 1).ToList();
        if (cleared.Count > MaxClearedFutureEvents)
            throw new IOException("Too many future-dated activity entries to safely clear.");
        PersistClearBoundary(cutoff, cleared);
        _clearedAt = cutoff;
        _clearedFutureEvents = cleared;
        Events.Clear();
        Persist();
    }

    private bool IsAfterClear(DateTimeOffset timestamp, int nanosecondRemainder) =>
        _clearedAt is null || timestamp > _clearedAt ||
        (timestamp == _clearedAt && nanosecondRemainder > 0);

    private bool WasCleared(ActivityEvent evt)
    {
        if (_clearedFutureEvents.Count == 0)
            return false;
        var id = Fingerprint(evt.Id);
        var source = SourceFingerprint(evt.SourceEventKey, evt.SessionOwner);
        return _clearedFutureEvents.Any(entry => entry.IdFingerprint == id ||
            (source is not null && entry.SourceFingerprint == source));
    }

    private bool WasCleared(EngineEvent evt)
    {
        if (_clearedFutureEvents.Count == 0)
            return false;
        var source = SourceFingerprint(evt.StableKey, evt.SessionOwner);
        var legacy = LegacyFingerprint(evt.Type, evt.Action, evt.ActorId, evt.Attributes, evt.SessionOwner);
        var stop = StopFingerprint(evt.Type, evt.ActorId, evt.SessionOwner);
        var stopKind = StopKind(evt.Type, evt.Action, evt.Attributes);
        return _clearedFutureEvents.Any(entry =>
            (source is not null && entry.SourceFingerprint == source) ||
            (legacy is not null && entry.LegacyFingerprint == legacy &&
                ((entry.Timestamp == evt.Timestamp && entry.NanosecondRemainder == evt.NanosecondRemainder) ||
                 (entry.NanosecondRemainder == 0 && entry.Timestamp.UtcTicks == ActivityEventBatch.RoundedLegacyTicks(evt)))) ||
            (stop is not null && entry.StopFingerprint == stop &&
                ((entry.StopKind == ExitPairKind.Die && stopKind == ExitPairKind.BareStop) ||
                 (entry.StopKind == ExitPairKind.BareStop && stopKind == ExitPairKind.Die)) &&
                (entry.Timestamp - evt.Timestamp).Duration() <= EngineEventActivity.StopDieWindow));
    }

    private static ClearedIdentity ClearIdentity(ActivityEvent evt)
    {
        var stopKind = StopKind(evt.SourceType, evt.SourceAction, evt.Attributes);
        var stopFingerprint = stopKind == ExitPairKind.None
            ? null : StopFingerprint(evt.SourceType, evt.ActorId, evt.SessionOwner);
        return new()
        {
            IdFingerprint = Fingerprint(evt.Id),
            Timestamp = evt.Timestamp,
            NanosecondRemainder = evt.NanosecondRemainder,
            SourceFingerprint = SourceFingerprint(evt.SourceEventKey, evt.SessionOwner),
            LegacyFingerprint = evt.SourceEventKey is { Length: > 0 } key && key[0] != '{'
                ? LegacyFingerprint(evt.SourceType, evt.SourceAction, evt.ActorId, evt.Attributes, evt.SessionOwner) : null,
            StopFingerprint = stopFingerprint,
            StopKind = stopFingerprint is null ? ExitPairKind.None : stopKind,
        };
    }

    private static string Fingerprint<T>(T value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));

    private static string? OwnerIdentity(AutomationSessionOwner? owner) =>
        owner is null ? null : Fingerprint(new { Path = owner.ExecutablePath.ToUpperInvariant(), owner.SessionName });

    private static string? SourceFingerprint(string? key, AutomationSessionOwner? owner) =>
        string.IsNullOrEmpty(key) || owner is { IsValid: false } ? null :
            Fingerprint(new { Owner = OwnerIdentity(owner), Key = key });

    private static string? LegacyFingerprint(string? type, string? action, string? actor,
        IReadOnlyDictionary<string, string>? attributes, AutomationSessionOwner? owner) =>
        attributes is null || owner is { IsValid: false } ? null : Fingerprint(new
        {
            Owner = OwnerIdentity(owner), Type = type, Action = action, Actor = actor,
            Attributes = attributes.OrderBy(pair => pair.Key, StringComparer.Ordinal),
        });

    private static string? StopFingerprint(string? type, string? actor, AutomationSessionOwner? owner) =>
        !string.Equals(type, "container", StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(actor) ||
        owner is { IsValid: false } ? null : Fingerprint(new { Owner = OwnerIdentity(owner), Actor = actor });

    private static ExitPairKind StopKind(string? type, string? action, IReadOnlyDictionary<string, string>? attributes) =>
        !string.Equals(type, "container", StringComparison.OrdinalIgnoreCase) ? ExitPairKind.None :
        string.Equals(action, "die", StringComparison.OrdinalIgnoreCase) ? ExitPairKind.Die :
        string.Equals(action, "stop", StringComparison.OrdinalIgnoreCase) && attributes?.ContainsKey("exitCode") != true
            ? ExitPairKind.BareStop : ExitPairKind.None;

    private void OnEngineEventReceived(object? sender, EngineEvent e) => RecordEngineEvent(e);

    private void OnSessionChanged(object? sender, EventArgs e)
    {
        void ClearBaseline()
        {
            _seeded = false;
            _lastHealth = null;
            _lastOwner = null;
            _lastContainerStates.Clear();
            _lastContainerNames.Clear();
        }

        var dispatcher = _monitor.Dispatcher;
        if (dispatcher is null || dispatcher.HasThreadAccess)
            ClearBaseline();
        else if (!dispatcher.TryEnqueue(ClearBaseline))
            _logger.LogDebug("Could not clear activity baseline because the UI dispatcher is unavailable.");
    }

    private void OnStatusChanged(object? sender, EngineStatusSnapshot snapshot)
    {
        try
        {
            // The first snapshot we observe only establishes a baseline; emitting events for
            // everything already running/up at launch would spam the timeline.
            if (!_seeded)
            {
                SeedBaseline(snapshot);
                _seeded = true;
                return;
            }

            var changed = false;
            var owner = OwnerFor(snapshot);
            if (owner is not null)
                _lastOwner = owner;

            // Engine up/down transitions. Treat healthy/degraded as "up".
            var isUp = snapshot.Health is EngineHealth.Healthy or EngineHealth.Degraded;
            if (_lastHealth is { } prevHealth)
            {
                var wasUp = prevHealth is EngineHealth.Healthy or EngineHealth.Degraded;
                if (wasUp && snapshot.Health == EngineHealth.Down)
                {
                    Events.Insert(0, EngineEvent(ActivityKind.EngineDown,
                        "Default CLI session became unreachable", _lastOwner, isError: true));
                    changed = true;
                }
                else if (prevHealth == EngineHealth.Down && isUp)
                {
                    Events.Insert(0, EngineEvent(ActivityKind.EngineUp, "Default CLI session is reachable", _lastOwner));
                    changed = true;
                }
            }

            _lastHealth = snapshot.Health;

            // Only diff containers while the engine stays up; a down/up bounce would otherwise
            // report every container as removed then re-created.
            if (isUp)
            {
                changed |= DiffContainers(snapshot.Containers, _lastOwner, emitEvents: !_events.IsConnected);
            }
            // While the engine is down we neither diff nor clear the baseline. Keeping the
            // last-known container states means the first healthy snapshot after recovery is
            // compared against them, so still-running containers produce no spurious "started"
            // events (only genuine changes during the outage are reported).

            if (changed)
            {
                while (Events.Count > MaxEvents)
                {
                    Events.RemoveAt(Events.Count - 1);
                }

                Persist();
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to process activity snapshot.");
        }
    }

    private bool DiffContainers(IReadOnlyList<ContainerInfo> containers, AutomationSessionOwner? owner, bool emitEvents)
    {
        var changed = false;
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var c in containers)
        {
            if (string.IsNullOrEmpty(c.Id))
            {
                continue;
            }

            seen.Add(c.Id);
            var name = string.IsNullOrWhiteSpace(c.Name) ? c.ShortId : c.Name;
            _lastContainerNames[c.Id] = name;

            if (!_lastContainerStates.TryGetValue(c.Id, out var prev))
            {
                // Newly observed container. Running => started; anything else => created.
                if (emitEvents)
                {
                    var kind = c.State == ContainerState.Running ? ActivityKind.ContainerStarted : ActivityKind.ContainerCreated;
                    var verb = kind == ActivityKind.ContainerStarted ? "started" : "created";
                    Events.Insert(0, ContainerEvent(kind, $"{name} {verb}", c.Id, c.ShortId, owner));
                    changed = true;
                }
            }
            else if (prev != c.State)
            {
                if (c.State == ContainerState.Running && prev != ContainerState.Running)
                {
                    if (emitEvents)
                    {
                        Events.Insert(0, ContainerEvent(ActivityKind.ContainerStarted, $"{name} started", c.Id, c.ShortId, owner));
                        changed = true;
                    }
                }
                else if (prev == ContainerState.Running && c.State != ContainerState.Running)
                {
                    if (emitEvents)
                    {
                        Events.Insert(0, ContainerEvent(ActivityKind.ContainerStopped, $"{name} stopped", c.Id, c.ShortId, owner));
                        changed = true;
                    }
                }
            }

            _lastContainerStates[c.Id] = c.State;
        }

        // Any id present last time but gone now was removed.
        foreach (var id in _lastContainerStates.Keys.Where(id => !seen.Contains(id)).ToList())
        {
            var name = _lastContainerNames.TryGetValue(id, out var n) ? n : (id.Length > 12 ? id[..12] : id);
            var shortId = id.Length > 12 ? id[..12] : id;
            if (emitEvents)
            {
                Events.Insert(0, ContainerEvent(ActivityKind.ContainerRemoved, $"{name} removed", id, shortId, owner));
                changed = true;
            }

            _lastContainerStates.Remove(id);
            _lastContainerNames.Remove(id);
        }

        return changed;
    }

    private void SeedBaseline(EngineStatusSnapshot snapshot)
    {
        _lastHealth = snapshot.Health;
        _lastOwner = OwnerFor(snapshot);
        _lastContainerStates.Clear();
        _lastContainerNames.Clear();
        if (snapshot.Health is EngineHealth.Healthy or EngineHealth.Degraded)
        {
            foreach (var c in snapshot.Containers)
            {
                if (string.IsNullOrEmpty(c.Id))
                {
                    continue;
                }

                _lastContainerStates[c.Id] = c.State;
                _lastContainerNames[c.Id] = string.IsNullOrWhiteSpace(c.Name) ? c.ShortId : c.Name;
            }
        }
    }

    private AutomationSessionOwner? OwnerFor(EngineStatusSnapshot snapshot)
    {
        if (snapshot.Session is null || string.IsNullOrWhiteSpace(snapshot.ExecutablePath))
            return null;
        var target = _sessionContext.Capture();
        var name = target.Name ?? WslcSessionActionGuard.ResolveDefaultSessionName();
        return string.Equals(name, snapshot.Session.Name, StringComparison.Ordinal)
            ? AutomationSessionOwner.Capture(snapshot.ExecutablePath, target) : null;
    }

    private static ActivityEvent EngineEvent(ActivityKind kind, string title, AutomationSessionOwner? owner, bool isError = false) => new()
    {
        Category = ActivityCategory.Engine,
        Kind = kind,
        Title = title,
        SessionOwner = owner,
        IsError = isError,
    };

    private static ActivityEvent ContainerEvent(ActivityKind kind, string title, string id, string shortId, AutomationSessionOwner? owner) => new()
    {
        Category = ActivityCategory.Container,
        Kind = kind,
        Title = title,
        Detail = shortId,
        ContainerId = id,
        SessionOwner = owner,
    };

    private static string? Trim(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var t = text.Trim();
        return t.Length > 200 ? t[..200] + "…" : t;
    }

    private void Load()
    {
        try
        {
            if (File.Exists(_clearFile))
            {
                using var stream = new FileStream(_clearFile, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (stream.Length > MaxClearFileBytes)
                    throw new JsonException("Activity clear state is too large.");
                using var reader = new StreamReader(stream);
                var json = reader.ReadToEnd();
                using var document = JsonDocument.Parse(json);
                if (document.RootElement.ValueKind == JsonValueKind.String)
                    _clearedAt = document.RootElement.GetDateTimeOffset();
                else
                {
                    if (document.RootElement.ValueKind != JsonValueKind.Object ||
                        !document.RootElement.TryGetProperty(nameof(ClearState.ClearedFutureEvents), out var identities) ||
                        identities.ValueKind != JsonValueKind.Array ||
                        identities.GetArrayLength() > MaxClearedFutureEvents)
                        throw new JsonException("Invalid activity clear state.");
                    var state = JsonSerializer.Deserialize<ClearState>(json, SerializerOptions);
                    if (state?.ClearedAt is null || state.ClearedFutureEvents is null ||
                        state.ClearedFutureEvents.Any(evt => evt is null || !ValidFingerprint(evt.IdFingerprint) ||
                            evt.NanosecondRemainder is < 0 or > 99 || !Enum.IsDefined(evt.StopKind) ||
                            !ValidOptionalFingerprint(evt.SourceFingerprint) ||
                            !ValidOptionalFingerprint(evt.LegacyFingerprint) ||
                            !ValidOptionalFingerprint(evt.StopFingerprint) ||
                            (evt.StopKind != ExitPairKind.None && evt.StopFingerprint is null)))
                        throw new JsonException("Invalid activity clear state.");
                    _clearedAt = state.ClearedAt;
                    _clearedFutureEvents = state.ClearedFutureEvents;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load activity clear boundary from {Path}.", _clearFile);
        }
        try
        {
            if (!File.Exists(_activityFile))
            {
                return;
            }

            var json = File.ReadAllText(_activityFile);
            var loaded = JsonSerializer.Deserialize<List<ActivityEvent>>(json, SerializerOptions);
            if (loaded is null)
            {
                return;
            }

            // Stored newest-first. Sort anyway (stable, so equal times keep their order) to repair
            // files written before events were inserted by time.
            foreach (var evt in loaded.Where(e => e is not null && IsAfterClear(e.Timestamp, e.NanosecondRemainder) && !WasCleared(e))
                .OrderByDescending(e => e.Timestamp)
                .ThenByDescending(e => e.NanosecondRemainder).Take(MaxEvents))
            {
                Events.Add(evt);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load activity log from {Path}; starting empty.", _activityFile);
        }
    }

    private static bool ValidFingerprint(string? value) =>
        value is { Length: 64 } && value.All(char.IsAsciiHexDigit);

    private static bool ValidOptionalFingerprint(string? value) => value is null || ValidFingerprint(value);

    private void PersistClearBoundary(DateTimeOffset cutoff, List<ClearedIdentity> cleared)
    {
        try
        {
            Directory.CreateDirectory(_settingsDirectory);
            var temporary = _clearFile + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(new ClearState
            {
                ClearedAt = cutoff,
                ClearedFutureEvents = cleared,
            }, SerializerOptions));
            File.Move(temporary, _clearFile, overwrite: true);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to save activity clear boundary to {Path}.", _clearFile);
            throw new IOException("Failed to save the activity clear boundary.", ex);
        }
    }

    private void Persist()
    {
        try
        {
            Directory.CreateDirectory(_settingsDirectory);
            var json = JsonSerializer.Serialize(Events.ToList(), SerializerOptions);
            File.WriteAllText(_activityFile, json);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to save activity log to {Path}.", _activityFile);
        }
    }
}
