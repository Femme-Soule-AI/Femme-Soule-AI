#Requires -Version 5.1
<#
.SYNOPSIS
    Собирает нативный рантайм Whisper для x64 с базовым набором SSE2 (без AVX, AVX2, FMA, F16C и SSE4.2).

.DESCRIPTION
    Штатный пакет Whisper.net.Runtime требует AVX/AVX2/FMA/F16C, а Whisper.net.Runtime.NoAvx
    всё равно компилируется MSVC с /arch:SSE4.2. На старых процессорах Windows 8 (Core 2,
    Phenom II и т. п.) оба варианта падают с исключением в ggml-cpu-whisper.dll.

    Скрипт клонирует whisper.net 1.7.4 вместе с whisper.cpp 1.7.3, заменяет для MSVC
    /arch:SSE4.2 на /arch:SSE2, убирает определение GGML_SSE42 и собирает четыре DLL:
    whisper.dll, ggml-whisper.dll, ggml-base-whisper.dll, ggml-cpu-whisper.dll.
    Эти DLL кладутся в src\Companion.App\native\whisper-win-x64-sse2 и попадают в сборку
    в каталог runtimes\noavx\win-x64.

    Нужны git, CMake и MSVC (Visual Studio 2019/2022 с C++). Удобнее всего запускать в
    GitHub Actions (.github\workflows\build-whisper-runtime.yml).

.PARAMETER OutputDir
    Куда положить готовые DLL. По умолчанию src\Companion.App\native\whisper-win-x64-sse2.

.PARAMETER WorkDir
    Временный каталог для исходников и сборки. По умолчанию %TEMP%\femme-whisper-sse2.
#>
[CmdletBinding()]
param(
    [string]$OutputDir,
    [string]$WorkDir
)

$ErrorActionPreference = "Stop"
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$WhisperNetTag = "1.7.4"
$WhisperNetCommit = "a3ec2f8fa8f19a5fd905dec2368aa16940dd35fd"
$WhisperCppCommit = "3de9deead5759eb038966990e3cb5d83984ae467"

function Write-Step([string]$Text) {
    Write-Host ""
    Write-Host "== $Text ==" -ForegroundColor Cyan
}

