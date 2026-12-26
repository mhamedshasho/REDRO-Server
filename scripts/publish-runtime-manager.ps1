[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [string]$OutputPath = (Join-Path $PSScriptRoot '..\artifacts\runtime-manager')
)

$ErrorActionPreference = 'Stop'
$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$project = Join-Path $repositoryRoot 'src\Redro.Server.RuntimeManager\Redro.Server.RuntimeManager.csproj'
$output = [System.IO.Path]::GetFullPath($OutputPath)

if (-not (Test-Path $project -PathType Leaf)) {
    throw "Runtime Manager project was not found: $project"
}

if (Test-Path $output) {
    Remove-Item $output -Recurse -Force
}

New-Item -ItemType Directory -Path $output -Force | Out-Null

dotnet publish $project `
    --configuration $Configuration `
    --runtime win-x64 `
    --self-contained true `
    --output $output `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugType=None `
    -p:DebugSymbols=false

$exe = Join-Path $output 'Redro.Server.RuntimeManager.exe'
if (-not (Test-Path $exe -PathType Leaf)) {
    throw "The expected Runtime Manager executable was not produced: $exe"
}

Write-Host "Published: $exe"
Get-Item $exe | Select-Object FullName, Length, LastWriteTime
