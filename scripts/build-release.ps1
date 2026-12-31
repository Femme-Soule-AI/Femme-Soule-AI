#Requires -Version 5.1
<#
.SYNOPSIS
    Собирает универсальный установщик Femme Soule AI (FemmeSoule-Setup.exe) для Windows 8 - 11 (x64).

.DESCRIPTION
    Что делает скрипт:
      1. Проверяет или скачивает модель Whisper (scripts\download-whisper-model.ps1).
      2. Публикует самодостаточную сборку .NET 8 (win-x64) для Windows 10 2004+ и Windows 11.
      3. Собирает сборку под .NET Framework 4.6.2 для Windows 8 / 8.1 и старых сборок Windows 10.
      4. Готовит staging: общие ассеты один раз, чистит лишние runtimes, *.pdb и пользовательские файлы.
      5. Компилирует installer\FemmeSoule.iss через Inno Setup 7 (ISCC.exe).
      6. Пишет FemmeSoule-Setup.exe и FemmeSoule-Setup.exe.sha256 в OutputDir.

    Языковые модели в установщик не входят: они скачиваются из окна настроек приложения.

.PARAMETER Version
    Версия релиза, например 1.0.0. Попадает в имя приложения в мастере и в свойства установщика.

.PARAMETER OutputDir
    Куда положить готовый установщик и файл контрольной суммы. По умолчанию <репозиторий>\dist.

.PARAMETER RepoUrl
    Адрес репозитория для ссылок в свойствах установщика, например https://github.com/user/repo.

.PARAMETER Iscc
    Путь к ISCC.exe. Если не указан, скрипт ищет Inno Setup в PATH и стандартных папках.

.PARAMETER Dotnet
    Команда или путь к dotnet. По умолчанию dotnet из PATH.

.PARAMETER Configuration
    Конфигурация сборки приложения. По умолчанию Release.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File scripts\build-release.ps1 -Version 1.0.2
#>
[CmdletBinding()]
param(
    [string]$Version = "1.0.2",
    [string]$OutputDir,
    [string]$RepoUrl = "",
    [string]$Iscc,
    [string]$Dotnet = "dotnet",
    [ValidateSet("Release", "Debug")]
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

function Write-Step([string]$Text) {
    Write-Host ""
    Write-Host "== $Text ==" -ForegroundColor Cyan
}

function Find-Iscc([string]$Explicit) {
    if (-not [string]::IsNullOrWhiteSpace($Explicit)) {
        if (-not (Test-Path -LiteralPath $Explicit -PathType Leaf)) {
            throw "ISCC.exe не найден по пути: $Explicit"
        }
        return (Resolve-Path -LiteralPath $Explicit).Path
    }

    $cmd = Get-Command "ISCC.exe" -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }

    $dirs = New-Object System.Collections.Generic.List[string]
    $localPrograms = Join-Path $env:LOCALAPPDATA "Programs"
    if ($localPrograms) {
        $dirs.Add((Join-Path $localPrograms "Inno Setup 7"))
        $dirs.Add((Join-Path $localPrograms "Inno Setup 6"))
    }
    foreach ($root in @($env:ProgramFiles, ${env:ProgramFiles(x86)})) {
        if ([string]::IsNullOrWhiteSpace($root)) { continue }
        $dirs.Add((Join-Path $root "Inno Setup 7"))
        $dirs.Add((Join-Path $root "Inno Setup 6"))
        if (Test-Path -LiteralPath $root) {
            Get-ChildItem -LiteralPath $root -Directory -ErrorAction SilentlyContinue |
                Where-Object { $_.Name -like "Inno Setup*" } |
                ForEach-Object { $dirs.Add($_.FullName) }
        }
    }

    foreach ($dir in ($dirs | Select-Object -Unique)) {
        $candidate = Join-Path $dir "ISCC.exe"
        if (Test-Path -LiteralPath $candidate -PathType Leaf) {
            return (Resolve-Path -LiteralPath $candidate).Path
        }
    }

    throw "Inno Setup (ISCC.exe) не найден. Установите Inno Setup 7 с https://jrsoftware.org/isdl.php или передайте -Iscc <путь к ISCC.exe>."
}

