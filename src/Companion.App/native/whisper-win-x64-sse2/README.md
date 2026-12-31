# Нативный рантайм Whisper для старых x64-процессоров (SSE2)

Здесь лежат четыре DLL из `whisper.cpp` 1.7.3 для x64-сборки под .NET Framework 4.6.2
(Windows 8 / 8.1 и старые версии Windows 10), а также запасной рантайм для `net8`.

## Зачем

Штатный `Whisper.net.Runtime` 1.7.4 требует AVX, AVX2, FMA и F16C. Пакет
`Whisper.net.Runtime.NoAvx` 1.7.4 собирается MSVC с `/arch:SSE4.2`, поэтому на процессорах
без SSE4.2 (Core 2, Phenom II и другие старые x64) он тоже падает с исключением в
`ggml-cpu-whisper.dll`.

Эти DLL собраны с `/arch:SSE2` и без `GGML_SSE42`: в них нет AVX/AVX2/FMA/F16C и SSE4.2,
поэтому распознавание речи работает на любом x64-процессоре, способном запустить Windows 8.

В `net462` используется только этот рантайм (каталог `runtimes\noavx\win-x64`), в `net8` -
штатный AVX2-рантайм (`runtimes\win-x64`), а на процессоре без AVX/AVX2/FMA загружается этот
же SSE2-рантайм (`runtimes\noavx\win-x64`).

## Как собрано

- `whisper.net` 1.7.4, коммит `a3ec2f8fa8f19a5fd905dec2368aa16940dd35fd`
- `whisper.cpp` 1.7.3, коммит `3de9deead5759eb038966990e3cb5d83984ae467`
- CMake: `-A x64 -DGGML_NATIVE=OFF -DGGML_AVX=OFF -DGGML_AVX2=OFF -DGGML_FMA=OFF -DGGML_F16C=OFF -DWHISPER_BUILD_TESTS=OFF -DWHISPER_BUILD_EXAMPLES=OFF -DWHISPER_BUILD_SERVER=OFF`
- в `ggml/src/ggml-cpu/CMakeLists.txt` для MSVC заменены строки
  `list(APPEND ARCH_FLAGS /arch:SSE4.2)` на `/arch:SSE2`, а `list(APPEND ARCH_DEFINITIONS GGML_SSE42)`
  убрана.

Скрипт сборки: `scripts\build-whisper-runtime.ps1`; ручной запуск в GitHub Actions:
`.github\workflows\build-whisper-runtime.yml` (артефакт `whisper-win-x64-sse2`).

## Файлы и SHA-256

| Файл | Размер, байт | SHA-256 |
| --- | ---: | --- |
| `ggml-base-whisper.dll` | 441344 | `315c6b528a485372b3cff3d3ae20129d2261044a0d34afb61dadefd46160d592` |
| `ggml-cpu-whisper.dll` | 326144 | `4f77cd9435ae45123cb3b773676f318aa6f97c9f0ec11a1050c46fa36bdc8552` |
| `ggml-whisper.dll` | 73728 | `769fbff6ec955e033f6984a4725f2550349f72b1ee1ddd1d91bb89c7e99b11dd` |
| `whisper.dll` | 1057792 | `2abff40f45d5af450404fce5b547fc53b328d2d1c451b728f0867573e300c8d9` |

Лицензия `whisper.cpp` и `whisper.net` - MIT.
