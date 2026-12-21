#!/bin/sh
# Обновляет схему API из репозитория TDLib. Схема и номер слоя берутся из одного коммита.
# Использование: tools/update-schema.sh [коммит]
set -eu
cd "$(dirname "$0")/.."
commit=${1:-$(git ls-remote https://github.com/tdlib/td HEAD | cut -f1)}
base="https://raw.githubusercontent.com/tdlib/td/$commit"
tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT

curl -fsS -o "$tmp/api.tl" "$base/td/generate/scheme/telegram_api.tl"
curl -fsS -o "$tmp/version.h" "$base/td/telegram/Version.h"
curl -fsS -o "$tmp/license" "$base/LICENSE_1_0.txt"
layer=$(sed -n 's/.*MTPROTO_LAYER = \([0-9]*\);.*/\1/p' "$tmp/version.h")
[ -n "$layer" ] || { echo "Не найден номер слоя" >&2; exit 1; }

mv "$tmp/api.tl" schema/telegram_api.tl
mv "$tmp/license" schema/LICENSE_1_0.txt
printf 'repository=https://github.com/tdlib/td\ncommit=%s\nlayer=%s\n' "$commit" "$layer" > schema/source.txt
echo "Слой $layer. Теперь запустите tools/generate.sh"
