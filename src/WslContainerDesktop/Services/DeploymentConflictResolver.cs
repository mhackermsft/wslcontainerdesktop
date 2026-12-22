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

using System.Globalization;
using System.Net;
using WslContainerDesktop.Models;

namespace WslContainerDesktop.Services;

/// <summary>What a deployment had to change to avoid disturbing what is already running.</summary>
public sealed record DeploymentAdjustment(
    string? OriginalName,
    string? Name,
    IReadOnlyList<string> Notes)
{
    /// <summary>True when at least one name, port, or volume was changed to avoid a collision.</summary>
    public bool Adjusted => Notes.Count > 0;

    /// <summary>One sentence for the user or the model; empty when nothing had to change.</summary>
    public string Summary => Notes.Count == 0
        ? string.Empty
        : "Deployed alongside what was already running: " + string.Join("; ", Notes) + ".";

    internal IReadOnlyList<DeploymentAdjustmentNote>? DisplayNotes { get; init; }

    internal DeploymentStorageApproval? StorageApproval { get; init; }

    /// <summary>Localized summary for the UI, retaining names and ports as supplied.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string DisplaySummary => FormatDisplaySummary(alreadyDeployed: true);

    /// <summary>Localized description of changes proposed before a deployment is confirmed.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string DisplayPlan => FormatDisplaySummary(alreadyDeployed: false);

    private string FormatDisplaySummary(bool alreadyDeployed)
    {
        if (DisplayNotes is null) return Summary;
        if (DisplayNotes.Count == 0) return string.Empty;
        var heading = alreadyDeployed
            ? UiText.Get("Deployment_AdjustmentSummary", "Deployed alongside what was already running.")
            : UiText.Get("Deployment_AdjustmentPlan", "A new deployment would run alongside what is already running.");
        return heading + " " + string.Join(" ", DisplayNotes.Select(note => note.DisplayText));
    }
}

internal sealed record DeploymentStorageApproval(
    IReadOnlySet<string> MustBeAbsent, IReadOnlySet<string> MustBeUnattached)
{
    internal string DisplayPlan
    {
        get
        {
            var lines = new List<string>(2);
            if (MustBeAbsent.Count > 0)
                lines.Add(UiText.Get("Deployment_StorageCreate", "New named volumes: {0}.",
                    string.Join(", ", MustBeAbsent.Order(StringComparer.Ordinal))));
            if (MustBeUnattached.Count > 0)
                lines.Add(UiText.Get("Deployment_StorageReuse", "Existing unattached named volumes to reuse: {0}.",
                    string.Join(", ", MustBeUnattached.Order(StringComparer.Ordinal))));
            return string.Join("\n", lines);
        }
    }
}

internal sealed record DeploymentAdjustmentNote(string Key, string English, string DisplayEnglish, params object?[] Arguments)
{
    internal string EnglishText => string.Format(CultureInfo.InvariantCulture, English, Arguments);
    internal string DisplayText => UiText.Get(Key, DisplayEnglish, Arguments);
}

/// <summary>
/// Makes a new deployment independent of the containers already on the machine.
///
/// A deployment must never resolve a clash by stopping, removing, or reusing something the user is
/// already running — that trades their working state for ours. Instead the new deployment moves:
/// it takes the next free container name, the next free host ports, and its own copies of any named
/// volumes. The last part matters as much as the name: two database containers pointed at one
/// volume corrupt each other's data, so a renamed deployment that kept the original's volumes would
/// be worse than the clash it avoided.
///
/// Bind mounts are left exactly as written, because a host path is the user's explicit choice about
/// where data lives, not an implementation detail this can rewrite.
/// </summary>
public sealed class DeploymentConflictResolver(IWslcService wslc)
{
    private const int MaxAttempts = 200;

