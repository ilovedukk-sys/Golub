# Golub.Media

[По-русски](#по-русски) · [In English](#in-english)

## По-русски

Библиотека раскодирует WebP и Ogg Opus в приложениях для Windows Phone 8.1 (WinRT/XAML): сама система этих форматов не знает.
Написана на C#, одна сборка годится для ARM и x86. Выделена из клиента Telegram «[Голубь](../../README.md)», но от него не зависит.

```csharp
try
{
    Photo.Source = await WebPBitmap.DecodeAsync(webp, new WebPOptions { DecodePixelWidth = 480 }, token);
    PcmSound voice = await OggOpusDecoder.DecodeAsync(ogg, null, token); // voice.Samples: 48 кГц, 16 бит
}
catch (MediaFormatException e)
{
    Debug.WriteLine(e.Error + ": " + e.Message); // WrongFormat, Unsupported, Corrupt или TooLarge
}
```

`webp` и `ogg` — файлы целиком, `byte[]`. `WebPBitmap` вызывайте из главного потока: раскодирование всё равно идёт в фоновом.

| Класс | Что делает |
|---|---|
| `WebPBitmap` | WebP → `WriteableBitmap` |
| `WebPDecoder` | WebP → байты BGRA. Работает и без телефона |
| `OggOpusDecoder` | Ogg Opus → PCM, запись целиком |
| `OggOpusReader` | Ogg Opus → PCM по частям, с перемоткой: для длинных записей и для `MediaStreamSource` |

**Пределы.** Рассчитаны на телефоны с 512 МБ, где приложению положено 185 МБ. Что больше предела, отклоняется с ошибкой `TooLarge`
до того, как займёт память.

| | По умолчанию | Сколько нужно памяти | Как изменить |
|---|---|---|---|
| Картинка | 4 Мп (2048×2048) | готовая 16 МБ, во время работы до 41 МБ | `WebPOptions.MaxPixels` |
| Запись целиком | 5 минут | стерео 55 МБ, моно вдвое меньше | `OggOpusOptions.MaxDuration`, `Mono` |

Память измерена на компьютере, на телефоне числа могут отличаться.

**Повреждённые файлы** дают ошибку `Corrupt`. Если лучше показать то, что уцелело, включите `AcceptDamaged`.

**Чего нет.** От движущейся картинки берётся первый кадр. Звук — только моно и стерео. Создавать файлы библиотека не умеет.

**Установка.** На nuget.org пакета пока нет. Возьмите `Golub.Media.*.nupkg` из GitHub Actions («Golub.Media» → последний запуск →
`golub-media-nuget`) и укажите папку с ним как источник пакетов в Visual Studio 2015.

**Сборка.** Тесты: `dotnet test --project tests/Golub.Media.Tests`. Пакет: `powershell -File tools/phone/pack-media.ps1`, нужны
[инструменты Windows Phone 8.1](../../README.md#приложение-для-телефона).

**Лицензия** — [MIT](LICENSE). Кодек Opus — [Concentus](https://github.com/lostromb/concentus) 1.1.7 под лицензией BSD, текст в
[THIRD-PARTY.txt](THIRD-PARTY.txt): приложите его к своему приложению.

## In English

The library decodes WebP and Ogg Opus in Windows Phone 8.1 (WinRT/XAML) apps, because the system itself supports neither.
It is written in C#, and one build works for both ARM and x86. It comes from [Golub](../../README.md), a Telegram client, but does not depend on it.

```csharp
try
{
    Photo.Source = await WebPBitmap.DecodeAsync(webp, new WebPOptions { DecodePixelWidth = 480 }, token);
    PcmSound voice = await OggOpusDecoder.DecodeAsync(ogg, null, token); // voice.Samples: 48 kHz, 16 bit
}
catch (MediaFormatException e)
{
    Debug.WriteLine(e.Error + ": " + e.Message); // WrongFormat, Unsupported, Corrupt or TooLarge
}
```

`webp` and `ogg` are whole files as `byte[]`. Call `WebPBitmap` on the UI thread; the decoding itself runs in the background.

| Class | What it does |
|---|---|
| `WebPBitmap` | WebP → `WriteableBitmap` |
| `WebPDecoder` | WebP → BGRA bytes. Works without a phone too |
| `OggOpusDecoder` | Ogg Opus → PCM, the whole recording |
| `OggOpusReader` | Ogg Opus → PCM piece by piece, with seeking: for long recordings and for `MediaStreamSource` |

**Limits.** They are meant for 512 MB phones, where an app may use 185 MB. Anything larger is refused with `TooLarge` before it takes memory.

| | Default | Memory needed | How to change |
|---|---|---|---|
| Picture | 4 MP (2048×2048) | 16 MB when ready, up to 41 MB while decoding | `WebPOptions.MaxPixels` |
| Whole recording | 5 minutes | 55 MB for stereo, half of that for mono | `OggOpusOptions.MaxDuration`, `Mono` |

Memory was measured on a PC; the numbers on a phone may differ.

**Damaged files** cause the `Corrupt` error. To get whatever survived instead, set `AcceptDamaged`.

**Not supported.** Only the first frame of an animation is decoded. Sound can be mono or stereo only. The library does not create files.

**Installation.** The package is not on nuget.org yet. Take `Golub.Media.*.nupkg` from GitHub Actions ("Golub.Media" → the latest run →
`golub-media-nuget`) and add its folder as a package source in Visual Studio 2015.

**Building.** Tests: `dotnet test --project tests/Golub.Media.Tests`. Package: `powershell -File tools/phone/pack-media.ps1`; it needs the
Windows Phone 8.1 tools, which `tools/phone/install.ps1` installs.

**License:** [MIT](LICENSE). The Opus codec is [Concentus](https://github.com/lostromb/concentus) 1.1.7 under a BSD license; its text is in
[THIRD-PARTY.txt](THIRD-PARTY.txt), and you should ship it with your app.
