#Requires -Version 5.1
<#
.SYNOPSIS
    构建 AIBridge Mod（Release）。

.DESCRIPTION
    解析顺序：-ManagedDir 参数 > PROBABLY_STOLEN_MANAGED_DIR 环境变量。
    dotnet 解析顺序：PATH 中的 dotnet > C:\Program Files\dotnet\dotnet.exe。

.EXAMPLE
    .\build.ps1 -ManagedDir "E:\SteamLibrary\steamapps\common\Probably Stolen\Probably Stolen_Data\Managed"

.EXAMPLE
    $env:PROBABLY_STOLEN_MANAGED_DIR = "E:\SteamLibrary\steamapps\common\Probably Stolen\Probably Stolen_Data\Managed"
    .\build.ps1
#>
param(
    [string]$ManagedDir,
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $MyInvocation.MyCommand.Path

if (-not $ManagedDir) {
    $ManagedDir = $env:PROBABLY_STOLEN_MANAGED_DIR
}
if (-not $ManagedDir) {
    Write-Error "未指定 ManagedDir。请用 -ManagedDir 参数或设置 PROBABLY_STOLEN_MANAGED_DIR 环境变量，指向 `<游戏目录>\Probably Stolen_Data\Managed`。"
}
if (-not (Test-Path (Join-Path $ManagedDir "Assembly-CSharp.dll"))) {
    Write-Error "ManagedDir 无效（找不到 Assembly-CSharp.dll）：$ManagedDir"
}

$dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
if ($dotnet) {
    $dotnetPath = $dotnet.Source
} elseif (Test-Path "C:\Program Files\dotnet\dotnet.exe") {
    $dotnetPath = "C:\Program Files\dotnet\dotnet.exe"
} else {
    Write-Error "找不到 dotnet。请安装 .NET SDK 或将其加入 PATH。"
}

# Git Bash / MSYS 启动子进程时会丢弃名字带括号的 ProgramFiles(x86) 环境变量，
# 导致 NuGet 还原报 "Value cannot be null. (Parameter 'path1')"。在此补回。
if ([string]::IsNullOrEmpty([Environment]::GetEnvironmentVariable('ProgramFiles(x86)', 'Process'))) {
    if (-not [string]::IsNullOrEmpty($env:ProgramFiles)) {
        $pf86 = $env:ProgramFiles -replace 'Program Files$', 'Program Files (x86)'
    } else {
        $pf86 = 'C:\Program Files (x86)'
    }
    [Environment]::SetEnvironmentVariable('ProgramFiles(x86)', $pf86, 'Process')
}

Write-Host "dotnet:      $dotnetPath"
Write-Host "ManagedDir:  $ManagedDir"
Write-Host "Config:      $Configuration"
Write-Host ""

$project = Join-Path $repoRoot "AIBridge.csproj"
$managedArg = "-p:ManagedDir=$ManagedDir"
$configArg = "-c"
& $dotnetPath build $configArg $Configuration $managedArg "-nr:false" $project
exit $LASTEXITCODE
