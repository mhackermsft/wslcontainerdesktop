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
using System.Text.RegularExpressions;
using WslContainerDesktop.Models;

namespace WslContainerDesktop.Services;

/// <summary>
/// Decision returned when mapping a Compose restart policy to a native <c>wslc --restart</c> value or
/// to app-owned restarts. <see cref="Argument"/> is set only when <see cref="Native"/> is true.
/// </summary>
public sealed record NativeRestartSelection(bool Native, string? Argument, string? Diagnostic = null);

/// <summary>
/// Chooses who owns a restart policy. The engine owns it when the configured <c>wslc</c> advertises
/// <c>--restart</c> and accepts the requested value, so restarts continue while the desktop is closed;
/// otherwise <c>RestartPolicyWatchdog</c> owns it. Exactly one owner is ever chosen, so a container is
/// never restarted twice.
/// </summary>
public static class NativeRestartPolicy
{
    /// <summary>First WSL release whose <c>--restart</c> accepts <c>on-failure[:max-retries]</c> and <c>unless-stopped</c>.</summary>
    private static readonly Version ExtendedPoliciesVersion = new(3, 1, 0);

    private static readonly Regex Accepted = new(@"^(no|always|unless-stopped|on-failure(:[1-9][0-9]{0,8})?)$",
        RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <summary>Formats a Compose policy as a <c>--restart</c> value; null means the engine default (<c>no</c>).</summary>
    public static string? Format(RestartPolicyKind policy, int? maxRetries) => policy switch
    {
        RestartPolicyKind.Always => "always",
        RestartPolicyKind.UnlessStopped => "unless-stopped",
        RestartPolicyKind.OnFailure => maxRetries is > 0
            ? "on-failure:" + maxRetries.Value.ToString(CultureInfo.InvariantCulture)
            : "on-failure",
        _ => null,
    };

    /// <summary>True when <paramref name="value"/> is a syntactically valid <c>--restart</c> value.</summary>
    public static bool IsValid(string value) => Accepted.IsMatch(value);

    /// <summary>True when <paramref name="value"/> restarts the container (anything other than <c>no</c>).</summary>
    public static bool Restarts(string? value) =>
        !string.IsNullOrWhiteSpace(value) && !string.Equals(value.Trim(), "no", StringComparison.Ordinal);

    /// <summary>
    /// Selects native or app-owned restarts. <paramref name="appAutoHeal"/> is true when the app's health
    /// watchdog already restarts the container, which keeps ownership in the app to avoid double restarts.
    /// </summary>
    public static NativeRestartSelection Select(RestartPolicyKind policy, int? maxRetries,
        WslcCapabilities capabilities, bool forCreate, bool appAutoHeal)
    {
        var value = Format(policy, maxRetries);
        if (value is null)
            return new(false, null);
        if (appAutoHeal)
            return new(false, null, "Restart policy is app-owned because app auto-heal restarts this container; the app must remain open.");

        var feature = forCreate ? WslcFeature.CreateRestart : WslcFeature.RunRestart;
        var capability = capabilities[feature];
        if (capability.Support != WslcCapabilitySupport.Supported)
        {
            var reason = capability.Support == WslcCapabilitySupport.Unknown
                ? $"--restart support is unknown: {capability.Diagnostic}"
                : "--restart is not advertised";
            return new(false, null, $"Using app-owned restarts ({reason}); the app must remain open.");
        }

        // Help text does not list accepted values, so the extended set is gated on the advertised flag plus 3.1.0.
        var extended = capabilities.ParsedVersion is { } version && version >= ExtendedPoliciesVersion;
        if (policy != RestartPolicyKind.Always && !extended)
            return new(false, null,
                $"Using app-owned restarts ('{value}' needs WSL {ExtendedPoliciesVersion} or later); the app must remain open.");

        return new(true, value);
    }
}
