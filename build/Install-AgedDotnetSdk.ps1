# Copyright (C) 2026 Michael Hacker
# SPDX-License-Identifier: GPL-3.0-or-later
# This program is free software: you can redistribute it and/or modify it under the
# terms of the GNU General Public License as published by the Free Software Foundation,
# either version 3 of the License, or (at your option) any later version.
# This program is distributed without any warranty; without even the implied warranty
# of MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See <https://www.gnu.org/licenses/>.
<#
.SYNOPSIS
    Installs an age-approved SDK archive without downloading a separate latest runtime.
#>
[CmdletBinding()]
param([Parameter(Mandatory)][string]$InstallDirectory)

$ErrorActionPreference = 'Stop'

function Select-AgedDotnetSdk {
    param($Metadata, [DateTimeOffset]$Now = [DateTimeOffset]::UtcNow)

    $cutoff = $Now.UtcDateTime.AddDays(-7).Date
    $candidates = foreach ($release in $Metadata.releases) {
        if (-not $release.'release-date') { throw 'SDK release metadata has no publication date.' }
        $published = [datetime]::ParseExact($release.'release-date', 'yyyy-MM-dd', [cultureinfo]::InvariantCulture)
        # Metadata provides dates, not times; require the entire release day to precede the cutoff.
        if ($published -ge $cutoff) { continue }
        foreach ($sdk in $release.sdks) {
            if ($sdk.version -match '^\d+\.\d+\.\d+$') { $sdk }
        }
    }
    $selected = $candidates | Sort-Object { [version]$_.version } -Descending | Select-Object -First 1
    if (-not $selected) { throw 'No stable .NET SDK satisfies the seven-day dependency-age requirement.' }
    return $selected
}

function Install-AgedDotnetSdk {
    param([string]$InstallDirectory)

    $metadata = Invoke-RestMethod 'https://builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json'
    $selected = Select-AgedDotnetSdk $metadata
    $files = @($selected.files | Where-Object name -eq 'dotnet-sdk-win-x64.zip')
    if ($files.Count -ne 1 -or $files[0].hash -notmatch '^[a-fA-F0-9]{128}$') {
        throw 'SDK archive metadata has no unambiguous SHA-512 checksum.'
    }
    $file = $files[0]
    $uri = [uri]$file.url
    if ($uri.Scheme -ne 'https' -or
        $uri.Host -notin @('builds.dotnet.microsoft.com', 'download.visualstudio.microsoft.com')) {
        throw 'SDK archive URL is not an official HTTPS download.'
    }
    $install = [IO.Path]::GetFullPath($InstallDirectory).TrimEnd('\')
    $archive = "$install.zip"
    if ((Test-Path -LiteralPath $install) -or (Test-Path -LiteralPath $archive)) {
        throw 'SDK installation requires a fresh directory and archive path.'
    }
    try {
        Invoke-WebRequest -Uri $uri.AbsoluteUri -OutFile $archive
        if ((Get-FileHash -LiteralPath $archive -Algorithm SHA512).Hash -ne $file.hash) {
            throw 'SDK archive SHA-512 checksum mismatch.'
        }
        Expand-Archive -LiteralPath $archive -DestinationPath $install
        if (-not (Test-Path -LiteralPath (Join-Path $install 'dotnet.exe')) -or
            -not (Test-Path -LiteralPath (Join-Path $install "sdk\$($selected.version)\dotnet.dll"))) {
            throw 'SDK archive does not contain the selected Windows x64 SDK.'
        }
        Write-Host "Installed age-approved .NET SDK $($selected.version) in $install"
    }
    finally {
        if (Test-Path -LiteralPath $archive) { Remove-Item -LiteralPath $archive }
    }
}

Install-AgedDotnetSdk -InstallDirectory $InstallDirectory