try {
    $repo = Split-Path -Parent $PSScriptRoot
    Set-Location -LiteralPath $repo
    $project = Join-Path $repo "src\Companion.App\Companion.App.csproj"
    $iss = Join-Path $repo "installer\FemmeSoule.iss"
    $whisperScript = Join-Path $repo "scripts\download-whisper-model.ps1"

    foreach ($required in @($project, $iss, $whisperScript)) {
        if (-not (Test-Path -LiteralPath $required -PathType Leaf)) {
            throw "Не найден обязательный файл: $required"
        }
    }

    $Version = $Version.Trim()
    if ($Version.StartsWith("v") -or $Version.StartsWith("V")) {
        $Version = $Version.Substring(1)
    }
    if ($Version -notmatch '^\d+(\.\d+){1,3}$') {
        throw "Версия должна быть числом вида 1.0.0 (получено: '$Version')."
    }

    $dotnetCmd = Get-Command $Dotnet -ErrorAction SilentlyContinue
    if (-not $dotnetCmd) {
        throw "Не найден dotnet ('$Dotnet'). Установите .NET 8 SDK или передайте -Dotnet <путь к dotnet.exe>."
    }
    $dotnetExe = $dotnetCmd.Source

    $isccExe = Find-Iscc $Iscc

    if ([string]::IsNullOrWhiteSpace($OutputDir)) {
        $OutputDir = Join-Path $repo "dist"
    }
    elseif (-not [System.IO.Path]::IsPathRooted($OutputDir)) {
        $OutputDir = Join-Path $repo $OutputDir
    }
    $OutputDir = [System.IO.Path]::GetFullPath($OutputDir)
    New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null

    $setupPath = Join-Path $OutputDir "FemmeSoule-Setup.exe"
    $shaPath = "$setupPath.sha256"
    $stage = Join-Path $OutputDir "stage"
    $net8Dir = Join-Path $stage "net8"
    $net462Dir = Join-Path $stage "net462"
    $assetsDir = Join-Path $stage "assets"
    $whisperModel = Join-Path $repo "src\Companion.App\assets\speech\ggml-small-q5_1.bin"
    $whisperSha256 = "AE85E4A935D7A567BD102FE55AFC16BB595BDB618E11B2FC7591BC08120411BB"

    Write-Host "Femme Soule AI: сборка установщика $Version"
    Write-Host "  dotnet: $dotnetExe"
    Write-Host "  ISCC:   $isccExe"
    Write-Host "  output: $OutputDir"

    Write-Step "Модель Whisper"
    & $whisperScript
    if ($LASTEXITCODE -ne 0) {
        throw "Скрипт download-whisper-model.ps1 завершился с кодом $LASTEXITCODE."
    }
    if (-not (Test-Path -LiteralPath $whisperModel -PathType Leaf)) {
        throw "Модель Whisper не найдена: $whisperModel"
    }

    Write-Step "Подготовка staging"
    if (Test-Path -LiteralPath $stage) {
        Remove-Item -LiteralPath $stage -Recurse -Force
    }
    foreach ($dir in @($net8Dir, $net462Dir)) {
        New-Item -ItemType Directory -Force -Path $dir | Out-Null
    }
    foreach ($old in @($setupPath, $shaPath)) {
        if (Test-Path -LiteralPath $old) { Remove-Item -LiteralPath $old -Force }
    }

    Write-Step "Сборка net8.0-windows10.0.19041.0 (Windows 10 2004+ и Windows 11, self-contained win-x64)"
    & $dotnetExe publish $project -c $Configuration -f "net8.0-windows10.0.19041.0" -r win-x64 --self-contained true `
        -p:PublishReadyToRun=false -p:DebugType=None -p:DebugSymbols=false -o $net8Dir --nologo -v minimal
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish (net8) завершился с кодом $LASTEXITCODE."
    }

    Write-Step "Сборка net462 (Windows 8 / 8.1 и старые версии Windows 10, .NET Framework 4.6.2)"
    & $dotnetExe build $project -c $Configuration -f "net462" --output $net462Dir `
        -p:DebugType=None -p:DebugSymbols=false --nologo -v minimal
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet build (net462) завершился с кодом $LASTEXITCODE."
    }

    Write-Step "Очистка staging и общие ассеты"
    $net8Assets = Join-Path $net8Dir "assets"
    $net462Assets = Join-Path $net462Dir "assets"
    if (-not (Test-Path -LiteralPath $net8Assets -PathType Container)) {
        throw "В публикации net8 нет папки assets: $net8Assets"
    }
    Move-Item -LiteralPath $net8Assets -Destination $assetsDir
    if (Test-Path -LiteralPath $net462Assets) {
        Remove-Item -LiteralPath $net462Assets -Recurse -Force
    }
    # Резервные копии ассетов не должны попадать в установщик.
    Get-ChildItem -LiteralPath $assetsDir -Recurse -Force -File -Filter "*.bak" -ErrorAction SilentlyContinue |
        Remove-Item -Force

    $cultureDirs = @("cs", "de", "es", "fr", "it", "ja", "ko", "pl", "pt-BR", "tr", "zh-Hans", "zh-Hant")
    $junkNames = @("settings.json", "notes.txt", "memory.db", "memory.db-shm", "memory.db-wal",
        "data", "state.log", "wake.log", "context.log", "music.log")

    foreach ($variant in @($net8Dir, $net462Dir)) {
        Get-ChildItem -LiteralPath $variant -Recurse -File -Filter "*.pdb" -ErrorAction SilentlyContinue |
            Remove-Item -Force
        Get-ChildItem -LiteralPath $variant -Recurse -File -ErrorAction SilentlyContinue |
            Where-Object { $_.Extension -in @(".log", ".db", ".bak", ".tmp") -or $_.Name -like "*.db-*" } |
            Remove-Item -Force
        foreach ($junk in $junkNames) {
            Get-ChildItem -LiteralPath $variant -Recurse -Force -Filter $junk -ErrorAction SilentlyContinue |
                Remove-Item -Recurse -Force
        }
        $runtimesDir = Join-Path $variant "runtimes"
        if (Test-Path -LiteralPath $runtimesDir -PathType Container) {
            # net8: AVX/AVX2-рантайм (win-x64) и запасной SSE2-рантайм (noavx\win-x64);
            # net462: только SSE2-рантайм, иначе на старом процессоре загрузится AVX-сборка.
            $allowedRuntimeDirs = if ($variant -eq $net8Dir) { @("win-x64", "noavx") } else { @("noavx") }
            Get-ChildItem -LiteralPath $runtimesDir -Directory |
                Where-Object { $_.Name -notin $allowedRuntimeDirs } |
                Remove-Item -Recurse -Force
            $noAvxDir = Join-Path $runtimesDir "noavx"
            if (Test-Path -LiteralPath $noAvxDir -PathType Container) {
                Get-ChildItem -LiteralPath $noAvxDir -Directory |
                    Where-Object { $_.Name -ne "win-x64" } |
                    Remove-Item -Recurse -Force
            }
        }
    }

    # В net8 не нужны спутниковые ресурсы чужих языков и отладочный createdump.exe.
    foreach ($culture in $cultureDirs) {
        $cultureDir = Join-Path $net8Dir $culture
        if (Test-Path -LiteralPath $cultureDir) { Remove-Item -LiteralPath $cultureDir -Recurse -Force }
    }
    $createdump = Join-Path $net8Dir "createdump.exe"
    if (Test-Path -LiteralPath $createdump) { Remove-Item -LiteralPath $createdump -Force }

    # Проверка модели Whisper и отсутствие лишних моделей в ассетах.
    $stagedModel = Join-Path $assetsDir "speech\ggml-small-q5_1.bin"
    if (-not (Test-Path -LiteralPath $stagedModel -PathType Leaf)) {
        throw "В staging нет модели Whisper: $stagedModel"
    }
    $modelInfo = Get-Item -LiteralPath $stagedModel
    if ($modelInfo.Length -ne 190085487) {
        throw "Неверный размер модели Whisper: $($modelInfo.Length) (ожидалось 190085487)."
    }
    $modelHash = (Get-FileHash -LiteralPath $stagedModel -Algorithm SHA256).Hash.ToUpperInvariant()
    if ($modelHash -ne $whisperSha256) {
        throw "Неверная контрольная сумма модели Whisper: $modelHash"
    }
    $extraModels = @(Get-ChildItem -LiteralPath $assetsDir -Recurse -File |
        Where-Object { ($_.Extension -in @(".bin", ".gguf")) -and ($_.FullName -ne $stagedModel) })
    if ($extraModels.Count -gt 0) {
        throw "В ассетах найдены лишние файлы моделей: $((($extraModels | ForEach-Object { $_.FullName }) -join ', '))"
    }

    # В установщик не должны попасть пользовательские файлы и отладочные символы.
    $leftovers = @(Get-ChildItem -LiteralPath $stage -Recurse -Force -File |
        Where-Object { $_.Extension -in @(".log", ".pdb", ".db", ".bak", ".tmp") -or $_.Name -like "*.db-*" -or $_.Name -in @("settings.json", "notes.txt") })
    if ($leftovers.Count -gt 0) {
        throw "В staging остались лишние файлы: $((($leftovers | ForEach-Object { $_.FullName }) -join ', '))"
    }

    $requiredFiles = @(
        (Join-Path $net8Dir "FemmeSouleAI.exe"),
        (Join-Path $net8Dir "FemmeSouleAI.dll"),
        (Join-Path $net8Dir "coreclr.dll"),
        (Join-Path $net8Dir "FemmeSouleAI.runtimeconfig.json"),
        (Join-Path $net8Dir "runtimes\win-x64\ggml-cpu-whisper.dll"),
        (Join-Path $net8Dir "runtimes\win-x64\whisper.dll"),
        (Join-Path $net8Dir "runtimes\noavx\win-x64\ggml-cpu-whisper.dll"),
        (Join-Path $net8Dir "runtimes\noavx\win-x64\whisper.dll"),
        (Join-Path $net462Dir "FemmeSouleAI.exe"),
        (Join-Path $net462Dir "FemmeSouleAI.exe.config"),
        (Join-Path $net462Dir "e_sqlite3.dll"),
        (Join-Path $net462Dir "runtimes\noavx\win-x64\ggml-cpu-whisper.dll"),
        (Join-Path $net462Dir "runtimes\noavx\win-x64\whisper.dll"),
        (Join-Path $assetsDir "character\manifest.json"),
        (Join-Path $assetsDir "barks\chatter.json")
    )
    foreach ($file in $requiredFiles) {
        if (-not (Test-Path -LiteralPath $file -PathType Leaf)) {
            throw "В staging не хватает файла: $file"
        }
    }

    # В сборке для Windows 8 / .NET Framework 4.6.2 не должно быть AVX-рантайма Whisper:
    # на старом процессоре его загрузка снова приведёт к падению в ggml-cpu-whisper.dll.
    $net462AvxRuntime = Join-Path $net462Dir "runtimes\win-x64"
    if (Test-Path -LiteralPath $net462AvxRuntime) {
        throw "В сборке net462 найден лишний AVX-рантайм Whisper: $net462AvxRuntime"
    }

    $net8Size = (Get-ChildItem -LiteralPath $net8Dir -Recurse -File | Measure-Object Length -Sum).Sum
    $net462Size = (Get-ChildItem -LiteralPath $net462Dir -Recurse -File | Measure-Object Length -Sum).Sum
    $assetsSize = (Get-ChildItem -LiteralPath $assetsDir -Recurse -File | Measure-Object Length -Sum).Sum
    Write-Host ("  net8:   {0:N1} МБ" -f ($net8Size / 1MB))
    Write-Host ("  net462: {0:N1} МБ" -f ($net462Size / 1MB))
    Write-Host ("  assets: {0:N1} МБ (общие, один раз)" -f ($assetsSize / 1MB))

    Write-Step "Компиляция установщика (Inno Setup)"
    $isccArgs = @(
        "/DAppVersion=$Version",
        "/DStageDir=$stage",
        "/DOutputDir=$OutputDir"
    )
    if (-not [string]::IsNullOrWhiteSpace($RepoUrl)) {
        $isccArgs += "/DRepoUrl=$RepoUrl"
    }
    $isccArgs += $iss
    $isccLog = Join-Path $stage "iscc.log"
    & $isccExe @isccArgs 2>&1 | Tee-Object -FilePath $isccLog | ForEach-Object {
        if ($_ -is [System.Management.Automation.ErrorRecord]) {
            Write-Host $_.Exception.Message
        }
        elseif ($_ -notmatch '^\s+Compressing:') {
            Write-Host $_
        }
    }
    if ($LASTEXITCODE -ne 0) {
        throw "Inno Setup завершился с ошибкой (код $LASTEXITCODE). Подробности: $isccLog"
    }
    if (-not (Test-Path -LiteralPath $setupPath -PathType Leaf)) {
        throw "Установщик не создан: $setupPath"
    }

    $hash = (Get-FileHash -LiteralPath $setupPath -Algorithm SHA256).Hash.ToLowerInvariant()
    [System.IO.File]::WriteAllText($shaPath, "$hash  FemmeSoule-Setup.exe`n", [System.Text.Encoding]::ASCII)

    Remove-Item -LiteralPath $stage -Recurse -Force

    $setupSize = (Get-Item -LiteralPath $setupPath).Length
    Write-Host ""
    Write-Host "Готово: $setupPath" -ForegroundColor Green
    Write-Host ("Размер: {0:N1} МБ" -f ($setupSize / 1MB))
    Write-Host "SHA-256: $hash"
    Write-Host "Контрольная сумма: $shaPath"
    exit 0
}
catch {
    Write-Host ""
    Write-Host "Ошибка сборки: $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
