#!/usr/bin/env pwsh
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $root

$solution = Join-Path $root 'Absynthium_AdminSentinel.sln'
$project = Join-Path $root 'Absynthium_AdminSentinel/Absynthium_AdminSentinel.csproj'

if (-not (Test-Path $project)) {
    throw "Project file not found at $project"
}

[xml]$projectXml = Get-Content -Raw $project
function Get-ProjectPropertyValue {
    param (
        [Parameter(Mandatory = $true)][xml]$ProjectXml,
        [Parameter(Mandatory = $true)][string]$PropertyName
    )

    $node = $ProjectXml.SelectSingleNode("//Project/PropertyGroup/$PropertyName")
    if ($node -and $node.InnerText) {
        return [string]$node.InnerText
    }

    return ''
}

$assemblyName = Get-ProjectPropertyValue -ProjectXml $projectXml -PropertyName 'AssemblyName'
if ([string]::IsNullOrWhiteSpace($assemblyName)) {
    $assemblyName = [System.IO.Path]::GetFileNameWithoutExtension($project)
}

$targetFramework = Get-ProjectPropertyValue -ProjectXml $projectXml -PropertyName 'TargetFramework'
if ([string]::IsNullOrWhiteSpace($targetFramework)) {
    throw "TargetFramework not found in $project"
}

$projectDir = Split-Path -Parent $project
$buildOutput = Join-Path $projectDir "bin/Release/$targetFramework"
$compiledRoot = Join-Path $root 'compiled'
$counterStrikeSharpRoot = Join-Path $compiledRoot 'counterstrikesharp'
$zipPath = Join-Path $compiledRoot "$assemblyName.zip"
$pluginTarget = Join-Path $compiledRoot "counterstrikesharp/plugins/$assemblyName"
$adminSentinelConfigTarget = Join-Path $compiledRoot 'counterstrikesharp/configs/plugins/Absynthium_AdminSentinel'
$adminSentinelConfigFileName = 'admin_sentinel_config.json'
$adminSentinelLegacyConfigFileName = 'admin_sentinel_config.jsonc'
$parentRoot = Split-Path -Parent $root
$sharpModMenuRoot = Join-Path $parentRoot 'SharpModMenu'
$sharpModMenuCompileScript = Join-Path $sharpModMenuRoot 'compile.ps1'
$sharpModMenuCompiledRoot = Join-Path $sharpModMenuRoot 'compiled/counterstrikesharp'
$sharpModMenuProject = Join-Path $sharpModMenuRoot 'src/SharpModMenu/SharpModMenu.csproj'
$sharpModMenuSharedTarget = Join-Path $compiledRoot 'counterstrikesharp/shared/SharpModMenu'
$sharpModMenuPluginTarget = Join-Path $compiledRoot 'counterstrikesharp/plugins/SharpModMenu'
$sharpModMenuConfigTarget = Join-Path $compiledRoot 'counterstrikesharp/configs/plugins/SharpModMenu'
$cssUniversalSharedTarget = Join-Path $compiledRoot 'counterstrikesharp/shared/CSSUniversalMenuAPI'
$cssUniversalNugetLibRoot = Join-Path $env:USERPROFILE '.nuget/packages/cssuniversalmenuapi/0.4.0/lib'
$cssUniversalNugetDll = $null
if (Test-Path $cssUniversalNugetLibRoot) {
    $cssUniversalNugetDll = Get-ChildItem -Path $cssUniversalNugetLibRoot -Filter 'CSSUniversalMenuAPI.dll' -Recurse -File |
        Sort-Object @{ Expression = { if ($_.FullName -like "*\$targetFramework\*") { 0 } else { 1 } } }, FullName |
        Select-Object -First 1 -ExpandProperty FullName
}
$sharpModMenuDataFiles = @('sharpmodmenu_config.jsonc', 'menu_config.jsonc', 'sharpmodmenu_translations.jsonc', 'menu_translations.jsonc')
$adminSentinelConfigFiles = @($adminSentinelConfigFileName, $adminSentinelLegacyConfigFileName)
$existingAdminSentinelConfigDir = Join-Path $compiledRoot 'counterstrikesharp/configs/plugins/Absynthium_AdminSentinel'
$existingAdminSentinelPluginDir = Join-Path $compiledRoot "counterstrikesharp/plugins/$assemblyName"
$existingSharpModMenuConfigDir = Join-Path $compiledRoot 'counterstrikesharp/configs/plugins/SharpModMenu'
$existingSharpModMenuSharedDir = Join-Path $compiledRoot 'counterstrikesharp/shared/SharpModMenu'
$existingSharpModMenuPluginDir = Join-Path $compiledRoot 'counterstrikesharp/plugins/SharpModMenu'
$adminSentinelPreservedDataRoot = Join-Path ([System.IO.Path]::GetTempPath()) ("adminsentinel-config-backup-" + [Guid]::NewGuid().ToString("N"))
$adminSentinelPreservedDataFiles = @{}
$sharpModMenuPreservedDataRoot = Join-Path ([System.IO.Path]::GetTempPath()) ("adminsentinel-sharpmodmenu-config-backup-" + [Guid]::NewGuid().ToString("N"))
$sharpModMenuPreservedDataFiles = @{}

