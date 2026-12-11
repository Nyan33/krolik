param(
    [string]$Server,
    [string]$Database,
    [ValidateSet('ODBC Driver 17 for SQL Server', 'ODBC Driver 18 for SQL Server')]
    [string]$Driver = 'ODBC Driver 17 for SQL Server',
    [switch]$IntegratedSecurity,
    [string]$SqlUser
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Data
if ([string]::IsNullOrWhiteSpace($Server)) { $Server = Read-Host 'SQL Server (имя или адрес,порт)' }
if ([string]::IsNullOrWhiteSpace($Database)) { $Database = Read-Host 'Название существующей базы данных' }
if ([string]::IsNullOrWhiteSpace($Server) -or [string]::IsNullOrWhiteSpace($Database)) {
    throw 'Адрес сервера и название базы обязательны. Настройки не изменены.'
}

$builder = [System.Data.Odbc.OdbcConnectionStringBuilder]::new()
$builder['Driver'] = $Driver
$builder['Server'] = $Server.Trim()
$builder['Database'] = $Database.Trim()
$builder['Encrypt'] = 'Yes'
# The educational server can use a self-signed certificate.
$builder['TrustServerCertificate'] = 'Yes'
if ($IntegratedSecurity) {
    $builder['Trusted_Connection'] = 'Yes'
} else {
    if ([string]::IsNullOrWhiteSpace($SqlUser)) { $SqlUser = Read-Host 'Пользователь SQL Server' }
    if ([string]::IsNullOrWhiteSpace($SqlUser)) { throw 'Пользователь не указан. Настройки не изменены.' }
    $securePassword = Read-Host 'Пароль SQL Server (ввод скрыт)' -AsSecureString
    $credential = [System.Management.Automation.PSCredential]::new($SqlUser.Trim(), $securePassword)
    $builder['UID'] = $credential.UserName
    $builder['PWD'] = $credential.GetNetworkCredential().Password
}
if ($builder.ConnectionString -match '[\r\n]') { throw 'Переносы строк в параметрах подключения недопустимы.' }

$configPath = Join-Path $PSScriptRoot '.env.local'
$contents = '# Local database settings. Do not share or commit this file.' + [Environment]::NewLine +
    'KROLIK_SQL_CONNECTION_STRING=' + $builder.ConnectionString + [Environment]::NewLine
[IO.File]::WriteAllText($configPath, $contents, [Text.UTF8Encoding]::new($false))
Write-Output 'Настройки сохранены в server/.env.local. Пароль не выводится и не включается в Git.'
if ($env:KROLIK_SQL_CONNECTION_STRING) {
    Write-Output 'В текущем терминале задана KROLIK_SQL_CONNECTION_STRING: она имеет приоритет над сохранённым файлом.'
}
Write-Output 'Проверьте подключение: .\.venv\Scripts\python.exe check_db.py'
