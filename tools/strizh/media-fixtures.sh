#!/bin/bash
# Создаёт эталоны для тестов разбора MP4: маленькие видео и звук, нарезанные на куски, как у YouTube, и список кадров от ffprobe.
# Запуск: tools/strizh/media-fixtures.sh. Нужен ffmpeg с libx264.
set -euo pipefail
out=$(cd "$(dirname "$0")/../../tests/Strizh.Tests/Fixtures" && pwd)
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
cd "$work"

# Опорный кадр раз в секунду, между ними B-кадры: их порядок в файле не совпадает с порядком показа.
ffmpeg -v error -f lavfi -i testsrc=size=128x72:rate=30:duration=5 -f lavfi -i "sine=frequency=440:sample_rate=44100:duration=5" \
    -map 0:v -map 1:a -c:v libx264 -profile:v main -pix_fmt yuv420p -crf 38 -g 30 -keyint_min 30 -sc_threshold 0 -bf 2 -b_strategy 0 -c:a aac -b:a 48k -ac 2 \
    -f dash -single_file 1 -global_sidx 1 -seg_duration 1 -frag_type duration -frag_duration 1 out.mpd
for name in video audio; do
    index=$([ $name = video ] && echo 0 || echo 1)
    mv "out-stream$index.mp4" "$out/$name.mp4"
    ffprobe -v error -show_entries packet=pts_time,duration_time,size,pos,flags -of csv=p=0 "$out/$name.mp4" > "$out/$name.csv"
done
ls -l "$out"
