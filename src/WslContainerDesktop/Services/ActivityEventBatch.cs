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
using WslContainerDesktop.Models;

namespace WslContainerDesktop.Services;

/// <summary>Applies owner-qualified engine events to the bounded, newest-first activity list.</summary>
internal static class ActivityEventBatch
{
    internal static bool Apply(ObservableCollection<ActivityEvent> entries, IReadOnlyList<EngineEvent> events, int limit)
    {
        var changed = false;
        foreach (var evt in events)
        {
            var owner = evt.SessionOwner;
            var sameSession = entries.Where(entry => EngineEventActivity.HasSameOwner(entry, owner)).ToArray();
            var key = evt.StableKey;
            if (sameSession.Any(entry => entry.SourceEventKey == key) ||
                EngineEventActivity.IsRedundantStop(evt, sameSession))
                continue;
            if (sameSession.FirstOrDefault(entry => MatchesLegacyEvent(entry, evt)) is { } legacy)
            {
                entries.Remove(legacy);
                changed = true;
            }
            if (EngineEventActivity.FindSupersededStop(evt, sameSession) is { } stop)
            {
                entries.Remove(stop);
                changed = true;
            }
            changed |= Insert(entries, EngineEventActivity.ToActivityEvent(evt, owner), limit);
        }
        return changed;
    }

    private static bool MatchesLegacyEvent(ActivityEvent entry, EngineEvent evt) =>
        entry.SourceEventKey is { Length: > 0 } key && key[0] != '{' &&
        (entry.Timestamp == evt.Timestamp && entry.NanosecondRemainder == evt.NanosecondRemainder ||
            entry.NanosecondRemainder == 0 && entry.Timestamp.UtcTicks == RoundedLegacyTicks(evt)) &&
        entry.SourceType == evt.Type && entry.SourceAction == evt.Action && entry.ActorId == evt.ActorId &&
        entry.Attributes is { } attributes && attributes.Count == evt.Attributes.Count &&
        attributes.All(pair => evt.Attributes.TryGetValue(pair.Key, out var value) && pair.Value == value);

    // The text parser's DateTimeOffset.TryParse rounded fractions to the nearest tick, ties to even.
    internal static long RoundedLegacyTicks(EngineEvent evt)
    {
        var ticks = evt.Timestamp.UtcTicks;
        return evt.NanosecondRemainder > 50 || (evt.NanosecondRemainder == 50 && (ticks & 1) != 0)
            ? ticks + 1
            : ticks;
    }

    internal static bool Insert(ObservableCollection<ActivityEvent> entries, ActivityEvent evt, int limit)
    {
        var index = ActivityEvent.NewestFirstInsertIndex(entries, evt.Timestamp, evt.NanosecondRemainder);
        if (index >= limit)
            return false;
        entries.Insert(index, evt);
        while (entries.Count > limit)
            entries.RemoveAt(entries.Count - 1);
        return true;
    }
}
