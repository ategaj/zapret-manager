param(
    [Parameter(Mandatory = $true)][string]$EngineDir,
    [string]$OutFile = (Join-Path $PSScriptRoot "..\src\ZapretManager\Resources\engine.zip")
)

# Упаковывает папку комплекта zapret (winws2.exe, service.bat, стратегии *.bat, lists, lua, bin)
# в Resources\engine.zip, который встраивается в ZapretManager.exe.
# Служебные файлы (результаты тестов, *.backup) в архив не попадают.

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem

$EngineDir = (Resolve-Path -LiteralPath $EngineDir).Path.TrimEnd('\')
if (-not (Test-Path -LiteralPath (Join-Path $EngineDir "bin\winws2.exe"))) {
    throw "В папке $EngineDir не найден bin\winws2.exe — укажите папку комплекта zapret-discord-youtube."
}
if (-not (Test-Path -LiteralPath (Split-Path $OutFile -Parent))) {
    New-Item -ItemType Directory -Force -Path (Split-Path $OutFile -Parent) | Out-Null
}
if (Test-Path -LiteralPath $OutFile) { Remove-Item -LiteralPath $OutFile -Force }

$zip = [System.IO.Compression.ZipFile]::Open($OutFile, [System.IO.Compression.ZipArchiveMode]::Create)
$count = 0
try {
    $prefix = $EngineDir + '\'
    Get-ChildItem -LiteralPath $EngineDir -Recurse -File | Sort-Object FullName | ForEach-Object {
        $rel = $_.FullName.Substring($prefix.Length)
        if ($rel -like 'utils\test results\*') { return }
        if ($rel -like '*.backup') { return }
        $entryName = $rel.Replace('\', '/')
        [void][System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
            $zip, $_.FullName, $entryName, [System.IO.Compression.CompressionLevel]::Optimal)
        $count++
    }
}
finally {
    $zip.Dispose()
}

"Готово: $OutFile ($count файлов, $((Get-Item -LiteralPath $OutFile).Length) байт)"
