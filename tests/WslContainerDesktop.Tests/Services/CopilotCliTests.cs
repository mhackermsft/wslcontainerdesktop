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
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program. If not, see <https://www.gnu.org/licenses/>.

using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging.Abstractions;
using WslContainerDesktop.Services;
using WslContainerDesktop.ViewModels;
using Xunit;

namespace WslContainerDesktop.Tests.Services;

/// <summary>Covers Copilot CLI discovery, explicit selection, version parsing and the verified runtime install.</summary>
public sealed class CopilotCliTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wcd-copilot-cli-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (DirectoryNotFoundException) { }
    }

    private static CopilotCliProbeEnvironment Env(
        IEnumerable<string> files,
        Dictionary<string, string?>? variables = null,
        Dictionary<string, string[]>? directories = null,
        Dictionary<string, string>? managedVersions = null)
    {
        var existing = new HashSet<string>(files, StringComparer.OrdinalIgnoreCase);
        variables ??= new();
        directories ??= new(StringComparer.OrdinalIgnoreCase);
        return new CopilotCliProbeEnvironment(
            name => variables.TryGetValue(name, out var value) ? value : null,
            @"C:\Users\u\AppData\Local",
            @"C:\Users\u\AppData\Roaming",
            @"C:\Cache\copilot-cli",
            existing.Contains,
            dir => directories.TryGetValue(dir, out var children) ? children : [],
            dir => managedVersions is not null && managedVersions.TryGetValue(dir, out var version) ? version : null,
            path => CopilotCliLocator.IsSafeCliPath(path, _ => true, _ => false));
    }

    private static Task<bool> Confirm(IReadOnlyList<CopilotCliCandidate> _) => Task.FromResult(true);
    private static (long, DateTime)? Fingerprint(string _) => (10, DateTime.UnixEpoch);
    private static Func<Task<IReadOnlyList<CopilotCliCandidate>>> Discover(IReadOnlyList<CopilotCliCandidate> candidates) =>
        () => Task.FromResult(candidates);

    [Fact]
    public async Task SupersededModelLoadsDoNotLeaveBusyOrClearNewerLoad()
    {
        var tracker = new CopilotModelLoadTracker();
        var firstFinished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = tracker.Begin(approved: true);
        Assert.True(tracker.IsBusy);
        var pending = firstFinished.Task.ContinueWith(_ => tracker.Complete(first));

        tracker.Begin(approved: false);
        Assert.False(tracker.IsBusy);
        var current = tracker.Begin(approved: true);
        firstFinished.SetResult();
        Assert.False(await pending);
        Assert.True(tracker.IsBusy);
        Assert.True(tracker.Complete(current));
        Assert.False(tracker.IsBusy);
    }

    [Fact]
    public void CapturedSelectionNeverFallsBackToANewAutomaticCandidate()
    {
        const string first = @"C:\first\copilot.exe";
        const string second = @"C:\second\copilot.exe";
        var env = Env([second], new() { [CopilotCliLocator.EnvironmentVariable] = second });

        Assert.Equal(second, CopilotCliLocator.Resolve(null, env));
        Assert.Null(CopilotCliLocator.ResolveCaptured("", env));
        Assert.Null(CopilotCliLocator.ResolveCaptured(first, env));
        Assert.Equal(second, CopilotCliLocator.ResolveCaptured(second, env));
    }

    [Fact]
    public void CandidatesFollowAutomaticOrderAndSkipMissingAndDuplicates()
    {
        var platform = CopilotCliInstaller.PlatformSuffix!;
        var managedOld = @"C:\Cache\copilot-cli\1.0.100";
        var managedNew = @"C:\Cache\copilot-cli\1.0.120";
        var env = Env(
            files:
            [
                @"D:\Pinned\copilot.exe",
                CopilotCliInstaller.RuntimeExecutablePath(managedOld, platform),
                CopilotCliInstaller.RuntimeExecutablePath(managedNew, platform),
                @"C:\Users\u\AppData\Local\GitHubCopilotCLI\copilot.exe",
                @"C:\Users\u\AppData\Roaming\npm\copilot.cmd",
                @"C:\VSCode\bin\copilot-shim\copilot.exe",
            ],
            variables: new()
            {
                [CopilotCliLocator.EnvironmentVariable] = "\"D:\\Pinned\\copilot.exe\"",
                ["PATH"] = @"C:\VSCode\bin\copilot-shim;""C:\Users\u\AppData\Local\GitHubCopilotCLI"";C:\Missing",
            },
            directories: new(StringComparer.OrdinalIgnoreCase)
            {
                [@"C:\Cache\copilot-cli"] = [managedOld, managedNew, @"C:\Cache\copilot-cli\1.0.130", @"C:\Cache\copilot-cli\.install-1.0.140-x"],
            },
            // 1.0.130 is unverified (damaged), so it is not offered.
            managedVersions: new(StringComparer.OrdinalIgnoreCase) { [managedOld] = "1.0.100", [managedNew] = "1.0.120" });

        var candidates = CopilotCliLocator.FindCandidates(env);

        Assert.Equal(
        [
            (@"D:\Pinned\copilot.exe", CopilotCliSource.Environment),
            (CopilotCliInstaller.RuntimeExecutablePath(managedNew, platform), CopilotCliSource.AppManaged),
            (CopilotCliInstaller.RuntimeExecutablePath(managedOld, platform), CopilotCliSource.AppManaged),
            (@"C:\Users\u\AppData\Local\GitHubCopilotCLI\copilot.exe", CopilotCliSource.WinGetInstall),
            (@"C:\Users\u\AppData\Roaming\npm\copilot.cmd", CopilotCliSource.Npm),
            (@"C:\VSCode\bin\copilot-shim\copilot.exe", CopilotCliSource.Path),
        ], candidates.Select(c => (c.Path, c.Source)));
    }

    [Fact]
    public void ExplicitSelectionWinsAndNeverFallsBackWhenMissing()
    {
        var env = Env([@"C:\Users\u\AppData\Local\GitHubCopilotCLI\copilot.exe", @"E:\Tools\copilot.exe"]);

        Assert.Equal(@"C:\Users\u\AppData\Local\GitHubCopilotCLI\copilot.exe", CopilotCliLocator.Resolve("", env));
        Assert.Equal(@"C:\Users\u\AppData\Local\GitHubCopilotCLI\copilot.exe", CopilotCliLocator.Resolve("  ", env));
        Assert.Equal(@"E:\Tools\copilot.exe", CopilotCliLocator.Resolve(" \"E:\\Tools\\copilot.exe\" ", env));
        Assert.Null(CopilotCliLocator.Resolve(@"E:\Gone\copilot.exe", env));
        Assert.Null(CopilotCliLocator.Resolve(null, Env([])));
    }

    [Fact]
    public async Task DiscoveryReadsManagedVersionsWithoutRunningExternalCandidates()
    {
        var install = Path.Combine(_root, "1.0.114");
        Directory.CreateDirectory(install);
        File.WriteAllText(Path.Combine(install, CopilotCliLocator.CompleteMarker), "1.0.114");
        File.WriteAllText(Path.Combine(install, "package.json"), "{\"version\":\"1.0.114\"}");
        var managed = CopilotCliInstaller.RuntimeExecutablePath(install, "win32-x64");
        var external = Path.Combine(_root, "external.cmd");
        var calls = new List<string>();
        Task<string?> Probe(string path, CancellationToken _)
        {
            calls.Add(path);
            return Task.FromResult<string?>("1.0.113");
        }

        Assert.Equal("1.0.114", await CopilotCliLocator.ReadVersionAsync(managed, false, Probe, default));
        Assert.Null(await CopilotCliLocator.ReadVersionAsync(external, false, Probe, default));
        Assert.Empty(calls);

        Assert.Equal("1.0.113", await CopilotCliLocator.ReadVersionAsync(external, true, Probe, default));
        Assert.Equal("1.0.114", await CopilotCliLocator.ReadVersionAsync(managed, true, Probe, default));
        Assert.Equal([external], calls);
    }

    [Fact]
    public async Task ExistingSearchSkipsManagedAndStopsAtFirstExactMatch()
    {
        CopilotCliCandidate[] candidates =
        [
            new("managed", CopilotCliSource.AppManaged),
            new("managed-alias", CopilotCliSource.Environment),
            new("old", CopilotCliSource.Npm),
            new("compatible", CopilotCliSource.Path),
            new("later", CopilotCliSource.Path),
        ];
        var probes = new List<string>();
        var result = await CopilotCliLocator.FindCompatibleExternalAsync(Discover(candidates), "1.0.114", _ => true,
            path => path == "managed-alias",
            (path, _) =>
            {
                probes.Add(path);
                return Task.FromResult<string?>(path == "compatible" ? "1.0.114" : "1.0.113");
            }, () => true, default, Confirm, Fingerprint);

        Assert.Equal(candidates[3], result.Candidate);
        Assert.False(result.Changed);
        Assert.Equal(["old", "compatible"], probes);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("1.0.113")]
    public async Task ExistingSearchLeavesSelectionWhenNoCompatibleCli(string? reportedVersion)
    {
        CopilotCliCandidate[] candidates = [new("existing", CopilotCliSource.Npm)];
        var result = await CopilotCliLocator.FindCompatibleExternalAsync(Discover(candidates), "1.0.114", _ => true, _ => false,
            (_, _) => Task.FromResult(reportedVersion), () => true, default, Confirm, Fingerprint);

        Assert.Null(result.Candidate);
        Assert.False(result.Changed);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExistingSearchRejectsChangedSelectionBeforeOrAfterProbe(bool changedBefore)
    {
        CopilotCliCandidate[] candidates = [new("existing", CopilotCliSource.Npm)];
        var current = !changedBefore;
        var probes = new List<string>();
        var result = await CopilotCliLocator.FindCompatibleExternalAsync(Discover(candidates), "1.0.114", _ => true, _ => false,
            (path, _) =>
            {
                probes.Add(path);
                current = false;
                return Task.FromResult<string?>("1.0.114");
            }, () => current, default, Confirm, Fingerprint);

        Assert.Null(result.Candidate);
        Assert.True(result.Changed);
        Assert.Equal(changedBefore ? Array.Empty<string>() : ["existing"], probes);
    }

    [Fact]
    public async Task ExistingSearchSkipsDisappearedCliAndDoesNotSelectOneThatDisappearsDuringProbe()
    {
        CopilotCliCandidate[] candidates = [new("missing", CopilotCliSource.Npm), new("vanishing", CopilotCliSource.Path)];
        var available = true;
        var result = await CopilotCliLocator.FindCompatibleExternalAsync(Discover(candidates), "1.0.114",
            path => path != "missing" && available, _ => false,
            (_, _) => { available = false; return Task.FromResult<string?>("1.0.114"); }, () => true, default, Confirm, Fingerprint);

        Assert.Null(result.Candidate);
        Assert.True(result.Changed);
    }

    [Theory]
    [InlineData("GitHub Copilot CLI 1.0.114.\nRun 'copilot update' to check for updates.", "1.0.114")]
    [InlineData("copilot 0.0.423", "0.0.423")]
    [InlineData("v1.2.3-preview.1 (build 99)", "1.2.3-preview.1")]
    [InlineData("no version here", null)]
    public void VersionOutputIsParsed(string output, string? expected) =>
        Assert.Equal(expected, CopilotCliLocator.ParseVersionOutput(output));

    [Fact]
    public void FailedVersionCommandCannotEstablishCompatibility() =>
        Assert.Null(CopilotCliLocator.ParseSuccessfulVersionOutput("unsupported flag in copilot 1.0.114", 1));

    [Theory]
    [InlineData(@"C:\Tools\copilot.cmd", true)]
    [InlineData(@"C:\Tools & scripts\copilot.cmd", false)]
    [InlineData(@"C:\Tools\%OTHER%\copilot.cmd", false)]
    [InlineData(@"C:\Tools\cli!.cmd", false)]
    [InlineData(@"relative\copilot.cmd", false)]
    public void VersionProbeRejectsUnsafeCommandScriptPaths(string path, bool expected) =>
        Assert.Equal(expected, CopilotCliLocator.IsSafeCliPath(path, _ => true, _ => false));

    [Theory]
    [InlineData(@"C:\safe\copilot.exe", true)]
    [InlineData(@"C:\unsafe & folder\copilot.exe", false)]
    [InlineData(@"\\server\share\copilot.exe", false)]
    [InlineData(@"\\?\C:\tools\copilot.exe", false)]
    [InlineData(@"C:tools\copilot.exe", false)]
    [InlineData(@".\copilot.exe", false)]
    public void AllCliTypesRequireSafeAbsoluteLocalPaths(string path, bool expected) =>
        Assert.Equal(expected, CopilotCliLocator.IsSafeCliPath(path, _ => true, _ => false));

    [Fact]
    public void NonFixedDrivesAndLinksAreRejected()
    {
        Assert.False(CopilotCliLocator.IsSafeCliPath(@"Z:\copilot.exe", _ => false, _ => false));
        Assert.False(CopilotCliLocator.IsSafeCliPath(@"C:\link\copilot.exe", _ => true, _ => true));
    }

    [Fact]
    public void DiscoveryRejectsRelativePathEntries()
    {
        var env = Env([@"bin\copilot.exe", @"C:\safe\copilot.exe"],
            new() { ["PATH"] = @".;bin;C:\safe" });
        Assert.Equal([@"C:\safe\copilot.exe"], CopilotCliLocator.FindCandidates(env).Select(c => c.Path));
    }

    [Fact]
    public async Task DecliningConfirmationNeverProbesAndListsOnlyEligibleFiles()
    {
        CopilotCliCandidate[] candidates = [new(@"C:\managed.exe", CopilotCliSource.AppManaged),
            new(@"C:\safe.exe", CopilotCliSource.Path), new(@"Z:\unsafe.exe", CopilotCliSource.Path)];
        var probes = 0;
        var result = await CopilotCliLocator.FindCompatibleExternalAsync(Discover(candidates), "1.0.114",
            path => !path.StartsWith("Z:", StringComparison.Ordinal),
            path => { Assert.False(path.StartsWith("Z:", StringComparison.Ordinal)); return false; },
            (_, _) => { probes++; return Task.FromResult<string?>("1.0.114"); },
            () => true, default, shown =>
            {
                Assert.Equal([@"C:\safe.exe"], shown.Select(c => c.Path));
                return Task.FromResult(false);
            }, Fingerprint);
        Assert.True(result.Cancelled);
        Assert.Null(result.Candidate);
        Assert.Equal(0, probes);
    }

    [Fact]
    public async Task ExistingSearchRediscoversBeforeConfirmationAndCancelNeverProbes()
    {
        IReadOnlyList<CopilotCliCandidate> files = [new(@"C:\old\copilot.exe", CopilotCliSource.Path)];
        var discovery = new Func<Task<IReadOnlyList<CopilotCliCandidate>>>(() => Task.FromResult(files));
        files = [new(@"C:\new\copilot.exe", CopilotCliSource.Path)];
        var probes = 0;
        var result = await CopilotCliLocator.FindCompatibleExternalAsync(
            discovery, "1.0.114", _ => true, _ => false,
            (_, _) => { probes++; return Task.FromResult<string?>("1.0.114"); },
            () => true, default, shown =>
            {
                Assert.Equal([@"C:\new\copilot.exe"], shown.Select(candidate => candidate.Path));
                return Task.FromResult(false);
            }, Fingerprint);

        Assert.True(result.Cancelled);
        Assert.Equal(0, probes);
    }

    [Fact]
    public async Task ChangedExecutableCannotBeSelected()
    {
        var stamp = DateTime.UnixEpoch;
        var result = await CopilotCliLocator.FindCompatibleExternalAsync(
            Discover([new(@"C:\safe.exe", CopilotCliSource.Path)]), "1.0.114",
            _ => true, _ => false, (_, _) =>
            {
                stamp = stamp.AddSeconds(1);
                return Task.FromResult<string?>("1.0.114");
            }, () => true, default, Confirm, _ => (10, stamp));
        Assert.True(result.Changed);
        Assert.Null(result.Candidate);
    }

    [Fact]
    public void ExternalCliRequiresFreshSessionConfirmationAndUnchangedFile()
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "copilot.exe");
        File.WriteAllText(path, "first");
        Assert.False(CopilotCliLocator.IsApprovedForAutomaticUse(path));
        var fingerprint = CopilotCliLocator.FileFingerprint(path);
        Assert.NotNull(fingerprint);
        CopilotCliLocator.ConfirmExternalForSession(path, fingerprint.Value);
        Assert.True(CopilotCliLocator.IsApprovedForAutomaticUse(path));
        File.WriteAllText(path, "different contents");
        Assert.False(CopilotCliLocator.IsApprovedForAutomaticUse(path));
    }

    [Fact]
    public void ManagedVersionMustMatchPinEvenWhenRecommendedInstallIsUnavailable()
    {
        var pinned = CopilotCliInstaller.PinnedCliVersion!;
        foreach (var version in new[] { "1.0.100", pinned })
        {
            var install = Path.Combine(_root, version);
            Directory.CreateDirectory(install);
            File.WriteAllText(Path.Combine(install, CopilotCliLocator.CompleteMarker), version);
            File.WriteAllText(Path.Combine(install, "package.json"), $"{{\"version\":\"{version}\"}}");
            var executable = CopilotCliInstaller.RuntimeExecutablePath(install, CopilotCliInstaller.PlatformSuffix!);
            Directory.CreateDirectory(Path.GetDirectoryName(executable)!);
            File.WriteAllText(executable, "fixture");
            Assert.Null(CopilotCliInstaller.FindInstalled(_root));
            Assert.Equal(version == pinned, CopilotCliLocator.IsCompatibleVersion(CopilotCliInstaller.TryReadInstalledVersion(executable), pinned));
        }
    }

    [Fact]
    public void ChecksumMustBeListedExactlyOnce()
    {
        var hash = new string('a', 64);
        var other = new string('b', 64);
        Assert.Equal(hash.ToUpperInvariant(), CopilotCliInstaller.FindChecksum($"{other}  other.tgz\r\n{hash} *asset.tgz\r\n", "asset.tgz"));
        Assert.Null(CopilotCliInstaller.FindChecksum($"{hash}  asset.tgz\n{other}  asset.tgz\n", "asset.tgz"));
        Assert.Null(CopilotCliInstaller.FindChecksum($"{hash}  asset.tgz.sig\n", "asset.tgz"));
    }

    [Fact]
    public async Task ExtractionStripsTheTopFolderAndRejectsEscapesAndLinks()
    {
        Directory.CreateDirectory(_root);
        var good = Path.Combine(_root, "good.tgz");
        WriteArchive(good, ("package/", null), ("package/prebuilds/win32-x64/copilot-runtime.exe", "exe"), ("package/README.md", "readme"));
        var target = Path.Combine(_root, "out");
        await CopilotCliInstaller.ExtractAsync(good, target, default);
        Assert.Equal("exe", File.ReadAllText(Path.Combine(target, "prebuilds", "win32-x64", "copilot-runtime.exe")));
        Assert.Equal("readme", File.ReadAllText(Path.Combine(target, "README.md")));
        Assert.False(Directory.Exists(Path.Combine(target, "package")));

        var escape = Path.Combine(_root, "escape.tgz");
        WriteArchive(escape, ("package/../../evil.txt", "x"));
        await Assert.ThrowsAsync<InvalidDataException>(() => CopilotCliInstaller.ExtractAsync(escape, Path.Combine(_root, "out2"), default));
        Assert.False(File.Exists(Path.Combine(_root, "evil.txt")));

        var link = Path.Combine(_root, "link.tgz");
        using (var file = File.Create(link))
        using (var gzip = new GZipStream(file, CompressionLevel.Fastest))
        using (var writer = new TarWriter(gzip, TarEntryFormat.Pax))
            writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "package/runtime.node") { LinkName = "C:/Windows/System32/kernel32.dll" });
        await Assert.ThrowsAsync<InvalidDataException>(() => CopilotCliInstaller.ExtractAsync(link, Path.Combine(_root, "out3"), default));
    }

    [Fact]
    public async Task InstallVerifiesChecksumThenReusesTheCompletedInstallOffline()
    {
        const string version = "9.8.7";
        const string platform = "win32-x64";
        Directory.CreateDirectory(_root);
        var archive = Path.Combine(_root, "bundle.tgz");
        WriteArchive(archive,
            ("package/package.json", "{\"name\":\"@github/copilot\",\"version\":\"9.8.7\"}"),
            ("package/prebuilds/win32-x64/copilot-runtime.exe", "runtime"),
            ("package/prebuilds/win32-x64/runtime.node", "node"));
        var bytes = File.ReadAllBytes(archive);
        var asset = CopilotCliInstaller.AssetName(version, platform);
        var sums = System.Text.Encoding.ASCII.GetBytes($"{Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()}  {asset}\n");
        var handler = new FakeReleaseHandler(new()
        {
            [$"/tags/v{version}"] = ReleaseMetadata(version, DateTimeOffset.UtcNow.AddDays(-8), sums, bytes),
            [$"/v{version}/SHA256SUMS.txt"] = sums,
            [$"/v{version}/{asset}"] = bytes,
        });
        using var http = new HttpClient(handler);
        var installer = new CopilotCliInstaller(NullLogger<CopilotCliInstaller>.Instance);
        var root = Path.Combine(_root, "managed");
        var stages = new List<CopilotCliInstallStage>();

        var path = await installer.InstallAsync(version, platform, root, "https://releases.invalid/", "https://releases.invalid/tags", http,
            new SynchronousProgress(p => stages.Add(p.Stage)), default);

        Assert.Equal(CopilotCliInstaller.RuntimeExecutablePath(Path.Combine(root, version), platform), path);
        Assert.Equal("runtime", File.ReadAllText(path));
        Assert.Equal(version, File.ReadAllText(Path.Combine(root, version, CopilotCliLocator.CompleteMarker)));
        Assert.Equal([Path.Combine(root, version)], Directory.GetDirectories(root));
        Assert.Contains(CopilotCliInstallStage.Verifying, stages);
        Assert.Equal(CopilotCliInstallStage.Completed, stages[^1]);
        Assert.Equal(version, CopilotCliInstaller.TryReadInstalledVersion(path));
        Assert.Equal([Path.Combine(root, version)], CopilotCliInstaller.ListInstalled(root));

        var requests = handler.Requests;
        Assert.Equal(path, await installer.InstallAsync(version, platform, root, "https://releases.invalid/", "https://releases.invalid/tags", http, null, default));
        Assert.Equal(requests, handler.Requests);
    }

    [Fact]
    public async Task ChecksumMismatchInstallsNothing()
    {
        Directory.CreateDirectory(_root);
        var archive = Path.Combine(_root, "bundle.tgz");
        WriteArchive(archive, ("package/prebuilds/win32-x64/copilot-runtime.exe", "runtime"), ("package/prebuilds/win32-x64/runtime.node", "node"));
        var asset = CopilotCliInstaller.AssetName("1.0.0", "win32-x64");
        var bytes = File.ReadAllBytes(archive);
        var sums = System.Text.Encoding.ASCII.GetBytes($"{new string('0', 64)}  {asset}\n");
        using var http = new HttpClient(new FakeReleaseHandler(new()
        {
            ["/tags/v1.0.0"] = ReleaseMetadata("1.0.0", DateTimeOffset.UtcNow.AddDays(-8), sums, bytes, archiveDigest: new string('0', 64)),
            ["/v1.0.0/SHA256SUMS.txt"] = sums,
            [$"/v1.0.0/{asset}"] = bytes,
        }));
        var root = Path.Combine(_root, "managed");

        await Assert.ThrowsAsync<InvalidDataException>(() => new CopilotCliInstaller(NullLogger<CopilotCliInstaller>.Instance)
            .InstallAsync("1.0.0", "win32-x64", root, "https://releases.invalid", "https://releases.invalid/tags", http, null, default));
        Assert.Empty(Directory.EnumerateFileSystemEntries(root));
    }

    [Fact]
    public async Task ArchiveReportingAnotherVersionIsNotInstalled()
    {
        Directory.CreateDirectory(_root);
        var archive = Path.Combine(_root, "bundle.tgz");
        WriteArchive(archive,
            ("package/package.json", "{\"version\":\"1.0.99\"}"),
            ("package/prebuilds/win32-x64/copilot-runtime.exe", "runtime"),
            ("package/prebuilds/win32-x64/runtime.node", "node"));
        var bytes = File.ReadAllBytes(archive);
        var asset = CopilotCliInstaller.AssetName("1.0.0", "win32-x64");
        var sums = System.Text.Encoding.ASCII.GetBytes($"{Convert.ToHexString(SHA256.HashData(bytes))}  {asset}\n");
        using var http = new HttpClient(new FakeReleaseHandler(new()
        {
            ["/tags/v1.0.0"] = ReleaseMetadata("1.0.0", DateTimeOffset.UtcNow.AddDays(-8), sums, bytes),
            ["/v1.0.0/SHA256SUMS.txt"] = sums,
            [$"/v1.0.0/{asset}"] = bytes,
        }));
        var root = Path.Combine(_root, "managed");

        await Assert.ThrowsAsync<InvalidDataException>(() => new CopilotCliInstaller(NullLogger<CopilotCliInstaller>.Instance)
            .InstallAsync("1.0.0", "win32-x64", root, "https://releases.invalid", "https://releases.invalid/tags", http, null, default));
        Assert.Empty(Directory.EnumerateFileSystemEntries(root));
    }

    [Fact]
    public void ReleaseAgeIncludesExactlySevenDays()
    {
        var now = new DateTimeOffset(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);
        Assert.True(CopilotCliInstaller.IsOldEnough(now.AddDays(-7), now));
        Assert.False(CopilotCliInstaller.IsOldEnough(now.AddDays(-7).AddTicks(1), now));
        Assert.False(CopilotCliInstaller.IsOldEnough(now.AddDays(1), now));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RecentOrUnverifiableReleaseIsNotDownloaded(bool recent)
    {
        var handler = new FakeReleaseHandler(recent
            ? new() { ["/tags/v1.0.0"] = ReleaseMetadata("1.0.0", DateTimeOffset.UtcNow.AddDays(-1)) }
            : new());
        using var http = new HttpClient(handler);
        var installer = new CopilotCliInstaller(NullLogger<CopilotCliInstaller>.Instance);
        var root = Path.Combine(_root, "managed");

        Task Install() => installer.InstallAsync("1.0.0", "win32-x64", root,
            "https://releases.invalid", "https://releases.invalid/tags", http, null, default);
        if (recent)
            await Assert.ThrowsAsync<InvalidOperationException>(Install);
        else
            await Assert.ThrowsAsync<HttpRequestException>(Install);
        Assert.Equal(1, handler.Requests);
        Assert.False(Directory.Exists(root));
    }

    [Fact]
    public async Task LegacyInstallIsReplacedFromAgeVerifiedAssetsBeforeOfflineReuse()
    {
        const string version = "1.0.0";
        const string platform = "win32-x64";
        var root = Path.Combine(_root, "managed");
        var directory = Path.Combine(root, version);
        var executable = CopilotCliInstaller.RuntimeExecutablePath(directory, platform);
        Directory.CreateDirectory(Path.GetDirectoryName(executable)!);
        File.WriteAllText(executable, "runtime");
        File.WriteAllText(Path.Combine(directory, "package.json"), "{\"version\":\"1.0.0\"}");
        File.WriteAllText(Path.Combine(directory, CopilotCliLocator.CompleteMarker), version);
        var archive = Path.Combine(_root, "legacy-replacement.tgz");
        WriteArchive(archive,
            ("package/package.json", "{\"version\":\"1.0.0\"}"),
            ("package/prebuilds/win32-x64/copilot-runtime.exe", "replacement"),
            ("package/prebuilds/win32-x64/runtime.node", "node"));
        var bytes = File.ReadAllBytes(archive);
        var asset = CopilotCliInstaller.AssetName(version, platform);
        var sums = System.Text.Encoding.ASCII.GetBytes($"{Convert.ToHexString(SHA256.HashData(bytes))}  {asset}\n");
        var handler = new FakeReleaseHandler(new()
        {
            ["/tags/v1.0.0"] = ReleaseMetadata(version, DateTimeOffset.UtcNow.AddDays(-8), sums, bytes),
            ["/v1.0.0/SHA256SUMS.txt"] = sums,
            [$"/v1.0.0/{asset}"] = bytes,
        });
        using var http = new HttpClient(handler);
        var installer = new CopilotCliInstaller(NullLogger<CopilotCliInstaller>.Instance);

        Assert.Equal(executable, await installer.InstallAsync(version, platform, root,
            "https://releases.invalid", "https://releases.invalid/tags", http, null, default));
        Assert.Equal("replacement", File.ReadAllText(executable));
        Assert.Equal(3, handler.Requests);
        Assert.Equal(executable, await installer.InstallAsync(version, platform, root,
            "https://releases.invalid", "https://releases.invalid/tags", http, null, default));
        Assert.Equal(3, handler.Requests);
    }

    [Fact]
    public void ReusableInstallRequiresAgeVerifiedAssets()
    {
        var version = Assert.IsType<string>(CopilotCliInstaller.PinnedCliVersion);
        var platform = Assert.IsType<string>(CopilotCliInstaller.PlatformSuffix);
        var directory = Path.Combine(_root, version);
        var executable = CopilotCliInstaller.RuntimeExecutablePath(directory, platform);
        Directory.CreateDirectory(Path.GetDirectoryName(executable)!);
        File.WriteAllText(executable, "runtime");
        File.WriteAllText(Path.Combine(directory, "package.json"), $"{{\"version\":\"{version}\"}}");
        File.WriteAllText(Path.Combine(directory, CopilotCliLocator.CompleteMarker), version);

        Assert.Null(CopilotCliInstaller.FindInstalled(_root));
        File.WriteAllText(Path.Combine(directory, ".copilot-runtime-assets-aged"), DateTimeOffset.UtcNow.AddDays(-8).ToString("O"));
        Assert.Equal(executable, CopilotCliInstaller.FindInstalled(_root));
    }

    [Theory]
    [InlineData("SHA256SUMS.txt")]
    [InlineData("github-copilot-1.0.0-win32-x64.tgz")]
    [InlineData(null)]
    public async Task RecentOrUnverifiableAssetIsNotDownloaded(string? recentAsset)
    {
        var metadata = recentAsset is not null
            ? ReleaseMetadata("1.0.0", DateTimeOffset.UtcNow.AddDays(-8), assetUpdated: DateTimeOffset.UtcNow.AddDays(-1), updatedAsset: recentAsset)
            : System.Text.Encoding.UTF8.GetBytes("""{"tag_name":"v1.0.0","draft":false,"published_at":"2020-01-01T00:00:00Z","assets":[]}""");
        var handler = new FakeReleaseHandler(new() { ["/tags/v1.0.0"] = metadata });
        using var http = new HttpClient(handler);
        var root = Path.Combine(_root, "managed");
        Task Install() => new CopilotCliInstaller(NullLogger<CopilotCliInstaller>.Instance)
            .InstallAsync("1.0.0", "win32-x64", root, "https://releases.invalid", "https://releases.invalid/tags", http, null, default);
        if (recentAsset is not null)
            await Assert.ThrowsAsync<InvalidOperationException>(Install);
        else
            await Assert.ThrowsAsync<InvalidDataException>(Install);
        Assert.Equal(1, handler.Requests);
        Assert.False(Directory.Exists(root));
    }

    [Fact]
    public void VerifiedVersionRequiresMarkerManifestAndFolderToAgree()
    {
        var platform = "win32-x64";
        string Make(string folder, string? marker, string? manifest)
        {
            var dir = Path.Combine(_root, "v", folder);
            Directory.CreateDirectory(Path.Combine(dir, "prebuilds", platform));
            File.WriteAllText(CopilotCliInstaller.RuntimeExecutablePath(dir, platform), "x");
            if (marker is not null) File.WriteAllText(Path.Combine(dir, CopilotCliLocator.CompleteMarker), marker);
            if (manifest is not null) File.WriteAllText(Path.Combine(dir, "package.json"), manifest);
            return dir;
        }

        var good = Make("1.0.114", "1.0.114", "{\"version\":\"1.0.114\"}");
        Assert.Equal("1.0.114", CopilotCliInstaller.ReadVerifiedVersion(good));
        Assert.Equal("1.0.114", CopilotCliInstaller.TryReadInstalledVersion(CopilotCliInstaller.RuntimeExecutablePath(good, platform)));
        Assert.Null(CopilotCliInstaller.ReadVerifiedVersion(Make("1.0.1", null, "{\"version\":\"1.0.1\"}")));
        Assert.Null(CopilotCliInstaller.ReadVerifiedVersion(Make("1.0.2", "1.0.2", null)));
        Assert.Null(CopilotCliInstaller.ReadVerifiedVersion(Make("1.0.3", "1.0.3", "{\"version\":\"1.0.4\"}")));
        Assert.Null(CopilotCliInstaller.ReadVerifiedVersion(Make("1.0.5", "1.0.6", "{\"version\":\"1.0.6\"}")));
        Assert.Null(CopilotCliInstaller.ReadVerifiedVersion(Make("1.0.7", "1.0.7", "not json")));
        Assert.Null(CopilotCliInstaller.TryReadInstalledVersion(Path.Combine(good, "copilot-runtime.exe")));
        Assert.Equal([good], CopilotCliInstaller.ListInstalled(Path.Combine(_root, "v")));

        new CopilotCliInstaller(NullLogger<CopilotCliInstaller>.Instance).UninstallAll(Path.Combine(_root, "v"));
        Assert.False(Directory.Exists(Path.Combine(_root, "v")));
        Assert.Empty(CopilotCliInstaller.ListInstalled(Path.Combine(_root, "v")));
    }

    [Fact]
    public void ProtocolMismatchIsRecognisedThroughWrappers()
    {
        var mismatch = new InvalidOperationException("SDK protocol version mismatch: SDK supports versions 4-4, but server reports version 3.");
        Assert.True(GitHubCopilotProvider.IsProtocolMismatch(mismatch));
        Assert.True(GitHubCopilotProvider.IsProtocolMismatch(new IOException("start failed", mismatch)));
        Assert.False(GitHubCopilotProvider.IsProtocolMismatch(new InvalidOperationException("not signed in")));
        Assert.False(GitHubCopilotProvider.IsProtocolMismatch(null));
    }

    [Theory]
    [InlineData(new string[0], "auto", WslContainerDesktop.Models.AiModelState.Available)]
    [InlineData(new string[0], "", WslContainerDesktop.Models.AiModelState.Available)]
    [InlineData(new[] { "gpt-5" }, "AUTO", WslContainerDesktop.Models.AiModelState.Available)]
    [InlineData(new string[0], "gpt-5", WslContainerDesktop.Models.AiModelState.Unknown)]
    [InlineData(new[] { "gpt-5", "claude-sonnet" }, "GPT-5", WslContainerDesktop.Models.AiModelState.Available)]
    [InlineData(new[] { "gpt-5" }, "retired-model", WslContainerDesktop.Models.AiModelState.Missing)]
    public void AutoIsAlwaysAcceptedAndAnEmptyModelListCannotRejectAModel(string[] listed, string configured, WslContainerDesktop.Models.AiModelState expected) =>
        Assert.Equal(expected, GitHubCopilotProvider.ClassifyModel(listed, configured));

    private static byte[] ReleaseMetadata(string version, DateTimeOffset published, byte[]? sums = null,
        byte[]? archive = null, string? archiveDigest = null, DateTimeOffset? assetUpdated = null, string? updatedAsset = null) =>
        System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
        {
            tag_name = $"v{version}",
            draft = false,
            published_at = published,
            assets = new[]
            {
                new { name = "SHA256SUMS.txt", state = "uploaded", created_at = published, updated_at = updatedAsset == "SHA256SUMS.txt" ? assetUpdated ?? published : published,
                    digest = "sha256:" + Convert.ToHexString(SHA256.HashData(sums ?? [])) },
                new { name = CopilotCliInstaller.AssetName(version, "win32-x64"), state = "uploaded", created_at = published, updated_at = updatedAsset == CopilotCliInstaller.AssetName(version, "win32-x64") ? assetUpdated ?? published : published,
                    digest = "sha256:" + (archiveDigest ?? Convert.ToHexString(SHA256.HashData(archive ?? []))) },
            },
        });

    private static void WriteArchive(string path, params (string Name, string? Content)[] entries)
    {
        using var file = File.Create(path);
        using var gzip = new GZipStream(file, CompressionLevel.Fastest);
        using var writer = new TarWriter(gzip, TarEntryFormat.Pax);
        foreach (var (name, content) in entries)
        {
            if (content is null)
            {
                writer.WriteEntry(new PaxTarEntry(TarEntryType.Directory, name));
                continue;
            }
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name)
            {
                DataStream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(content)),
            });
        }
    }

    private sealed class SynchronousProgress(Action<CopilotCliInstallProgress> report) : IProgress<CopilotCliInstallProgress>
    {
        public void Report(CopilotCliInstallProgress value) => report(value);
    }

    private sealed class FakeReleaseHandler(Dictionary<string, byte[]> responses) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            return Task.FromResult(responses.TryGetValue(request.RequestUri!.AbsolutePath, out var body)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