    /// <summary>
    /// Picks a project name, networks and ports that do not collide with what is already deployed.
    ///
    /// Call before <c>ApplyProjectNamespacing</c>. That method prefixes volumes and generated
    /// networks with the project name, so a free project name carries most of the isolation — but
    /// it deliberately preserves an explicitly named network (<c>name: openwebui-net</c>), and
    /// published host ports come straight from the YAML. Both would collide with the first
    /// deployment, so both are adjusted here when the project has to move.
    /// </summary>
    public async Task<DeploymentAdjustment> ResolveProjectAsync(ComposeProject project, CancellationToken ct = default,
        IReadOnlyCollection<string>? reservedNames = null)
    {
        ArgumentNullException.ThrowIfNull(project);

        var containers = await wslc.ListContainersAsync(all: true, ct).ConfigureAwait(false);
        var networks = await wslc.ListNetworksAsync(ct).ConfigureAwait(false);

        var originalName = project.Name;
        var notes = new List<DeploymentAdjustmentNote>();

        // Ask "does anything already belong to this project name" rather than reverse-engineering a
        // project out of each container name. Splitting on the last underscore mis-reads a service
        // whose own name contains one ("proj_web_ui" -> "proj_web"), and sees nothing at all for a
        // service pinned with container_name, so an occupied project would look free and the repeat
        // launch would adopt and recreate the deployment already running.
        var names = containers.Select(c => Normalize(c.Name)).Where(n => n.Length > 0).ToArray();
        var pinned = new HashSet<string>(
            project.Services.Select(s => (s.Options.Name ?? string.Empty).Trim()).Where(n => n.Length > 0),
            StringComparer.OrdinalIgnoreCase);
        var savedNames = new HashSet<string>(reservedNames ?? [], StringComparer.OrdinalIgnoreCase);
        var takenNetworks = new HashSet<string>(
            networks.Select(n => n.Name).Where(n => !string.IsNullOrWhiteSpace(n)), StringComparer.OrdinalIgnoreCase);

        bool ProjectTaken(string candidate) =>
            savedNames.Contains(candidate) ||
            names.Any(n => n.StartsWith(candidate + "_", StringComparison.OrdinalIgnoreCase));

        var suffix = 0;
        // A container_name is an exact name the project will claim wherever it runs, so it occupies
        // the project just as much as a prefixed container does.
        if (!string.IsNullOrWhiteSpace(project.Name)
            && (ProjectTaken(project.Name) || pinned.Any(p => names.Contains(p, StringComparer.OrdinalIgnoreCase))))
        {
            for (var i = 2; i < MaxAttempts; i++)
            {
                if (!ProjectTaken($"{project.Name}-{i}") &&
                    pinned.All(name => !names.Contains($"{name}-{i}", StringComparer.OrdinalIgnoreCase)) &&
                    project.Networks.Where(network => !network.External && !string.IsNullOrWhiteSpace(network.ExplicitName) &&
                            takenNetworks.Contains(network.ExplicitName!))
                        .All(network => !takenNetworks.Contains($"{network.ExplicitName}-{i}")))
                {
                    suffix = i;
                    break;
                }
            }

            if (suffix == 0)
                throw new InvalidOperationException(UiText.Get("Deployment_NoAvailableName",
                    "No available deployment name could be found. Nothing was started."));
            var renamed = $"{project.Name}-{suffix}";
            notes.Add(new("Deployment_ProjectRenamed", "named \"{0}\" because \"{1}\" is already deployed",
                "The project name is \"{0}\" because \"{1}\" is already deployed.", renamed, project.Name));
            project.Name = renamed;
        }

        if (suffix > 0)
        {
            // A pinned container_name does not move with the project, so it would still collide.
            // Suffix it too, otherwise the repeat launch fights the running deployment for the name.
            foreach (var service in project.Services)
            {
                var pinnedName = (service.Options.Name ?? string.Empty).Trim();
                if (pinnedName.Length == 0)
                    continue;
                var renamed = $"{pinnedName}-{suffix}";
                service.Options.Name = renamed;
                notes.Add(new("Deployment_ContainerRenamed", "container \"{0}\"", "The container name is \"{0}\".", renamed));
            }

            foreach (var network in project.Networks.Where(n => !n.External && !string.IsNullOrWhiteSpace(n.ExplicitName)))
            {
                if (!takenNetworks.Contains(network.ExplicitName!))
                    continue;
                var renamed = $"{network.ExplicitName}-{suffix}";
                notes.Add(new("Deployment_NetworkRenamed", "using network \"{0}\"", "The network name is \"{0}\".", renamed));
                network.ExplicitName = renamed;
            }
        }

        var takenPorts = containers.SelectMany(PublishedHostPorts).ToList();
        foreach (var service in project.Services)
        {
            RemapPorts(service.Options, takenPorts, notes);
        }

        return Adjustment(originalName, project.Name, notes);
    }

