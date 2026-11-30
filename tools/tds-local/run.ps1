param(
    [string]$Config,
    [string]$Baseline,
    [string]$Work,
    [string]$Output,
    [string]$Dependencies
)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
if (!$Config) { $Config = Join-Path $repo 'HRM.Api/appsettings.Development.json' }
if (!$Work) { $Work = Join-Path $repo 'artifacts/tds-local' }
if (!$Output) { $Output = Join-Path $Work 'TDS-MSDS-local.xlsx' }
if (!$PSBoundParameters.ContainsKey('Baseline')) {
    $previous = Join-Path $repo 'artifacts/tds-recovery/baseline.xlsx'
    if (Test-Path -LiteralPath $previous) { $Baseline = $previous }
}
if (!$Dependencies) {
    $packages = Get-AppxPackage -Name 'OpenAI.CodexPrimaryRuntime*' -ErrorAction SilentlyContinue |
        Sort-Object Version -Descending
    foreach ($pkg in $packages) {
        $candidate = Join-Path $pkg.InstallLocation 'dependencies'
        if (Test-Path -LiteralPath (Join-Path $candidate 'node/node_modules/@oai/artifact-tool')) {
            $Dependencies = $candidate
            break
        }
    }
}
if (!$Dependencies) { throw 'Pass -Dependencies with the Codex desktop dependencies directory.' }
$python = Join-Path $Dependencies 'python/python.exe'
$node = Join-Path $Dependencies 'node/bin/node.exe'
$oldNodePath = $env:NODE_PATH
try {
    $env:NODE_PATH = Join-Path $Dependencies 'node/node_modules'
    $options = @('--config', $Config, '--work', $Work)
    if ($Baseline) { $options += @('--baseline', $Baseline) }
    & $python (Join-Path $PSScriptRoot 'extract.py') @options
    if ($LASTEXITCODE -ne 0) { throw 'Extraction failed.' }
    & $node (Join-Path $PSScriptRoot 'workbook.mjs') (Join-Path $Work 'sheets.json') $Output
    if ($LASTEXITCODE -ne 0) { throw 'Workbook export failed.' }
    Write-Output $Output
} finally {
    $env:NODE_PATH = $oldNodePath
}
