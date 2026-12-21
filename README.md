# Голубь

Неофициальный клиент Telegram для Windows Phone 8.1. План и текущее состояние — в [PLAN.md](PLAN.md).
«Голубь» не связан с Telegram и использует открытый [Telegram API](https://core.telegram.org/api).

## Что уже есть

| Каталог | Содержимое |
|---|---|
| `src/Golub.TL` | Чтение и запись данных Telegram. `Runtime` написан вручную, `Generated` создаётся из схемы |
| `src/Golub.MTProto` | Протокол MTProto 2.0: шифрование, создание ключа, соединение, доставка запросов |
| `src/Golub.TLGen` | Генератор: схема → классы C# 6 и таблица пропуска |
| `src/Golub.Console` | Проверка связи с настоящими серверами |
| `schema` | Схема API из TDLib, служебная схема MTProto, список нужных методов и типов |
| `tests/Golub.Tests` | Тесты и имитация сервера Telegram |

## Сборка и тесты

Нужен .NET SDK 10.

```bash
dotnet test --solution Golub.sln
```

## Проверка на настоящих серверах

Команда соединяется с каждым дата-центром, создаёт ключ и отправляет один зашифрованный запрос.
Аккаунт и `api_id` не нужны.

```bash
dotnet run --project src/Golub.Console -- check --test
```

Без `--test` проверяются рабочие серверы.

## Как вызвать метод API

```csharp
var client = new MtpClient(new ClientOptions { ApiId = …, Sockets = …, Crypto = …, Store = …, … });
var config = await client.CallAsync(new HelpGetConfig());
```

`MtpClient` сам соединяется, переподключается, переходит в нужный дата-центр и пережидает короткий
`FLOOD_WAIT`. Без сети запрос ждёт её появления. Платформа даёт только сокет, SHA, случайные числа
и хранилище ключей; пример для компьютера — `src/Golub.Console/Platform.cs`.

## Как добавить метод или тип

1. Впишите его в `schema/api.select`. Если не хватает связанного типа, генератор назовёт его.
2. Запустите генератор:

```bash
tools/generate.sh
```

## Как перейти на новый слой API

```bash
tools/update-schema.sh && tools/generate.sh
```

Затем запустите тесты. Эталоны `Fixtures/telethon.jsonl` обновляет `tools/telethon-fixtures.py`,
а `Fixtures/telethon-crypto.jsonl` — `tools/telethon-crypto.py`.

## Как устроены неподдерживаемые объекты

В формате TL нет длин: один незнакомый объект сделал бы нечитаемым весь ответ сервера. Поэтому
для типов из `api.select` создаются классы, а остальные описаны в компактной таблице
`Api.skip.bin`. Такой объект приходит как `…Opaque` или `TLOpaque`: у него есть идентификатор
и исходные байты, так что его можно показать заглушкой и без потерь сохранить в кэш.

## Лицензии

`schema/telegram_api.tl` взята из [TDLib](https://github.com/tdlib/td), `schema/mtproto.tl` основана
на её файле. Обе — под Boost Software License 1.0, текст в `schema/LICENSE_1_0.txt`.