    /// <summary>
    /// Adjusts a standalone container run so it deploys alongside existing containers instead of
    /// reusing their name, host port, or named volumes.
    /// </summary>
    public async Task<DeploymentAdjustment> ResolveAsync(RunContainerOptions options, CancellationToken ct = default,
        bool isolateAttachedVolumes = false)
    {
        ArgumentNullException.ThrowIfNull(options);

        var inventory = await wslc.ListContainersAsync(all: true, ct).ConfigureAwait(false);

        var takenNames = new HashSet<string>(
            inventory.Select(c => Normalize(c.Name)).Where(n => n.Length > 0), StringComparer.OrdinalIgnoreCase);
        var takenPorts = inventory.SelectMany(PublishedHostPorts).ToList();

        var notes = new List<DeploymentAdjustmentNote>();
        var originalName = options.Name;
        var resolved = options.Clone();
        var suffix = 0;

        if (!string.IsNullOrWhiteSpace(resolved.Name) && takenNames.Contains(Normalize(resolved.Name)))
        {
            suffix = NextFreeSuffix(resolved.Name!, takenNames);
            var renamed = $"{resolved.Name}-{suffix}";
            notes.Add(new("Deployment_ContainerNameInUse", "named \"{0}\" because \"{1}\" is in use",
                "The container name is \"{0}\" because \"{1}\" is in use.", renamed, resolved.Name));
            resolved.Name = renamed;
        }

        RemapPorts(resolved, takenPorts, notes);

        var sources = NamedVolumeSources(resolved).ToHashSet(StringComparer.Ordinal);
        DeploymentStorageApproval? approval = null;
        if (sources.Count > 0 && (suffix > 0 || isolateAttachedVolumes))
        {
            var existing = await ListVolumeNamesAsync(ct).ConfigureAwait(false);
            var toRename = suffix > 0 ? sources
                : sources.Overlaps(existing) ? await ReadAttachedVolumesAsync(inventory, ct).ConfigureAwait(false)
                : [];
            var taken = new HashSet<string>(existing, StringComparer.Ordinal);
            taken.UnionWith(sources);
            RenameNamedVolumes(resolved, toRename, suffix > 0 ? suffix : 2, taken, notes);
            var approved = NamedVolumeSources(resolved).ToHashSet(StringComparer.Ordinal);
            approval = new(approved.Where(name => !existing.Contains(name)).ToHashSet(StringComparer.Ordinal),
                approved.Where(existing.Contains).ToHashSet(StringComparer.Ordinal));
        }

        options.Name = resolved.Name;
        options.Volumes.Clear();
        options.Volumes.AddRange(resolved.Volumes);
        options.Mounts.Clear();
        options.Mounts.AddRange(resolved.Mounts);
        options.PortMappings.Clear();
        options.PortMappings.AddRange(resolved.PortMappings);
        return Adjustment(originalName, options.Name, notes) with { StorageApproval = approval };
    }