function Backup-DataFiles {
    param (
        [Parameter(Mandatory = $true)][string[]]$FileNames,
        [Parameter(Mandatory = $true)][string[]]$SourceDirectories,
        [Parameter(Mandatory = $true)][string]$BackupRoot,
        [Parameter(Mandatory = $true)][hashtable]$BackupMap
    )

    foreach ($fileName in $FileNames) {
        $bestCandidatePath = $null
        $bestCandidateWriteTime = [DateTime]::MinValue

        foreach ($sourceDir in $SourceDirectories) {
            $candidate = Join-Path $sourceDir $fileName
            if (-not (Test-Path $candidate)) {
                continue
            }

            try {
                $candidateWriteTime = (Get-Item $candidate).LastWriteTimeUtc
            } catch {
                $candidateWriteTime = [DateTime]::MinValue
            }

            if (-not $bestCandidatePath -or $candidateWriteTime -gt $bestCandidateWriteTime) {
                $bestCandidatePath = $candidate
                $bestCandidateWriteTime = $candidateWriteTime
            }
        }

        if ($bestCandidatePath) {
            New-Item -ItemType Directory -Path $BackupRoot -Force | Out-Null
            $backupPath = Join-Path $BackupRoot $fileName
            Copy-Item -Path $bestCandidatePath -Destination $backupPath -Force
            $BackupMap[$fileName] = $backupPath
        }
    }
}

function Restore-DataFiles {
    param (
        [Parameter(Mandatory = $true)][hashtable]$BackupMap,
        [Parameter(Mandatory = $true)][string[]]$TargetDirectories
    )

    foreach ($entry in $BackupMap.GetEnumerator()) {
        foreach ($targetDir in $TargetDirectories) {
            New-Item -ItemType Directory -Path $targetDir -Force | Out-Null
            Copy-Item -Path $entry.Value -Destination (Join-Path $targetDir $entry.Key) -Force
        }
    }
}

Backup-DataFiles -FileNames $sharpModMenuDataFiles -SourceDirectories @($existingSharpModMenuConfigDir, $existingSharpModMenuSharedDir, $existingSharpModMenuPluginDir) -BackupRoot $sharpModMenuPreservedDataRoot -BackupMap $sharpModMenuPreservedDataFiles
if ($sharpModMenuPreservedDataFiles.Count -gt 0) {
    Write-Host "[INFO] Preserving existing SharpModMenu config files: $($sharpModMenuPreservedDataFiles.Keys -join ', ')"
}

Backup-DataFiles -FileNames $adminSentinelConfigFiles -SourceDirectories @($existingAdminSentinelConfigDir, $existingAdminSentinelPluginDir) -BackupRoot $adminSentinelPreservedDataRoot -BackupMap $adminSentinelPreservedDataFiles
if ($adminSentinelPreservedDataFiles.Count -gt 0) {
    Write-Host "[INFO] Preserving existing AdminSentinel config files: $($adminSentinelPreservedDataFiles.Keys -join ', ')"
}

# Clean staged CounterStrikeSharp output while preserving unrelated compiled data.
Remove-Item -Recurse -Force $counterStrikeSharpRoot -ErrorAction SilentlyContinue
Remove-Item -Force $zipPath -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Path $pluginTarget -Force | Out-Null

