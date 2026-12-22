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

Вход такой же, как в [ilvtg](https://github.com/ilovedukk-sys/ilvtg): номер телефона, код, облачный пароль.

### Готовая программа для Windows

Её собирает GitHub Actions. Один раз добавьте в секреты репозитория (Settings → Secrets and variables →
Actions) `TELEGRAM_API_ID` и `TELEGRAM_API_HASH` с [my.telegram.org](https://my.telegram.org/apps).
Затем: Actions → «Консольный клиент» → последний запуск → файл `golub-console-windows`. Он хранится 90 дней.

Ключи из секретов вшиваются в программу, и достать их может любой, кто её скачает. К аккаунту они доступа
не дают, но за злоупотребления с этим ключом Telegram может его ограничить.

### Из исходного кода

```bash
dotnet run --project src/Golub.Console
```

Если задать переменные окружения `TELEGRAM_API_ID` и `TELEGRAM_API_HASH`, они так же вошьются при сборке.
Без них клиент спросит ключи при первом запуске.

### Команды

Без команды клиент входит в аккаунт, показывает чаты и ждёт команд в том же окне. Команду можно
передать и сразу, например `Golub.Console chats`. Связь с серверами без аккаунта проверяет `check`,
вход по QR-коду — `login --qr`.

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
