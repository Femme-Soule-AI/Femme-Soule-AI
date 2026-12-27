# Модель распознавания речи

В этой папке должна лежать модель Whisper `ggml-small-q5_1.bin` (~181 МБ). Она не хранится
в репозитории, потому что превышает ограничение GitHub на размер одного файла (100 МБ).

Скачать и проверить:

```powershell
powershell -ExecutionPolicy Bypass -File scripts\download-whisper-model.ps1
```

Скрипт кладёт файл сюда и сверяет SHA-256:

- размер: `190085487` байт
- SHA-256: `AE85E4A935D7A567BD102FE55AFC16BB595BDB618E11B2FC7591BC08120411BB`
- источник: <https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-small-q5_1.bin>

Можно скачать вручную и положить файл с тем же именем сюда, либо указать другой путь в поле
`SpeechModel` в `settings.json`.