if (Test-Path $solution) {
    Remove-Item -Recurse -Force $buildOutput -ErrorAction SilentlyContinue
    dotnet restore $solution
    dotnet build $project -c Release --no-restore --nologo
} else {
    Write-Host "[WARN] Solution not found at $solution. Building project directly."
    Remove-Item -Recurse -Force $buildOutput -ErrorAction SilentlyContinue
    dotnet restore $project
    dotnet build $project -c Release --no-restore --nologo
}

if (-not (Test-Path $buildOutput)) {
    throw "Build output not found at $buildOutput"
}

# Stage plugin files
Copy-Item -Path (Join-Path $buildOutput '*') -Destination $pluginTarget -Recurse -Force

# Stage AdminSentinel JSON config in configs/plugins/Absynthium_AdminSentinel.
New-Item -ItemType Directory -Path $adminSentinelConfigTarget -Force | Out-Null
if ($adminSentinelPreservedDataFiles.Count -gt 0) {
    Restore-DataFiles -BackupMap $adminSentinelPreservedDataFiles -TargetDirectories @($adminSentinelConfigTarget)
    Write-Host "[OK] Restored preserved AdminSentinel config files."
} else {
    $defaultAdminSentinelConfig = @"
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
"@
    Set-Content -Path (Join-Path $adminSentinelConfigTarget $adminSentinelConfigFileName) -Value $defaultAdminSentinelConfig
    Write-Host "[OK] AdminSentinel default config staged in configs/plugins/Absynthium_AdminSentinel."
}

$adminSentinelConfigPath = Join-Path $adminSentinelConfigTarget $adminSentinelConfigFileName
$adminSentinelLegacyConfigPath = Join-Path $adminSentinelConfigTarget $adminSentinelLegacyConfigFileName
if ((-not (Test-Path $adminSentinelConfigPath)) -and (Test-Path $adminSentinelLegacyConfigPath)) {
    Copy-Item -Path $adminSentinelLegacyConfigPath -Destination $adminSentinelConfigPath -Force
}
if (Test-Path $adminSentinelLegacyConfigPath) {
    Remove-Item -Path $adminSentinelLegacyConfigPath -Force
}

# Keep only linux and Windows runtimes to mirror release packaging
$runtimeDir = Join-Path $pluginTarget 'runtimes'
if (Test-Path $runtimeDir) {
    $keep = @('linux-x64', 'win-x64')
    Get-ChildItem $runtimeDir -Directory | Where-Object { $keep -notcontains $_.Name } | Remove-Item -Recurse -Force
} else {
    Write-Host '[WARN] No runtimes directory found in build output.'
}

# Strip CSS API (already provided by server)
$cssApi = Join-Path $pluginTarget 'CounterStrikeSharp.API.dll'
if (Test-Path $cssApi) {
    Remove-Item $cssApi -Force
}

# Keep CSSUniversalMenuAPI in shared only.
$sentinelCssUniversal = Join-Path $pluginTarget 'CSSUniversalMenuAPI.dll'
if (Test-Path $sentinelCssUniversal) {
    Remove-Item $sentinelCssUniversal -Force
}

$cssUniversalSource = @(
    (Join-Path $buildOutput 'CSSUniversalMenuAPI.dll')
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $cssUniversalSource -and $cssUniversalNugetDll -and (Test-Path $cssUniversalNugetDll)) {
    $cssUniversalSource = $cssUniversalNugetDll
}

if ($cssUniversalSource) {
    New-Item -ItemType Directory -Path $cssUniversalSharedTarget -Force | Out-Null
    Copy-Item -Path $cssUniversalSource -Destination (Join-Path $cssUniversalSharedTarget 'CSSUniversalMenuAPI.dll') -Force
    Write-Host "[OK] CSSUniversalMenuAPI staged in shared/CSSUniversalMenuAPI."
} else {
    Write-Host "[WARN] CSSUniversalMenuAPI.dll source not found; shared/CSSUniversalMenuAPI will be missing."
}

# Optional companion packaging: if SharpModMenu source repo exists next to this repo,
# prefer its own compile.ps1, then fall back to direct project publish.
$sharpModMenuStaged = $false

