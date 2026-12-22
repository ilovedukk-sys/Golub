# Голубь

Неофициальный клиент Telegram для Windows Phone 8.1. План и текущее состояние — в [PLAN.md](PLAN.md).
«Голубь» не связан с Telegram и использует открытый [Telegram API](https://core.telegram.org/api).

## Что уже есть

| Каталог | Содержимое |
|---|---|
| `src/Golub.TL` | Чтение и запись данных Telegram. `Runtime` написан вручную, `Generated` создаётся из схемы |
| `src/Golub.MTProto` | Протокол MTProto 2.0: шифрование, создание ключа, соединение, доставка запросов |
| `src/Golub.Client` | Вход, список чатов, история, отправка, обновления, кэш на диске |
| `src/Golub.TLGen` | Генератор: схема → классы C# 6 и таблица пропуска |
| `src/Golub.Console` | Консольный клиент: проверка ядра на настоящих серверах |
| `schema` | Схема API из TDLib, служебная схема MTProto, список нужных методов и типов |
| `tests/Golub.Tests` | Тесты, имитация сервера Telegram и аккаунта на нём |

## Сборка и тесты

Нужен .NET SDK 10.

```bash
dotnet test --solution Golub.sln
```

Среди тестов есть случайные: сообщения теряются, связь рвётся, приложение закрывается посреди записи,
а в конце клиент должен увидеть то же, что хранит сервер. После правок в обновлениях и счётчиках
прогоните их с другими начальными числами:

```bash
for i in 100 200 300 400 500; do GOLUB_CHAOS=$i dotnet run --project tests/Golub.Tests -- -method "*Any_mix*" || break; done
```

## Консольный клиент

Сначала проверьте связь. Команда соединяется с каждым дата-центром, создаёт ключ и отправляет один
зашифрованный запрос. Аккаунт и `api_id` не нужны.

```bash
dotnet run --project src/Golub.Console -- check
```

Затем войдите. При первом запуске клиент спросит `api_id` и `api_hash`: их выдаёт
[my.telegram.org](https://my.telegram.org) в разделе API development tools.

```bash
dotnet run --project src/Golub.Console -- login --qr
```

Без `--qr` вход идёт по номеру телефона. Остальные команды:

| Команда | Что делает |
|---|---|
| `chats [сколько]` | Список чатов |
| `read <чат> [сколько]` | Последние сообщения. Прочитанными не отмечает |
| `send <чат> <текст>` | Отправляет сообщение |
| `live [чат]` | Показывает новое. С чатом — отмечает его прочитанным и позволяет писать в него |
| `logout` | Выходит и стирает данные аккаунта |

Чат — номер из списка, `@имя` или начало названия.

Данные лежат вне репозитория: `~/.local/share/Golub` в Linux, `~/Library/Application Support/Golub`
в macOS, `%LOCALAPPDATA%\Golub` в Windows. **Файл `keys` даёт полный доступ к аккаунту и на
компьютере не зашифрован** — никому его не передавайте. Команда `logout` делает его бесполезным.

С ключом `--test` команды работают с тестовыми серверами. Аккаунты там отдельные. Регистрировать
новые аккаунты «Голубь» не умеет.

## Как пользоваться ядром

```csharp
var client = await TelegramClient.OpenAsync(new TelegramOptions { Connection = …, ApiHash = …, Cache = …, Secrets = … });
client.Events.MessageAdded += (chat, message) => …;
if (!client.IsLoggedIn)
    await client.Login.SendCodeAsync("+7…"); // возвращает следующий шаг: код, пароль, готово
foreach (var chat in client.GetChats()) …
client.SendMessage(chat.Id, "Привет!");
```

- Методы, которые возвращают данные сразу, читают кэш. Без сети видно то, что загружено раньше.
- Отправленное и прочитанное без связи хранится на диске и уходит, когда она появится.
- События приходят из фонового потока по одному, в порядке изменений.
- Метод, которого нет в `TelegramClient`, вызывается напрямую: `client.CallAsync(new HelpGetConfig())`.

Платформа даёт только сокет, SHA, PBKDF2, случайные числа и две папки. Пример для компьютера —
`src/Golub.Console/Platform.cs`.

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
`telethon-crypto.jsonl` — `tools/telethon-crypto.py`, `telethon-srp.jsonl` — `tools/telethon-srp.py`,
`python-qr.txt` — `tools/python-qr.py`.

## Как устроены неподдерживаемые объекты

В формате TL нет длин: один незнакомый объект сделал бы нечитаемым весь ответ сервера. Поэтому
для типов из `api.select` создаются классы, а остальные описаны в компактной таблице
`Api.skip.bin`. Такой объект приходит как `…Opaque` или `TLOpaque`: у него есть идентификатор
и исходные байты, так что его можно показать заглушкой и без потерь сохранить в кэш.

## Лицензии

`schema/telegram_api.tl` взята из [TDLib](https://github.com/tdlib/td), `schema/mtproto.tl` основана
на её файле. Обе — под Boost Software License 1.0, текст в `schema/LICENSE_1_0.txt`.
