#!/usr/bin/env pwsh
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$root = (Resolve-Path $PSScriptRoot).Path
Set-Location $root

$solution = Join-Path $root 'Absynthium_AdminSentinel.sln'
$project = Join-Path $root 'Absynthium_AdminSentinel\Absynthium_AdminSentinel.csproj'
$projectDir = Split-Path -Parent $project
$targetFramework = 'net10.0'
$buildOutput = Join-Path $projectDir "bin\Release\$targetFramework"

$compiledRoot = Join-Path $root 'compiled'
$counterStrikeSharpRoot = Join-Path $compiledRoot 'counterstrikesharp'
$pluginTarget = Join-Path $counterStrikeSharpRoot 'plugins\Absynthium_AdminSentinel'
$configTarget = Join-Path $counterStrikeSharpRoot 'configs\plugins\Absynthium_AdminSentinel'
$zipPath = Join-Path $compiledRoot 'Absynthium_AdminSentinel.zip'

$parentRoot = Split-Path -Parent $root
$menuRoot = Join-Path $parentRoot 'Absynthium_Menu'
$menuCompileScript = Join-Path $menuRoot 'compile.ps1'
$menuCompiledRoot = Join-Path $menuRoot 'compiled\counterstrikesharp'
$menuPluginSource = Join-Path $menuCompiledRoot 'plugins\Absynthium_MenuCore'
$menuApiSource = Join-Path $menuCompiledRoot 'shared\Absynthium_MenuApi'
$menuPluginTarget = Join-Path $counterStrikeSharpRoot 'plugins\Absynthium_MenuCore'
$menuApiTarget = Join-Path $counterStrikeSharpRoot 'shared\Absynthium_MenuApi'

$configFileName = 'admin_sentinel_config.json'
$legacyConfigFileName = 'admin_sentinel_config.jsonc'
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)

function Invoke-Dotnet {
    param([Parameter(Mandatory = $true)][string[]]$Arguments)

    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet failed with exit code $LASTEXITCODE."
    }
}

function Copy-DirectoryContents {
    param(
        [Parameter(Mandatory = $true)][string]$Source,
        [Parameter(Mandatory = $true)][string]$Destination
    )

    if (-not (Test-Path -LiteralPath $Source -PathType Container)) {
        throw "Required directory not found: $Source"
    }

    New-Item -ItemType Directory -Path $Destination -Force | Out-Null
    Copy-Item -Path (Join-Path $Source '*') -Destination $Destination -Recurse -Force
}

if (-not (Test-Path -LiteralPath $project -PathType Leaf)) {
    throw "Project file not found: $project"
}

if (-not (Test-Path -LiteralPath $menuCompileScript -PathType Leaf)) {
    throw "Absynthium_Menu is required next to this repository: $menuCompileScript"
}

# Preserve the newest staged AdminSentinel configuration across packaging runs.
$preservedConfig = $null
$configCandidates = @(
    @(
        Join-Path $configTarget $configFileName
        Join-Path $configTarget $legacyConfigFileName
        Join-Path $pluginTarget $configFileName
        Join-Path $pluginTarget $legacyConfigFileName
    ) | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } |
        ForEach-Object { Get-Item -LiteralPath $_ } |
        Sort-Object LastWriteTimeUtc -Descending
)

if ($configCandidates.Count -gt 0) {
    $preservedConfig = [IO.File]::ReadAllText($configCandidates[0].FullName)
    Write-Host "[INFO] Preserving AdminSentinel config from $($configCandidates[0].FullName)"
}

if (Test-Path -LiteralPath $compiledRoot) {
    $resolvedCompiledRoot = (Resolve-Path -LiteralPath $compiledRoot).Path
    if (-not $resolvedCompiledRoot.StartsWith($root + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Refusing to clean outside the repository: $resolvedCompiledRoot"
    }

    Remove-Item -LiteralPath $resolvedCompiledRoot -Recurse -Force
}

New-Item -ItemType Directory -Path $pluginTarget -Force | Out-Null
New-Item -ItemType Directory -Path $configTarget -Force | Out-Null

Invoke-Dotnet -Arguments @('restore', $solution, '--nologo')
Invoke-Dotnet -Arguments @('build', $project, '-c', 'Release', '--no-restore', '--nologo')

if (-not (Test-Path -LiteralPath $buildOutput -PathType Container)) {
    throw "Build output not found: $buildOutput"
}

Copy-Item -Path (Join-Path $buildOutput '*') -Destination $pluginTarget -Recurse -Force

# CounterStrikeSharp and the menu contract are supplied by the server/shared folders.
foreach ($dependencyName in @('CounterStrikeSharp.API.dll', 'Absynthium_MenuApi.dll')) {
    $dependencyPath = Join-Path $pluginTarget $dependencyName
    if (Test-Path -LiteralPath $dependencyPath -PathType Leaf) {
        Remove-Item -LiteralPath $dependencyPath -Force
    }
}

if ($null -eq $preservedConfig) {
    $preservedConfig = @'
{
  "Debug": false,
  "FullAlltalkEnabled": false,
  "AutoAlltalkMaxPlayers": 0,
  "AllowMenuPermissionBypass": false,
  "Permissions": {
    "Root": "@css/root",
    "MenuOpen": "",
    "EnemyMonitor": "@css/ban",
    "TalkToServer": "@css/chat",
    "Alltalk": "@css/chat",
    "AdminVoiceCommand": "@css/chat",
    "AdminVoiceAudience": "@css/ban"
  },
  "Commands": {
    "EnemyVoice": "css_enemyvoice",
    "EnemyChat": "css_enemychat",
    "TalkToServer": "css_talktoserver",
    "Alltalk": "css_alltalk",
    "AdminVoice": "admin_voice",
    "OpenMenu": "css_sentinel"
  }
}
'@
}

[IO.File]::WriteAllText((Join-Path $configTarget $configFileName), $preservedConfig, $utf8NoBom)

Write-Host '[INFO] Building Absynthium_Menu companion plugin...'
& powershell -NoProfile -ExecutionPolicy Bypass -File $menuCompileScript -Configuration Release
if ($LASTEXITCODE -ne 0) {
    throw "Absynthium_Menu compile script exited with code $LASTEXITCODE."
}

Copy-DirectoryContents -Source $menuPluginSource -Destination $menuPluginTarget
Copy-DirectoryContents -Source $menuApiSource -Destination $menuApiTarget

Compress-Archive -Path (Join-Path $counterStrikeSharpRoot '*') -DestinationPath $zipPath -Force

Write-Host '[OK] Build finished.'
Write-Host " - Plugin: $pluginTarget"
Write-Host " - Menu:   $menuPluginTarget"
Write-Host " - API:    $menuApiTarget"
Write-Host " - Config: $configTarget"
Write-Host " - Zip:    $zipPath"