if (Test-Path $sharpModMenuCompileScript) {
    Write-Host "[INFO] SharpModMenu compile script detected, building companion menu driver..."
    try {
        powershell -ExecutionPolicy Bypass -File $sharpModMenuCompileScript
        if ($LASTEXITCODE -ne 0) {
            throw "SharpModMenu compile script exited with code $LASTEXITCODE"
        }

        $externalSharpModMenuPlugin = Join-Path $sharpModMenuCompiledRoot 'plugins/SharpModMenu'
        $externalSharpModMenuShared = Join-Path $sharpModMenuCompiledRoot 'shared/SharpModMenu'
        $externalSharpModMenuConfig = Join-Path $sharpModMenuCompiledRoot 'configs/plugins/SharpModMenu'
        $externalCssUniversalShared = Join-Path $sharpModMenuCompiledRoot 'shared/CSSUniversalMenuAPI'

        if (Test-Path $externalSharpModMenuPlugin) {
            New-Item -ItemType Directory -Path $sharpModMenuPluginTarget -Force | Out-Null
            Copy-Item -Path (Join-Path $externalSharpModMenuPlugin '*') -Destination $sharpModMenuPluginTarget -Recurse -Force
            $sharpModMenuStaged = $true
        } else {
            Write-Host "[WARN] SharpModMenu external compile did not produce $externalSharpModMenuPlugin"
        }

        if (Test-Path $externalSharpModMenuShared) {
            New-Item -ItemType Directory -Path $sharpModMenuSharedTarget -Force | Out-Null
            Copy-Item -Path (Join-Path $externalSharpModMenuShared '*') -Destination $sharpModMenuSharedTarget -Recurse -Force
        }

        if (Test-Path $externalSharpModMenuConfig) {
            New-Item -ItemType Directory -Path $sharpModMenuConfigTarget -Force | Out-Null
            Copy-Item -Path (Join-Path $externalSharpModMenuConfig '*') -Destination $sharpModMenuConfigTarget -Recurse -Force
        }

        if (Test-Path $externalCssUniversalShared) {
            New-Item -ItemType Directory -Path $cssUniversalSharedTarget -Force | Out-Null
            Copy-Item -Path (Join-Path $externalCssUniversalShared '*') -Destination $cssUniversalSharedTarget -Recurse -Force
            Write-Host "[OK] CSSUniversalMenuAPI synchronized from SharpModMenu compile output."
        }
    } catch {
        Write-Host "[WARN] SharpModMenu compile script failed: $($_.Exception.Message)"
    }
}

if (-not $sharpModMenuStaged -and (Test-Path $sharpModMenuProject)) {
    Write-Host "[INFO] SharpModMenu source detected, using fallback direct publish..."

    [xml]$sharpModMenuProjectXml = Get-Content -Raw $sharpModMenuProject
    $sharpModMenuAssemblyName = Get-ProjectPropertyValue -ProjectXml $sharpModMenuProjectXml -PropertyName 'AssemblyName'
    if ([string]::IsNullOrWhiteSpace($sharpModMenuAssemblyName)) {
        $sharpModMenuAssemblyName = [System.IO.Path]::GetFileNameWithoutExtension($sharpModMenuProject)
    }

    $sharpModMenuTargetFramework = Get-ProjectPropertyValue -ProjectXml $sharpModMenuProjectXml -PropertyName 'TargetFramework'
    if ([string]::IsNullOrWhiteSpace($sharpModMenuTargetFramework)) {
        $sharpModMenuTargetFramework = 'net10.0'
    }

    $sharpModMenuProjectDir = Split-Path -Parent $sharpModMenuProject
    $sharpModMenuPublishOutput = Join-Path $sharpModMenuProjectDir "bin/Release/$sharpModMenuTargetFramework/publish"
    $sharpModMenuDll = Join-Path $sharpModMenuPublishOutput "$sharpModMenuAssemblyName.dll"

    dotnet restore $sharpModMenuProject
    dotnet publish $sharpModMenuProject -c Release --no-restore --nologo

    if (-not (Test-Path $sharpModMenuPublishOutput)) {
        Write-Host "[WARN] SharpModMenu publish output not found at $sharpModMenuPublishOutput"
    } else {
        New-Item -ItemType Directory -Path $sharpModMenuPluginTarget -Force | Out-Null
        Copy-Item -Path (Join-Path $sharpModMenuPublishOutput '*') -Destination $sharpModMenuPluginTarget -Recurse -Force

        if (Test-Path $sharpModMenuDll) {
            New-Item -ItemType Directory -Path $sharpModMenuSharedTarget -Force | Out-Null
            Copy-Item -Path $sharpModMenuDll -Destination (Join-Path $sharpModMenuSharedTarget "$sharpModMenuAssemblyName.dll") -Force

            foreach ($dataFileName in @('sharpmodmenu_config.jsonc', 'menu_config.jsonc', 'sharpmodmenu_translations.jsonc', 'menu_translations.jsonc')) {
                $sourceDataFile = Join-Path $sharpModMenuPublishOutput $dataFileName
                if (Test-Path $sourceDataFile) {
                    New-Item -ItemType Directory -Path $sharpModMenuConfigTarget -Force | Out-Null
                    Copy-Item -Path $sourceDataFile -Destination (Join-Path $sharpModMenuConfigTarget $dataFileName) -Force
                }
            }

            $sharpModMenuStaged = $true
            Write-Host "[OK] SharpModMenu staged in shared and plugins folders."
        } else {
            Write-Host "[WARN] SharpModMenu DLL missing at $sharpModMenuDll"
        }
    }
}

