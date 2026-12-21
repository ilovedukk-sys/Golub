#!/bin/sh
# Создаёт src/Golub.TL/Generated из schema/. С ключом --check только проверяет, что файлы свежие.
set -eu
cd "$(dirname "$0")/.."
exec dotnet run --project src/Golub.TLGen -- . "$@"
