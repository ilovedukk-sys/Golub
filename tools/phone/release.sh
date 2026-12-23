#!/bin/bash
# Создаёт черновик релиза для версии из манифеста или кладёт в уже созданный черновик новую сборку.
# Опубликованный релиз не трогает. Запускается в GitHub Actions: tools/phone/release.sh Golub.appx
set -euo pipefail
version=$(grep -oP '<Identity [^>]*Version="\K\d+\.\d+' src/Golub.App/Package.appxmanifest)
tag="v$version"
file="$(dirname "$1")/Golub-$version.appx"
mv "$1" "$file"

state=$(gh release list --limit 100 --json tagName,isDraft --jq ".[] | select(.tagName == \"$tag\") | .isDraft")
case "$state" in
false)
    echo "Версия $version уже опубликована. Чтобы выпустить следующую, поменяйте номер"
    ;;
true)
    gh release upload "$tag" "$file" --clobber
    gh release edit "$tag" --draft --target "$GITHUB_SHA"
    echo "::notice title=Релиз::В черновике $version новая сборка"
    ;;
*)
    notes=$(awk -v title="## $version" '$0 == title { found = 1; next } /^## / { found = 0 } found' CHANGELOG.md)
    [ -n "$notes" ] || { echo "::error::В CHANGELOG.md нет раздела $version"; exit 1; }
    gh release create "$tag" "$file" --draft --target "$GITHUB_SHA" --title "Голубь $version" --notes "$notes"
    echo "::notice title=Релиз::Черновик $version готов"
    ;;
esac
