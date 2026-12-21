#!/usr/bin/env python3
"""Создаёт tests/Golub.Tests/Fixtures/telethon.jsonl: объекты, записанные Telethon.

Telethon — независимая реализация TL, поэтому ошибка, общая для нашего генератора
и наших же тестов, здесь проявится. Берутся только конструкторы, идентификаторы которых
есть в нашей схеме: идентификатор — это CRC32 определения, значит, совпадают и поля.
Исключение — флаги «true»: в CRC32 они не входят и могут отличаться.

Запуск: pip install telethon && tools/telethon-fixtures.py
"""
import inspect
import json
import pathlib
import random
import re
import typing

from telethon.tl import alltlobjects

ROOT = pathlib.Path(__file__).resolve().parent.parent
MAX_DEPTH = 4
PRIMITIVES = {"int", "long", "double", "string", "bytes", "true", "Bool"}
RENAMED = {"self": "is_self", "from": "from_"}  # имена, занятые в Python
rng = random.Random(1)


class Field(typing.NamedTuple):
    name: str
    optional: bool
    vector: bool
    type: str


class Definition(typing.NamedTuple):
    name: str
    fields: list
    result: str
    is_method: bool


class Impossible(Exception):
    pass


def read_schema():
    definitions = {}
    is_method = False
    for line in (ROOT / "schema/telegram_api.tl").read_text(encoding="utf-8").splitlines():
        if line.startswith("---"):
            is_method = line == "---functions---"
        match = re.match(r"([\w.]+)#([0-9a-f]+)(.*) = ([\w.<>]+);$", line)
        if match:
            fields = [Field(f[1], bool(f[2]), bool(f[3]), f[4]) for f in
                      re.finditer(r" (\w+):(\w+\.\d+\?)?([Vv]ector<)?([\w.!#]+)", match[3]) if f[4] != "#"]
            definitions[int(match[2], 16)] = Definition(match[1], fields, match[4], is_method)
    return definitions


def read_selection(schema):
    methods, types, names = set(), set(), set()
    section = current = None
    for line in (ROOT / "schema/api.select").read_text(encoding="utf-8").splitlines():
        line = line.split("#")[0].rstrip()
        if line.startswith("["):
            section = line
        elif section == "[methods]":
            methods.update(line.split())
        elif line:
            if not line[0].isspace():
                current, _, line = line.partition(":")
            for name in line.split():
                types.add(current) if name == "*" else names.add(name)
    return {id for id, d in schema.items()
            if (d.name in methods if d.is_method else d.name in names or d.result in types)}


def read_received():
    """Типы, которые присылает сервер: их конструкторы могут быть любыми, а не только выбранными."""
    received, queue = set(), [d.result for i, d in SCHEMA.items() if i in SELECTION and d.is_method]
    while queue:
        type = re.sub(r"^[Vv]ector<(.*)>$", r"\1", queue.pop())
        if type not in received:
            received.add(type)
            queue += [f.type for i, d in SCHEMA.items() if i in SELECTION and not d.is_method and d.result == type
                      for f in d.fields]
    return received


SCHEMA = read_schema()
SELECTION = read_selection(SCHEMA)
RECEIVED = read_received()
SELECTED_TYPES = {SCHEMA[id].result for id in SELECTION if not SCHEMA[id].is_method}
CLASSES = {id: cls for id, cls in alltlobjects.tlobjects.items() if id in SCHEMA}
BY_TYPE = {}
for id in CLASSES:
    type = SCHEMA[id].result
    if not SCHEMA[id].is_method and (id in SELECTION or type in RECEIVED or type not in SELECTED_TYPES):
        BY_TYPE.setdefault(type, []).append(id)


def value(type, depth):
    if type in ("int", "long"):
        return rng.randint(1, 2**31 - 1 if type == "int" else 2**63 - 1)
    if type == "Bool":
        return rng.random() < 0.5
    if type == "true":
        return True
    if type == "double":
        return rng.randint(1, 10**6) / 16
    if type == "string":
        return "".join(rng.choice("abc яё€😀\n") for _ in range(rng.choice([1, 2, 3, 4, 5, 17])))
    if type == "bytes":
        return rng.randbytes(rng.choice([1, 2, 3, 4, 253, 254, 255]))
    if type not in BY_TYPE or depth <= 0:
        raise Impossible
    return build(rng.choice(BY_TYPE[type]), depth - 1)


def build(id, depth, chance=None):
    chance = rng.choice([0, 0.3, 1]) if chance is None else chance
    parameters = inspect.signature(CLASSES[id]).parameters  # без self
    arguments = {}
    definition = SCHEMA[id]
    is_sent_only = id in SELECTION and (definition.is_method or definition.result not in RECEIVED)
    for field in definition.fields:
        name = RENAMED.get(field.name, field.name)
        if name not in parameters and field.type == "true":
            continue  # флаг появился в более новом слое
        # Необязательные поля невыбранных типов клиент не отправляет, в классах их нет.
        is_omitted = is_sent_only and field.type not in SELECTED_TYPES | PRIMITIVES
        if field.optional and (is_omitted or rng.random() >= chance):
            if parameters[name].default is inspect.Parameter.empty:
                arguments[name] = None
            continue
        try:
            arguments[name] = [value(field.type, depth) for _ in range(rng.randint(1, 2))] \
                if field.vector else value(field.type, depth)
        except Impossible:
            if not field.optional:
                raise
    result = CLASSES[id](**arguments)
    result._bytes()  # AssertionError, если заполнена лишь часть полей с общим флагом
    return result


def sample(id, chance):
    for attempt in range(200):
        try:
            return build(id, MAX_DEPTH, chance if attempt < 50 else None)
        except (Impossible, AssertionError):
            continue
    return None


def plain(item):
    if isinstance(item, dict):
        original = {v: k for k, v in RENAMED.items()}
        # Вместо отсутствующего вектора Telethon показывает []. Пустых векторов скрипт не создаёт.
        return {original.get(k, k): plain(v) for k, v in item.items() if k != "_" and v is not None and v != []}
    if isinstance(item, (list, tuple)):
        return [plain(v) for v in item]
    if isinstance(item, bytes):
        return "hex:" + item.hex()
    return item


def main():
    lines, failed = [], []
    for id in sorted(SELECTION & CLASSES.keys(), key=lambda i: SCHEMA[i].name):
        definition = SCHEMA[id]
        if any(f.type == "!X" for f in definition.fields):
            continue
        for chance in [1, None] if definition.fields else [1]:
            item = sample(id, chance)
            if item is None:
                failed.append(definition.name)
                break
            lines.append(json.dumps({"name": definition.name, "hex": item._bytes().hex(),
                                     "value": plain(item.to_dict())}, ensure_ascii=False))
    target = ROOT / "tests/Golub.Tests/Fixtures/telethon.jsonl"
    target.write_text("\n".join(lines) + "\n", encoding="utf-8")
    print(f"Слой Telethon {alltlobjects.LAYER}: объектов {len(lines)}, "
          f"определений {len({json.loads(l)['name'] for l in lines})} из {len(SELECTION)}")
    print("Не удалось создать:", failed)
    print("Нет в этом слое:", sorted(SCHEMA[i].name for i in SELECTION - CLASSES.keys()))


main()
