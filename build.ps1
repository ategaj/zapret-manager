param(
    [string]$Configuration = "Release",
    [string]$Output = (Join-Path $PSScriptRoot "dist")
)

# Собирает Zapret Manager в один самодостаточный exe: dist\ZapretManager.exe
# Требуется .NET SDK 8.0 или новее и Windows x64.

$ErrorActionPreference = "Stop"
$project = Join-Path $PSScriptRoot "src\ZapretManager"

Push-Location $project
try {
    Write-Host "==> Сборка ($Configuration)..."
    dotnet build -c $Configuration -t:Rebuild -v minimal
    if ($LASTEXITCODE -ne 0) { throw "Ошибка сборки (код $LASTEXITCODE)" }

    if (Test-Path -LiteralPath $Output) { Remove-Item -LiteralPath $Output -Recurse -Force }

    Write-Host "==> Публикация одиночного exe в $Output ..."
    dotnet publish -c $Configuration --no-build -o $Output -v minimal
    if ($LASTEXITCODE -ne 0) { throw "Ошибка публикации (код $LASTEXITCODE)" }
}
finally {
    Pop-Location
}

$exe = Join-Path $Output "ZapretManager.exe"
if (-not (Test-Path -LiteralPath $exe)) { throw "Готовый файл не найден: $exe" }
Get-ChildItem -LiteralPath $Output | Select-Object Name, Length, LastWriteTime | Format-Table -AutoSize