    /// <summary>Rechecks approved storage immediately before running; the engine does not make this atomic.</summary>
    internal async Task<CommandResult> RunResolvedAsync(
        RunContainerOptions options, DeploymentAdjustment adjustment, CancellationToken ct = default)
    {
        if (adjustment.StorageApproval is { } approval)
        {
            bool changed;
            try
            {
                changed = await StorageChangedAsync(approval, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.Text.Json.JsonException
                or IOException or UnauthorizedAccessException or TimeoutException or System.ComponentModel.Win32Exception)
            {
                throw StorageReviewRequired(ex);
            }

            if (changed)
                throw StorageReviewRequired();
        }
        ct.ThrowIfCancellationRequested();
        return await wslc.RunContainerAsync(options, ct).ConfigureAwait(false);
    }

    private static InvalidOperationException StorageReviewRequired(Exception? inner = null) => new(UiText.Get(
        "Deployment_StorageReviewRequired",
        "The deployment's named storage changed or could not be verified. Nothing was started. Review the deployment again."),
        inner);

    private async Task<HashSet<string>> ListVolumeNamesAsync(CancellationToken ct) =>
        (await wslc.ListVolumesAsync(ct).ConfigureAwait(false)).Select(v => v.Name).ToHashSet(StringComparer.Ordinal);

    private async Task<bool> StorageChangedAsync(DeploymentStorageApproval approval, CancellationToken ct)
    {
        if (approval.MustBeUnattached.Count > 0)
        {
            var containers = await wslc.ListContainersAsync(all: true, ct).ConfigureAwait(false);
            var attached = await ReadAttachedVolumesAsync(containers, ct).ConfigureAwait(false);
            if (approval.MustBeUnattached.Overlaps(attached))
                return true;
        }

        var existing = await ListVolumeNamesAsync(ct).ConfigureAwait(false);
        return approval.MustBeAbsent.Overlaps(existing) || !approval.MustBeUnattached.IsSubsetOf(existing);
    }

    private async Task<HashSet<string>> ReadAttachedVolumesAsync(
        IReadOnlyList<ContainerInfo> containers, CancellationToken ct)
    {
        var attached = new HashSet<string>(StringComparer.Ordinal);
        foreach (var container in containers)
        {
            if (string.IsNullOrWhiteSpace(container.Id))
                throw StorageInventoryUnavailable();
            var inspect = await wslc.InspectContainerAsync(container.Id, ct).ConfigureAwait(false);
            if (!inspect.Success)
                throw StorageInventoryUnavailable();
            var mounts = ContainerMounts.Parse(inspect.StandardOutput);
            if (!mounts.IsComplete)
                throw StorageInventoryUnavailable();
            attached.UnionWith(mounts.Items.Select(m => m.VolumeName).OfType<string>());
        }
        return attached;
    }

    private static InvalidOperationException StorageInventoryUnavailable() => new(UiText.Get(
        "Deployment_StorageUnknown", "Container storage could not be verified. Nothing was started."));

    private static DeploymentAdjustment Adjustment(string? originalName, string? name, List<DeploymentAdjustmentNote> notes) =>
        new(originalName, name, notes.Select(note => note.EnglishText).ToArray()) { DisplayNotes = notes.ToArray() };

    private sealed record HostBinding(int Port, string Address, string? Protocol);

    private static void RemapPorts(RunContainerOptions options, List<HostBinding> takenPorts, List<DeploymentAdjustmentNote> notes)
    {
        for (var i = 0; i < options.PortMappings.Count; i++)
        {
            if (!TrySplitPort(options.PortMappings[i], out var prefix, out var hostPort, out var rest))
                continue;
            if (hostPort == 0)
                continue;
            var binding = new HostBinding(hostPort, prefix.Length == 0 ? string.Empty : prefix[..^1], PortProtocol(rest));
            if (!takenPorts.Any(other => Conflicts(binding, other)))
            {
                takenPorts.Add(binding);
                continue;
            }

            var free = NextFreePort(binding, takenPorts);
            if (free is null)
                throw new InvalidOperationException(UiText.Get("Deployment_NoAvailablePort",
                    "No available host port could be found. Nothing was started."));

            takenPorts.Add(binding with { Port = free.Value });
            options.PortMappings[i] = $"{prefix}{free.Value.ToString(CultureInfo.InvariantCulture)}{rest}";
            notes.Add(new("Deployment_PortRemapped", "published on host port {0} instead of {1}",
                "The host port is {0} instead of {1}.", free.Value, hostPort));
        }
    }

    private static void RenameNamedVolumes(RunContainerOptions options, HashSet<string> sources, int suffix,
        HashSet<string> taken, List<DeploymentAdjustmentNote> notes)
    {
        var renamed = new List<string>();
        var replacements = new Dictionary<string, string>(StringComparer.Ordinal);
        string Replacement(string source)
        {
            if (replacements.TryGetValue(source, out var existing)) return existing;
            for (var i = suffix; i < MaxAttempts; i++)
            {
                var candidate = $"{source}-{i}";
                if (!taken.Add(candidate)) continue;
                replacements.Add(source, candidate);
                renamed.Add(candidate);
                return candidate;
            }
            throw new InvalidOperationException(UiText.Get("Deployment_NoAvailableVolume",
                "No available volume name could be found. Nothing was started."));
        }
        for (var i = 0; i < options.Volumes.Count; i++)
        {
            var spec = options.Volumes[i].Trim();
            var separator = SourceSeparator(spec);
            var source = NamedVolumeSource(spec);
            if (separator < 0 || source is null || !sources.Contains(source))
                continue;
            options.Volumes[i] = Replacement(source) + spec[separator..];
        }
        foreach (var mount in options.Mounts)
            if (mount.Type.Equals("volume", StringComparison.OrdinalIgnoreCase) &&
                mount.Source is { } source && sources.Contains(source))
                mount.Source = Replacement(source);

        if (renamed.Count > 0)
        {
            var names = string.Join(", ", renamed);
            notes.Add(renamed.Count == 1
                ? new("Deployment_OwnVolume", "using its own volume {0} so it cannot write over existing data",
                    "A separate volume {0} prevents overwriting existing data.", names)
                : new("Deployment_OwnVolumes", "using its own volumes {0} so it cannot write over existing data",
                    "Separate volumes {0} prevent overwriting existing data.", names));
        }
    }

    private static int NextFreeSuffix(string name, HashSet<string> taken)
    {
        for (var i = 2; i < MaxAttempts; i++)
        {
            if (!taken.Contains(Normalize($"{name}-{i}")))
                return i;
        }

        throw new InvalidOperationException(UiText.Get("Deployment_NoAvailableName",
            "No available deployment name could be found. Nothing was started."));
    }

    private static int? NextFreePort(HostBinding binding, List<HostBinding> taken)
    {
        for (var port = binding.Port + 1; port < 65536 && port < binding.Port + MaxAttempts; port++)
        {
            if (!taken.Any(other => Conflicts(binding with { Port = port }, other)))
                return port;
        }

        return null;
    }

    private static bool Conflicts(HostBinding a, HostBinding b) =>
        a.Port == b.Port &&
        PublishedProtocolsOverlap(a.Protocol, b.Protocol) &&
        PublishedAddressesOverlap(a.Address, b.Address);

    internal static bool PublishedProtocolsOverlap(string? a, string? b) =>
        a is null || b is null || a == b;

    internal static string? PublishedInventoryProtocol(PortMapping mapping) =>
        mapping.Protocol switch { 6 => "tcp", 17 => "udp", _ => null };

    internal static bool PublishedAddressesOverlap(string? a, string? b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b))
            return true;
        a = a.Trim().Trim('[', ']');
        b = b.Trim().Trim('[', ']');
        IPAddress.TryParse(a, out var ipA);
        IPAddress.TryParse(b, out var ipB);
        return IsWildcard(ipA) || IsWildcard(ipB) ||
            (ipA is not null && ipB is not null ? ipA.Equals(ipB) : a.Equals(b, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsWildcard(IPAddress? address) =>
        IPAddress.Any.Equals(address) || IPAddress.IPv6Any.Equals(address);

    private static string PortProtocol(string rest)
    {
        var slash = rest.LastIndexOf('/');
        return slash < 0 ? "tcp" : rest[(slash + 1)..].ToLowerInvariant();
    }

    private static IEnumerable<HostBinding> PublishedHostPorts(ContainerInfo container)
    {
        // PortsKnown false means inspect could not resolve them; treat unknown as "not proven free"
        // by simply contributing nothing, since inventing a clash would move ports needlessly.
        foreach (var mapping in container.Ports)
        {
            if (mapping.HostPort > 0)
                yield return new(mapping.HostPort, mapping.BindingAddress ?? string.Empty, PublishedInventoryProtocol(mapping));
        }
    }

    /// <summary>Engine inventory reports names with and without Docker's leading slash.</summary>
    private static string Normalize(string? name) => (name ?? string.Empty).Trim().TrimStart('/');

    /// <summary>
    /// Splits <c>[ip:]host:container[/proto]</c> into the text before the host port, the host port,
    /// and everything after it, so a remap preserves any bind address and protocol exactly.
    /// </summary>
    private static bool TrySplitPort(string mapping, out string prefix, out int hostPort, out string rest)
    {
        prefix = string.Empty;
        rest = string.Empty;
        hostPort = 0;
        if (string.IsNullOrWhiteSpace(mapping))
            return false;

        var parts = mapping.Split(':');
        if (parts.Length < 2)
            return false;

        // The host port is the second-to-last colon-separated field in every supported form.
        var hostIndex = parts.Length - 2;
        if (!int.TryParse(parts[hostIndex], NumberStyles.None, CultureInfo.InvariantCulture, out hostPort))
            return false;

        prefix = hostIndex == 0 ? string.Empty : string.Join(':', parts[..hostIndex]) + ":";
        rest = ":" + string.Join(':', parts[(hostIndex + 1)..]);
        return true;
    }

    /// <summary>Index of the colon separating a mount's source from its target, or -1.</summary>
    private static int SourceSeparator(string spec) => spec.LastIndexOf(":/", StringComparison.Ordinal);

    private static string? NamedVolumeSource(string spec)
    {
        spec = spec.Trim();
        var separator = SourceSeparator(spec);
        if (separator <= 0) return null;
        var source = spec[..separator];
        return ContainerMount.IsVolumeIdentifier(source) ? source : null;
    }

    private static IEnumerable<string> NamedVolumeSources(RunContainerOptions options) =>
        options.Volumes.Select(NamedVolumeSource).OfType<string>()
            .Concat(options.Mounts.Where(m => m.Type.Equals("volume", StringComparison.OrdinalIgnoreCase)
                && ContainerMount.IsVolumeIdentifier(m.Source)).Select(m => m.Source!));
}