if (-not $sharpModMenuStaged) {
    Write-Host "[WARN] SharpModMenu source/compile not available; companion menu driver was not staged."
} else {
    $sharpModCssApi = Join-Path $sharpModMenuPluginTarget 'CounterStrikeSharp.API.dll'
    if (Test-Path $sharpModCssApi) {
        Remove-Item $sharpModCssApi -Force
    }

    $sharpModCssUniversal = Join-Path $sharpModMenuPluginTarget 'CSSUniversalMenuAPI.dll'
    if (Test-Path $sharpModCssUniversal) {
        Remove-Item $sharpModCssUniversal -Force
    }

    foreach ($dataFileName in $sharpModMenuDataFiles) {
        $pluginDataFile = Join-Path $sharpModMenuPluginTarget $dataFileName
        if (Test-Path $pluginDataFile) {
            New-Item -ItemType Directory -Path $sharpModMenuConfigTarget -Force | Out-Null
            Copy-Item -Path $pluginDataFile -Destination (Join-Path $sharpModMenuConfigTarget $dataFileName) -Force
            Remove-Item -Path $pluginDataFile -Force
        }
    }

    foreach ($dataFileName in $sharpModMenuDataFiles) {
        $sharedDataFile = Join-Path $sharpModMenuSharedTarget $dataFileName
        if (Test-Path $sharedDataFile) {
            New-Item -ItemType Directory -Path $sharpModMenuConfigTarget -Force | Out-Null
            Copy-Item -Path $sharedDataFile -Destination (Join-Path $sharpModMenuConfigTarget $dataFileName) -Force
            Remove-Item -Path $sharedDataFile -Force
        }
    }

    if ($sharpModMenuPreservedDataFiles.Count -gt 0) {
        Restore-DataFiles -BackupMap $sharpModMenuPreservedDataFiles -TargetDirectories @($sharpModMenuConfigTarget)
        Write-Host "[OK] Restored preserved SharpModMenu config files."
    }
}

# Zip the staged plugin for convenience
if (Test-Path $zipPath) {
    Remove-Item $zipPath -Force
}
Compress-Archive -Path (Join-Path $counterStrikeSharpRoot '*') -DestinationPath $zipPath

if (Test-Path $sharpModMenuPreservedDataRoot) {
    Remove-Item -Recurse -Force $sharpModMenuPreservedDataRoot -ErrorAction SilentlyContinue
}
if (Test-Path $adminSentinelPreservedDataRoot) {
    Remove-Item -Recurse -Force $adminSentinelPreservedDataRoot -ErrorAction SilentlyContinue
}

Write-Host "[OK] Build finished."
Write-Host " - Folder: $pluginTarget"
Write-Host " - Config: $adminSentinelConfigTarget"
Write-Host " - Zip:    $zipPath"

