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

#if WINDOWS
using System.Diagnostics;
using System.Reflection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using WslContainerDesktop.Models;
using WslContainerDesktop.Services;
using Xunit;

namespace WslContainerDesktop.Tests.Services;

public sealed class EngineEventStreamSessionTests
{
    [Fact]
    public async Task StartingAfterDefaultPauseDoesNotLaunchButAnotherSessionCanConnect()
    {
        using var stub = new WslcStub();
        var settings = DispatchProxy.Create<ISettingsService, WslcCapabilitiesServiceTests.SettingsProxy>();
        settings.WslcPath = stub.Quiet;
        var requirements = NetworkTestProxy.Create<IWslRequirementService>((method, _) => method.Name switch
        {
            "get_Current" => WslRequirementStatus.Ok("synthetic"),
            "add_Changed" or "remove_Changed" => null,
            _ => throw new InvalidOperationException(method.Name),
        });
        var context = new WslcSessionContext();
        using var stream = new EngineEventStream(settings, requirements, action =>
        {
            action();
            return true;
        }, NullLogger<EngineEventStream>.Instance, context);
        var runOnce = typeof(EngineEventStream).GetMethod("RunOnceAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;

        context.PauseDefaultSession(stub.Quiet);
        var paused = (Task<int?>)runOnce.Invoke(stream, [CancellationToken.None])!;
        Assert.Null(await paused);
        Assert.Empty(stub.Invocations(stub.Quiet));

        context.Select("another");
        var named = (Task<int?>)runOnce.Invoke(stream, [CancellationToken.None])!;
        Assert.Equal(0, await named);
        Assert.Equal(["--session another events --format json"], stub.Invocations(stub.Quiet));
    }

    [Fact]
    public async Task PauseDuringProcessCreationPreventsAStaleStreamFromStarting()
    {
        using var stub = new WslcStub();
        using var finishCreation = new ManualResetEventSlim();
        using var finishNotification = new ManualResetEventSlim();
        var creating = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var paused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var context = new WslcSessionContext();
        context.DefaultSessionStopChanged += (_, _) =>
        {
            paused.TrySetResult();
            if (!finishNotification.Wait(TimeSpan.FromSeconds(15)))
                throw new TimeoutException("The pause notification was not released.");
        };
        var pathReads = 0;
        var settings = NetworkTestProxy.Create<ISettingsService>((method, _) =>
        {
            if (method.Name == "get_WslcPath")
            {
                if (Interlocked.Increment(ref pathReads) == 3)
                {
                    creating.TrySetResult();
                    if (!finishCreation.Wait(TimeSpan.FromSeconds(15)))
                        throw new TimeoutException("Process creation was not released.");
                }
                return stub.Quiet;
            }
            return method.Name is "add_Changed" or "remove_Changed"
                ? null : throw new InvalidOperationException(method.Name);
        });
        var requirements = NetworkTestProxy.Create<IWslRequirementService>((method, _) => method.Name switch
        {
            "get_Current" => WslRequirementStatus.Ok("synthetic"),
            "add_Changed" or "remove_Changed" => null,
            _ => throw new InvalidOperationException(method.Name),
        });
        var logger = new ExitLogger();
        using var stream = new EngineEventStream(settings, requirements, action =>
        {
            action();
            return true;
        }, logger, context);
        Task? pauseTask = null;
        try
        {
            stream.Start();
            await creating.Task.WaitAsync(TimeSpan.FromSeconds(15));
            pauseTask = Task.Run(() => context.PauseDefaultSession(stub.Quiet));
            await paused.Task.WaitAsync(TimeSpan.FromSeconds(15));
            finishCreation.Set();
            await logger.Exited.Task.WaitAsync(TimeSpan.FromSeconds(15));
            Assert.Empty(stub.Invocations(stub.Quiet));
        }
        finally
        {
            finishCreation.Set();
            finishNotification.Set();
            if (pauseTask is not null)
                await pauseTask.WaitAsync(TimeSpan.FromSeconds(15));
        }
    }

    [Fact]
    public async Task IntentionalDefaultStopPausesReconnectWithoutStoppingAnotherSession()
    {
        using var stub = new WslcStub();
        var settings = DispatchProxy.Create<ISettingsService, WslcCapabilitiesServiceTests.SettingsProxy>();
        settings.WslcPath = stub.Quiet;
        var requirements = NetworkTestProxy.Create<IWslRequirementService>((method, _) => method.Name switch
        {
            "get_Current" => WslRequirementStatus.Ok("synthetic"),
            "add_Changed" or "remove_Changed" => null,
            _ => throw new InvalidOperationException(method.Name),
        });
        var context = new WslcSessionContext();
        using var stream = new EngineEventStream(settings, requirements, action =>
        {
            action();
            return true;
        }, NullLogger<EngineEventStream>.Instance, context);

        stream.Start();
        await WaitForAsync(() => stub.Invocations(stub.Quiet).Length > 0);
        context.PauseDefaultSession(stub.Quiet);
        await Task.Delay(500);
        var stoppedCount = stub.Invocations(stub.Quiet).Length;
        await Task.Delay(2500);
        Assert.Equal(stoppedCount, stub.Invocations(stub.Quiet).Length);

        context.Select("another");
        stream.Restart();
        await WaitForAsync(() => stub.Invocations(stub.Quiet).Any(value => value == "--session another events --format json"));
        context.Select(null);
        stream.Restart();
        await Task.Delay(500);
        stoppedCount = stub.Invocations(stub.Quiet).Length;
        await Task.Delay(2500);
        Assert.Equal(stoppedCount, stub.Invocations(stub.Quiet).Length);
        context.ResumeDefaultSession(stub.Quiet);
        await WaitForAsync(() => stub.Invocations(stub.Quiet).Length > stoppedCount);
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        var until = DateTimeOffset.UtcNow.AddSeconds(12);
        while (!condition() && DateTimeOffset.UtcNow < until)
            await Task.Delay(100);
        Assert.True(condition());
    }

    private sealed class ExitLogger : ILogger<EngineEventStream>
    {
        public TaskCompletionSource Exited { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (formatter(state, exception).StartsWith("wslc events stream exited", StringComparison.Ordinal))
                Exited.TrySetResult();
        }
    }

    [Fact]
    public void ReconnectWithinSameSessionDoesNotDiscardQueuedEvents()
    {
        var context = new WslcSessionContext();
        context.Select("first");
        var queued = new List<Action>();
        var settings = NetworkTestProxy.Create<ISettingsService>((method, _) => method.Name switch
        {
            "get_WslcPath" => "wslc",
            "add_Changed" or "remove_Changed" => null,
            _ => throw new InvalidOperationException(method.Name),
        });
        var requirements = NetworkTestProxy.Create<IWslRequirementService>((method, _) => method.Name switch
        {
            "add_Changed" or "remove_Changed" => null,
            _ => throw new InvalidOperationException(method.Name),
        });
        using var stream = new EngineEventStream(settings, requirements, action =>
        {
            queued.Add(action);
            return true;
        }, NullLogger<EngineEventStream>.Instance, context);
        var events = 0;
        EngineEvent? delivered = null;
        stream.EventReceived += (_, evt) => { events++; delivered = evt; };
        var accept = typeof(EngineEventStream).GetMethod("OnLine", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var loop = typeof(EngineEventStream).GetField("_loop", BindingFlags.Instance | BindingFlags.NonPublic)!;
        loop.SetValue(stream, Task.CompletedTask);
        accept.Invoke(stream, [WslcEventParserTests.EventLine("container", "stop", "abc"), 0L]);

        stream.Restart();
        queued[0]();

        Assert.Equal(1, events);
        Assert.Single(stream.RecentEvents);
        Assert.Equal("first", delivered!.SessionOwner!.SessionName);
        Assert.Equal("wslc", delivered.SessionOwner.ExecutablePath);
    }

    [Fact]
    public void SessionChangeDiscardsOldEventsAndDoesNotReuseAnotherSessionsCursor()
    {
        var context = new WslcSessionContext();
        context.Select("first");
        var queued = new List<Action>();
        var settings = NetworkTestProxy.Create<ISettingsService>((method, _) => method.Name switch
        {
            "get_WslcPath" => "wslc",
            "add_Changed" or "remove_Changed" => null,
            _ => throw new InvalidOperationException(method.Name),
        });
        var requirements = NetworkTestProxy.Create<IWslRequirementService>((method, _) => method.Name switch
        {
            "add_Changed" or "remove_Changed" => null,
            _ => throw new InvalidOperationException(method.Name),
        });
        using var stream = new EngineEventStream(settings, requirements, action =>
        {
            queued.Add(action);
            return true;
        }, NullLogger<EngineEventStream>.Instance, context);
        var events = 0;
        EngineEvent? delivered = null;
        stream.EventReceived += (_, evt) => { events++; delivered = evt; };
        var create = typeof(EngineEventStream).GetMethod("CreateProcess", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var accept = typeof(EngineEventStream).GetMethod("OnLine", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var first = ((Process Process, long Generation, WslcSessionContext.SelectionSnapshot Selection))create.Invoke(stream, null)!;
        var line = WslcEventParserTests.EventLine("container", "stop", "abc");
        accept.Invoke(stream, [line, first.Generation]);
        Assert.Single(stream.RecentEvents);
        var earlier = WslcEventParserTests.EventLine("container", "start", "abc",
            timeNano: WslcEventParserTests.EventTime - 2_000_000_000);
        accept.Invoke(stream, [earlier, first.Generation]);
        var reconnect = ((Process Process, long Generation, WslcSessionContext.SelectionSnapshot Selection))create.Invoke(stream, null)!;
        Assert.Equal(["--session", "first", "events", "--format", "json", "--since", "1797600655"],
            reconnect.Process.StartInfo.ArgumentList);

        context.Select("second");
        var second = ((Process Process, long Generation, WslcSessionContext.SelectionSnapshot Selection))create.Invoke(stream, null)!;
        Assert.Empty(stream.RecentEvents);
        Assert.Equal(["--session", "second", "events", "--format", "json"], second.Process.StartInfo.ArgumentList);
        foreach (var callback in queued.ToArray())
            callback();
        Assert.Equal(0, events);
        accept.Invoke(stream, [line, first.Generation]);
        Assert.Empty(stream.RecentEvents);
        accept.Invoke(stream, [line, second.Generation]);
        queued[^1]();
        Assert.Equal(1, events);
        Assert.Equal("second", delivered!.SessionOwner!.SessionName);
        first.Process.Dispose();
        reconnect.Process.Dispose();
        second.Process.Dispose();
    }
}
#endif
