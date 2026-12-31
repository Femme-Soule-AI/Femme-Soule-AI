# Уведомления о правах и сторонних компонентах

## Игровые ассеты

Проект - неофициальный фанатский компаньон по игре **Drunken Goddess Reflux / PUKEY GODDESS
SHOT TRICK**. Права на персонажа, кадры анимации и фразы озвучки принадлежат разработчикам и
правообладателям игры.

- `src/Companion.App/assets/character/` - кадры персонажа, подготовленные из материалов игры.
- `src/Companion.App/assets/barks/` - отобранные фразы озвучки и тексты реплик из игры.

Эти файлы включены для личного некоммерческого использования фанатского проекта и **не
распространяются** под лицензией MIT, указанной в `LICENSE`. Если вы правообладатель и хотите
удалить материалы - откройте issue или свяжитесь с автором репозитория.

Если вы не хотите распространять игровые ассеты, удалите папки `assets/character` и
`assets/barks` перед публикацией: приложение запустится с заглушкой и без озвучки.

## Модель распознавания речи

- `ggml-small-q5_1.bin` - модель Whisper (OpenAI Whisper, лицензия MIT) в формате ggml от
  проекта [whisper.cpp](https://github.com/ggerganov/whisper.cpp). Скачивается скриптом
  `scripts/download-whisper-model.ps1` с Hugging Face (`ggerganov/whisper.cpp`) и в репозитории
  не хранится.

## Нативный рантайм Whisper для старых процессоров

- `src/Companion.App/native/whisper-win-x64-sse2/` - четыре DLL из `whisper.cpp` 1.7.3 (MIT),
  собранные с `/arch:SSE2` без AVX/AVX2/FMA/F16C и SSE4.2 для `net462` и как запасной рантайм
  для `net8`. Подробности и контрольные суммы - в `README.md` рядом с DLL; скрипт сборки -
  `scripts/build-whisper-runtime.ps1`.

## Пакеты .NET

Проект использует NuGet-пакеты, распространяемые по своим лицензиям:

- `Microsoft.Data.Sqlite` - MIT
- `NAudio`, `NAudio.Vorbis` - MIT
- `Whisper.net`, `Whisper.net.Runtime` - MIT
- `System.Drawing.Common` (утилита `SpriteTool`) - MIT

## Погода

Погода запрашивается у публичного сервиса [wttr.in](https://wttr.in) без ключа API. Сервис
сторонний и может быть недоступен; без него погода просто не учитывается.
