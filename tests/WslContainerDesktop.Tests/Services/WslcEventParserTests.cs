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
using WslContainerDesktop.Services;
using Xunit;

namespace WslContainerDesktop.Tests.Services;

public sealed class WslcEventParserTests
{
    internal const long EventTime = 1797600655123456789;

    internal static string EventLine(string type, string action, string id,
        Dictionary<string, string>? attributes = null, long timeNano = EventTime) =>
        JsonSerializer.Serialize(new
        {
            Type = type, Action = action, Actor = new { ID = id, Attributes = attributes ?? [] }, timeNano,
        });

    [Theory]
    [InlineData("image", "delete", "sha256:abc", "delete")]
    [InlineData("image", "prune", "", "prune")]
    [InlineData("volume", "mount", "data", "mount")]
    [InlineData("container", "exec_start: sh -c exit 7", "abc", "exec_start")]
    [InlineData("container", "exec_create: true ", "abc", "exec_create")]
    [InlineData("container", "health_status:   unhealthy", "abc", "health_status: unhealthy")]
    public void ReadsActorAndActionFromStructuredFields(string type, string action, string id, string expectedAction)
    {
        Assert.True(WslcEventParser.TryParseLine(EventLine(type, action, id), out var evt));
        Assert.Equal(type, evt.Type);
        Assert.Equal(expectedAction, evt.Action);
        Assert.Equal(id, evt.ActorId);
        Assert.Equal(DateTimeOffset.UnixEpoch.AddTicks(17976006551234567), evt.Timestamp);
        Assert.Equal(89, evt.NanosecondRemainder);
    }

    [Fact]
    public void EscapedNewlinesInExecCommandsDoNotCreateRecordsOrEnterActivity()
    {
        const string marker = "private-command-argument";
        var command = $"exec_start: {marker}\r\n{EventLine("image", "pull", marker)}";
        var exec = EventLine("container", command, "actor", new() { ["execID"] = "run1", ["name"] = "web" });
        var next = EventLine("volume", "mount", "data", new() { ["label"] = "a, name=other\n(b=c)" });
        var events = WslcEventParser.ParseLines(exec + "\r\n" + next + "\n");

        Assert.Collection(events, evt =>
        {
            Assert.Equal("exec_start", evt.Action);
            Assert.Equal("actor", evt.ActorId);
            Assert.Equal("run1", evt.Attributes["execID"]);
            Assert.DoesNotContain(marker, JsonSerializer.Serialize(EngineEventActivity.ToActivityEvent(evt)));
        }, evt =>
        {
            Assert.Equal("data", evt.ActorId);
            Assert.Equal("a, name=other\n(b=c)", evt.Attributes["label"]);
        });
    }

    [Theory]
    [InlineData("not an event")]
    [InlineData("2026-10-07T09:30:55.367919946-04:00 container start abc")]
    [InlineData("[]")]
    [InlineData("""{"Type":"image","Action":"pull","Actor":{"ID":"abc","Attributes":{}}}""")]
    [InlineData("""{"Type":"image","Action":"pull","timeNano":1,"Actor":{"ID":"abc","Attributes":{"name":3}}}""")]
    [InlineData("""{"Type":"image","Action":"pull","timeNano":1,"Actor":{"ID":"abc","Attributes":{"name":"\uD800"}}}""")]
    public void InvalidOrUnstructuredRecordsAreNotAccepted(string line) =>
        Assert.False(WslcEventParser.TryParseLine(line, out _));
}
