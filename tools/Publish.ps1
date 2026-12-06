# .SYNOPSIS
# Publishes the Eden Launcher for all supported platforms.
# .DESCRIPTION
# Publishes the Eden Launcher for all supported platforms.
# .PARAMETER Platforms
# An array of platforms to publish for. Defaults to 'win-x64' and 'linux-x64'.
# .EXAMPLE
# .\Publish.ps1 -Platforms @('win-x64', 'linux-x64')
# This command will publish the Eden Launcher for all supported platforms.
# .NOTES
# This script is part of the Eden Launcher project and is used to automate the publishing process for different platforms. It requires the .NET SDK to be installed and available in the system's PATH.

[CmdletBinding()]
param(
    $Platforms = @('win-x64', 'linux-x64')
)

$ErrorActionPreference = 'Stop'
$repositoryRoot = Split-Path -Parent $PSScriptRoot

foreach ($platform in $Platforms) {
    $output = Join-Path $repositoryRoot "artifacts/publish/$platform"
    Push-Location -LiteralPath $repositoryRoot
    try {
        & dotnet publish src/Eden.Launcher/Eden.Launcher.csproj -c Release -r $platform --self-contained true -o $output
        if ($LASTEXITCODE -ne 0) {
            throw "Launcher publishing failed for platform '$platform'."
        }
        Copy-Item -LiteralPath (Join-Path $repositoryRoot 'README.md') -Destination $output
        Copy-Item -LiteralPath (Join-Path $repositoryRoot 'docs') -Destination $output -Recurse -Force
    }
    finally {
        Pop-Location
    }
}
