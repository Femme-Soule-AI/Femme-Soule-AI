# Утилиты

Здесь лежат вспомогательные инструменты для подготовки ассетов. Для работы самого приложения
они не нужны.

## SpriteTool

Нарезает кадры персонажа из GIF-превью, убирает белый фон заливкой от краёв, приводит клипы
к одному холсту и пишет `manifest.json`.

```powershell
dotnet build tools\SpriteTool\SpriteTool.csproj -c Release
.\tools\SpriteTool\bin\Release\net8.0-windows\SpriteTool.exe info path\to\clip.gif
.\tools\SpriteTool\bin\Release\net8.0-windows\SpriteTool.exe build path\to\gif-dir src\Companion.App\assets\character --height 520 --only Standby,Bow,Cheers
```

Роли приложения (`idle`, `talk`, `listen`, `click`, `drag`, `dance_b02`, `walk` и т. д.)
описаны в `src\Companion.App\assets\character\manifest.json`; формат минимального манифеста -
в `manifest.example.json`.

## SpeechProbe

Проверяет распознавание речи Whisper на готовом WAV-файле, без микрофона и без запуска
приложения:

```powershell
dotnet build tools\SpeechProbe\SpeechProbe.csproj -c Release
.\tools\SpeechProbe\bin\Release\net8.0\SpeechProbe.exe src\Companion.App\assets\speech\ggml-small-q5_1.bin test.wav ru
```

Модель предварительно скачивается скриптом `scripts\download-whisper-model.ps1`.