try {
    $repo = Split-Path -Parent $PSScriptRoot
    if ([string]::IsNullOrWhiteSpace($OutputDir)) {
        $OutputDir = Join-Path $repo "src\Companion.App\native\whisper-win-x64-sse2"
    }
    if ([string]::IsNullOrWhiteSpace($WorkDir)) {
        $WorkDir = Join-Path ([System.IO.Path]::GetTempPath()) "femme-whisper-sse2"
    }

    $gitCmd = Get-Command git -ErrorAction SilentlyContinue
    if (-not $gitCmd) { throw "Не найден git." }
    $cmakeCmd = Get-Command cmake -ErrorAction SilentlyContinue
    if (-not $cmakeCmd) { throw "Не найден cmake. Установите CMake или запустите сборку в GitHub Actions." }

    if (Test-Path -LiteralPath $WorkDir) {
        Remove-Item -LiteralPath $WorkDir -Recurse -Force
    }
    New-Item -ItemType Directory -Force -Path $WorkDir | Out-Null

    $src = Join-Path $WorkDir "whisper.net"
    $build = Join-Path $WorkDir "build"

    Write-Step "Исходники whisper.net $WhisperNetTag"
    & $gitCmd.Source clone --depth 1 --branch $WhisperNetTag https://github.com/sandrohanea/whisper.net.git $src
    if ($LASTEXITCODE -ne 0) { throw "git clone завершился с кодом $LASTEXITCODE." }
    & $gitCmd.Source -C $src submodule update --init --recursive --depth 1
    if ($LASTEXITCODE -ne 0) { throw "git submodule update завершился с кодом $LASTEXITCODE." }

    $head = (& $gitCmd.Source -C $src rev-parse HEAD).Trim()
    if ($head -ne $WhisperNetCommit) {
        throw "Неожиданный коммит whisper.net: $head (ожидался $WhisperNetCommit)."
    }
    $cppDir = Join-Path $src "whisper.cpp"
    $cppHead = (& $gitCmd.Source -C $cppDir rev-parse HEAD).Trim()
    if ($cppHead -ne $WhisperCppCommit) {
        throw "Неожиданный коммит whisper.cpp: $cppHead (ожидался $WhisperCppCommit)."
    }

    Write-Step "Патч флагов CPU: SSE2 вместо SSE4.2"
    $cmakeFile = Join-Path $cppDir "ggml\src\ggml-cpu\CMakeLists.txt"
    $text = [System.IO.File]::ReadAllText($cmakeFile)
    $archPattern = 'list\(APPEND ARCH_FLAGS /arch:SSE4\.2\)'
    $definePattern = 'list\(APPEND ARCH_DEFINITIONS GGML_SSE42\)'
    if (-not [regex]::IsMatch($text, $archPattern) -or -not [regex]::IsMatch($text, $definePattern)) {
        throw "В $cmakeFile не найдены ожидаемые флаги MSVC SSE4.2."
    }
    $text = [regex]::Replace($text, $archPattern, 'list(APPEND ARCH_FLAGS /arch:SSE2)')
    $text = [regex]::Replace($text, $definePattern, '# GGML_SSE42 намеренно отключён: базовая сборка SSE2 для всех x64-процессоров')
    [System.IO.File]::WriteAllText($cmakeFile, $text, (New-Object System.Text.UTF8Encoding($false)))

    Write-Step "Конфигурация CMake (x64, Release)"
    & $cmakeCmd.Source -S $src -B $build -A x64 `
        -DGGML_NATIVE=OFF -DGGML_AVX=OFF -DGGML_AVX2=OFF -DGGML_FMA=OFF -DGGML_F16C=OFF `
        -DWHISPER_BUILD_TESTS=OFF -DWHISPER_BUILD_EXAMPLES=OFF -DWHISPER_BUILD_SERVER=OFF
    if ($LASTEXITCODE -ne 0) { throw "cmake configure завершился с кодом $LASTEXITCODE." }

    Write-Step "Сборка"
    & $cmakeCmd.Source --build $build --config Release --parallel
    if ($LASTEXITCODE -ne 0) { throw "cmake build завершился с кодом $LASTEXITCODE." }

    $bin = Join-Path $build "bin\Release"
    $names = @("whisper.dll", "ggml-whisper.dll", "ggml-base-whisper.dll", "ggml-cpu-whisper.dll")
    New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null
    foreach ($name in $names) {
        $from = Join-Path $bin $name
        if (-not (Test-Path -LiteralPath $from -PathType Leaf)) {
            throw "После сборки не найден $from"
        }
        Copy-Item -LiteralPath $from -Destination (Join-Path $OutputDir $name) -Force
    }

    $built = Join-Path $bin "ggml-cpu-whisper.dll"
    $bytes = [System.IO.File]::ReadAllBytes($built)
    # Проверяем, что в ggml-cpu-whisper.dll действительно нет обязательных SSE4.2 инструкций:
    # ищем байты pcmpgtq (66 0F 38 37) и crc32 (F2 0F 38 F0/F1). Это эвристика, но она ловит
    # явные признаки сборки с /arch:SSE4.2.
    $sse42 = $false
    for ($i = 0; $i -le $bytes.Length - 4; $i++) {
        if (($bytes[$i] -eq 0x66 -and $bytes[$i + 1] -eq 0x0F -and $bytes[$i + 2] -eq 0x38 -and $bytes[$i + 3] -eq 0x37) -or
            ($bytes[$i] -eq 0xF2 -and $bytes[$i + 1] -eq 0x0F -and $bytes[$i + 2] -eq 0x38 -and ($bytes[$i + 3] -eq 0xF0 -or $bytes[$i + 3] -eq 0xF1))) {
            $sse42 = $true
            break
        }
    }
    if ($sse42) {
        throw "В ggml-cpu-whisper.dll найдены инструкции SSE4.2 - сборка не соответствует SSE2-профилю."
    }

    Write-Step "Готово"
    foreach ($name in $names) {
        $file = Join-Path $OutputDir $name
        $hash = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant()
        Write-Host ("  {0,-24} {1,8} б  {2}" -f $name, (Get-Item -LiteralPath $file).Length, $hash)
    }
    Write-Host "Каталог: $OutputDir"
    exit 0
}
catch {
    Write-Host ""
    Write-Host "Ошибка сборки рантайма: $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
