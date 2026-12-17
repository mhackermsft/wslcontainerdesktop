# Copyright (C) 2026 Michael Hacker
# SPDX-License-Identifier: GPL-3.0-or-later
# This program is free software: you can redistribute it and/or modify it under the
# terms of the GNU General Public License as published by the Free Software Foundation,
# either version 3 of the License, or (at your option) any later version.
# This program is distributed without any warranty; without even the implied warranty
# of MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See <https://www.gnu.org/licenses/>.
<#
.SYNOPSIS
    Dependency-free SDK age and archive checks. Never downloads or executes software.
#>
$ErrorActionPreference = 'Stop'
$source = Join-Path (Split-Path -Parent $PSScriptRoot) 'build\Install-AgedDotnetSdk.ps1'
$tokens = $null
$errors = $null
$ast = [Management.Automation.Language.Parser]::ParseFile($source, [ref]$tokens, [ref]$errors)
if ($errors.Count) { throw 'SDK installer must parse.' }
$functions = $ast.EndBlock.Statements |
    Where-Object { $_ -is [Management.Automation.Language.FunctionDefinitionAst] }
. ([scriptblock]::Create(($functions.Extent.Text -join "`n")))

function Assert-True([bool]$Condition, [string]$Message) {
    if (-not $Condition) { throw $Message }
}
function Assert-Error([scriptblock]$Action, [string]$Pattern) {
    $message = $null
    try { & $Action } catch { $message = $_.Exception.Message }
    Assert-True ($null -ne $message -and $message -match $Pattern) "Expected '$Pattern', got '$message'."
}
function Release([string]$Version, [string]$Date) {
    return @{ 'release-date' = $Date; sdks = @(@{ version = $Version }) }
}

$now = [DateTimeOffset]'2026-12-17T18:00:00Z'
$metadata = @{ releases = @(
    (Release '10.0.405' '2026-12-08'),
    (Release '10.0.406' '2026-12-16'),
    (Release '10.0.500-preview.1' '2026-11-01'),
    (Release '10.0.404' '2026-11-10')
) }
Assert-True ((Select-AgedDotnetSdk $metadata $now).version -eq '10.0.405') 'Skip too-new SDKs and previews.'
Assert-Error { Select-AgedDotnetSdk @{ releases = @((Release '10.0.406' '2026-12-10')) } $now } 'No stable'
Assert-True ((Select-AgedDotnetSdk @{ releases = @((Release '10.0.406' '2026-12-09')) } $now).version -eq '10.0.406') 'Accept an SDK whose entire publication day is older than seven days.'
Assert-Error { Select-AgedDotnetSdk @{ releases = @(@{ sdks = @() }) } $now } 'no publication date'

$testRoot = Join-Path ([IO.Path]::GetTempPath()) "DotnetSdkTests-$([guid]::NewGuid().ToString('N'))"
try {
    New-Item -ItemType Directory -Path (Join-Path $testRoot 'fixture\sdk\10.0.405') | Out-Null
    [IO.File]::WriteAllText((Join-Path $testRoot 'fixture\dotnet.exe'), 'inert fixture')
    [IO.File]::WriteAllText((Join-Path $testRoot 'fixture\sdk\10.0.405\dotnet.dll'), 'inert fixture')
    $fixture = Join-Path $testRoot 'fixture.zip'
    Compress-Archive -Path (Join-Path $testRoot 'fixture\*') -DestinationPath $fixture
    $hash = (Get-FileHash -LiteralPath $fixture -Algorithm SHA512).Hash
    $file = @{ name = 'dotnet-sdk-win-x64.zip'; url = 'https://builds.dotnet.microsoft.com/dotnet/Sdk/10.0.405/dotnet-sdk-10.0.405-win-x64.zip'; hash = $hash }
    $script:metadata = @{ releases = @(@{ 'release-date' = '2020-01-01'; sdks = @(@{ version = '10.0.405'; files = @($file) }) }) }
    $script:downloads = @()
    function Invoke-RestMethod($Uri) {
        Assert-True ($Uri -eq 'https://builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json') 'Use official release metadata.'
        return $script:metadata
    }
    function Invoke-WebRequest($Uri, $OutFile) {
        $script:downloads += $Uri
        Copy-Item -LiteralPath $fixture -Destination $OutFile
    }
    $install = Join-Path $testRoot 'installed'
    Install-AgedDotnetSdk $install
    Assert-True ($script:downloads.Count -eq 1 -and $script:downloads[0] -eq $file.url) 'Download only the selected SDK archive, never a latest runtime.'
    Assert-True (Test-Path -LiteralPath (Join-Path $install 'sdk\10.0.405\dotnet.dll')) 'Extract the verified SDK.'
    Assert-True (-not (Test-Path -LiteralPath "$install.zip")) 'Clean up the downloaded archive.'
    Assert-Error { Install-AgedDotnetSdk $install } 'fresh directory'
    Assert-True ($script:downloads.Count -eq 1) 'Reject an existing SDK directory before downloading.'

    $file.hash = '0' * 128
    $badInstall = Join-Path $testRoot 'bad-checksum'
    Assert-Error { Install-AgedDotnetSdk $badInstall } 'checksum mismatch'
    Assert-True (-not (Test-Path -LiteralPath $badInstall)) 'Never extract an unverified archive.'
    Assert-True (-not (Test-Path -LiteralPath "$badInstall.zip")) 'Clean up rejected downloads.'

    $file.hash = $null
    Assert-Error { Install-AgedDotnetSdk (Join-Path $testRoot 'no-checksum') } 'no unambiguous SHA-512'
    $file.hash = $hash
    $file.url = 'https://untrusted.invalid/sdk.zip'
    Assert-Error { Install-AgedDotnetSdk (Join-Path $testRoot 'wrong-origin') } 'not an official HTTPS'
    Assert-True ($script:downloads.Count -eq 2) 'Reject incomplete or untrusted metadata before downloading.'
    Write-Host 'PASS: SDK age boundaries, exact archive download, checksum enforcement, isolation, and cleanup.'
}
finally {
    if (Test-Path -LiteralPath $testRoot) { Remove-Item -LiteralPath $testRoot -Recurse -Force }
}
