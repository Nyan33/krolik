param([switch]$InstallDependencies)

$ErrorActionPreference = 'Stop'
$pythonPath = Join-Path $PSScriptRoot '.venv\Scripts\python.exe'
if (-not (Test-Path -LiteralPath $pythonPath)) {
    $pythonPath = Join-Path (Split-Path -Parent $PSScriptRoot) '.venv\Scripts\python.exe'
}
if (-not (Test-Path -LiteralPath $pythonPath)) {
    throw 'Python environment not found. Create .venv in the server folder and install requirements.txt.'
}

if ($InstallDependencies) {
    & $pythonPath -m pip install -r (Join-Path $PSScriptRoot 'requirements.txt')
    if ($LASTEXITCODE -ne 0) { throw 'Dependency installation failed. Server was not started.' }
}

$configPath = Join-Path $PSScriptRoot '.env.local'
if (-not (Test-Path -LiteralPath $configPath) -and -not $env:KROLIK_SQL_CONNECTION_STRING) {
    & (Join-Path $PSScriptRoot 'Configure-Database.ps1')
}

Write-Output 'Starting KROLIK API at http://127.0.0.1:8000/docs'
& $pythonPath -m uvicorn main:app --app-dir $PSScriptRoot --host 127.0.0.1 --port 8000
