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

using System.Text;
using Xunit;

namespace WslContainerDesktop.Tests.Services;

public sealed class WslcStubTests
{
    [Fact]
    public async Task InvocationReadWaitsForAnExclusiveWriter()
    {
        using var stub = new WslcStub();
        var path = Path.ChangeExtension(stub.Quiet, ".log");
        Task<string[]> read;
        using (var writer = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            await writer.WriteAsync(Encoding.UTF8.GetBytes("events\r\n"));
            await writer.FlushAsync();
            read = Task.Run(() => stub.Invocations(stub.Quiet));
            await Task.Delay(100);
            Assert.False(read.IsCompleted);
        }

        Assert.Equal(["events"], await read);
    }

    [Fact]
    public void InvocationReadIgnoresIncompleteConcurrentWrites()
    {
        using var stub = new WslcStub();
        var path = Path.ChangeExtension(stub.Quiet, ".log");
        using var writer = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
        writer.Write(Encoding.UTF8.GetBytes("events\r\npartial"));
        writer.Flush();
        Assert.Equal(["events"], stub.Invocations(stub.Quiet));
        writer.Write(Encoding.UTF8.GetBytes(" command\r\n"));
        writer.Flush();
        Assert.Equal(["events", "partial command"], stub.Invocations(stub.Quiet));
    }
}
