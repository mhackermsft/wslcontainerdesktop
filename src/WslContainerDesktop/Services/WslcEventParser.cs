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

using System.Text.Json;
using Microsoft.Extensions.Logging;
using WslContainerDesktop.Models;

namespace WslContainerDesktop.Services;

/// <summary>Parses newline-delimited objects from <c>wslc events --format json</c>.</summary>
public static class WslcEventParser
{
    internal static IReadOnlyList<string> Command { get; } = ["events", "--format", "json"];

    /// <summary>Reads event records without interpreting escaped newlines as record separators.</summary>
    public static IReadOnlyList<EngineEvent> ParseLines(string text, ILogger? logger = null)
    {
        using var reader = new StringReader(text);
        var events = new List<EngineEvent>();
        while (reader.ReadLine() is { } line)
        {
            if (TryParseLine(line, out var evt, logger))
                events.Add(evt);
        }

        return events;
    }

    /// <summary>Attempts to parse one structured event without logging its payload.</summary>
    public static bool TryParseLine(string? line, out EngineEvent evt, ILogger? logger = null)
    {
        evt = new EngineEvent();
        if (string.IsNullOrWhiteSpace(line))
            return false;

        try
        {
            using var document = JsonDocument.Parse(line, new JsonDocumentOptions { MaxDepth = 8 });
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object &&
                ReadString(root, "Type") is { Length: > 0 } type &&
                ReadString(root, "Action") is { Length: > 0 } action &&
                root.TryGetProperty("timeNano", out var time) && time.ValueKind == JsonValueKind.Number &&
                time.TryGetInt64(out var nanos) && nanos >= 0 &&
                root.TryGetProperty("Actor", out var actor) && actor.ValueKind == JsonValueKind.Object &&
                ReadString(actor, "ID") is { } id &&
                (id.Length > 0 || action.Equals("prune", StringComparison.OrdinalIgnoreCase)) &&
                actor.TryGetProperty("Attributes", out var attrs) && attrs.ValueKind == JsonValueKind.Object)
            {
                var attributes = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var attribute in attrs.EnumerateObject())
                {
                    if (attribute.Value.ValueKind != JsonValueKind.String ||
                        !attributes.TryAdd(attribute.Name, attribute.Value.GetString()!))
                    {
                        logger?.LogDebug("Skipping wslc event with invalid attributes.");
                        return false;
                    }
                }

                evt = new EngineEvent
                {
                    Timestamp = DateTimeOffset.UnixEpoch.AddTicks(nanos / 100),
                    NanosecondRemainder = (int)(nanos % 100),
                    Type = type,
                    Action = NormalizeAction(action),
                    ActorId = id,
                    Attributes = attributes,
                };
                return true;
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            // JsonElement string decoding can throw InvalidOperationException for invalid Unicode.
            // Do not log exceptions or input: either can expose event payloads.
        }

        logger?.LogDebug("Skipping malformed wslc JSON event.");
        return false;
    }

    private static string? ReadString(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string NormalizeAction(string action)
    {
        var colon = action.IndexOf(':');
        if (colon < 0)
            return action;

        var verb = action[..colon];
        if (verb.Equals("exec_create", StringComparison.OrdinalIgnoreCase) ||
            verb.Equals("exec_start", StringComparison.OrdinalIgnoreCase))
            return verb;

        return verb.Equals("health_status", StringComparison.OrdinalIgnoreCase)
            ? $"{verb}: {action[(colon + 1)..].Trim()}"
            : action;
    }
}
