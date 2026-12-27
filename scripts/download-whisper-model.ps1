#Requires -Version 5.1
<#
.SYNOPSIS
    Скачивает модель Whisper ggml-small-q5_1.bin для распознавания речи.

.DESCRIPTION
    Модель (~181 МБ) не хранится в репозитории из-за ограничения GitHub на размер файла.
    Скрипт кладёт её в src\Companion.App\assets\speech\ и сверяет размер и SHA-256.
    Если файл уже на месте и цел, повторно ничего не скачивается.

.PARAMETER Destination
    Необязательный путь, куда сохранить файл.
#>
[CmdletBinding()]
param(
    [string]$Destination
)

$ErrorActionPreference = "Stop"

$repo = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($Destination)) {
    $Destination = Join-Path $repo "src\Companion.App\assets\speech\ggml-small-q5_1.bin"
}

$url = "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-small-q5_1.bin"
$expectedSize = 190085487
$expectedSha256 = "AE85E4A935D7A567BD102FE55AFC16BB595BDB618E11B2FC7591BC08120411BB"

function Get-Sha256([string]$Path) {
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToUpperInvariant()
}

if (Test-Path -LiteralPath $Destination) {
    $item = Get-Item -LiteralPath $Destination
    if ($item.Length -eq $expectedSize -and (Get-Sha256 $Destination) -eq $expectedSha256) {
        Write-Host "Модель уже на месте: $Destination"
        exit 0
    }
    Write-Host "Найден неполный или повреждённый файл, скачиваю заново..."
    Remove-Item -LiteralPath $Destination -Force
}

$dir = Split-Path -Parent $Destination
if (-not (Test-Path -LiteralPath $dir)) {
    New-Item -ItemType Directory -Path $dir -Force | Out-Null
}

$part = "$Destination.part"
if (Test-Path -LiteralPath $part) {
    Remove-Item -LiteralPath $part -Force
}

Write-Host "Скачиваю модель Whisper (~181 МБ)..."
$curl = Get-Command curl.exe -ErrorAction SilentlyContinue
if ($curl) {
    & $curl.Source -L --fail --retry 3 --retry-delay 5 -o $part $url
    if ($LASTEXITCODE -ne 0) {
        throw "curl завершился с кодом $LASTEXITCODE"
    }
}
else {
    $oldProgress = $ProgressPreference
    $ProgressPreference = "SilentlyContinue"
    try {
        Invoke-WebRequest -Uri $url -OutFile $part -UseBasicParsing
    }
    finally {
        $ProgressPreference = $oldProgress
    }
}

$size = (Get-Item -LiteralPath $part).Length
if ($size -ne $expectedSize) {
    Remove-Item -LiteralPath $part -Force -ErrorAction SilentlyContinue
    throw "Неверный размер файла: $size (ожидалось $expectedSize)"
}

$hash = Get-Sha256 $part
if ($hash -ne $expectedSha256) {
    Remove-Item -LiteralPath $part -Force -ErrorAction SilentlyContinue
    throw "Неверная контрольная сумма SHA-256: $hash"
}

Move-Item -LiteralPath $part -Destination $Destination -Force
Write-Host "Готово: $Destination"
Write-Host "Теперь можно собирать и запускать приложение."
