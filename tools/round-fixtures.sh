#!/bin/sh
# Создаёт tests/Golub.Tests/Fixtures/camera-*.mp4: секунда видео, снятого по-разному. Нужен ffmpeg с libx264.
set -eu
cd "$(dirname "$0")/../tests/Golub.Tests/Fixtures"
make() {
    name=$1
    size=$2
    shift 2
    ffmpeg -v error -y -bitexact -f lavfi -i "testsrc2=s=$size:r=15:d=1" -f lavfi -i "sine=440:d=1:r=44100" -c:v libx264 -crf 40 -g 5 -pix_fmt yuv420p -c:a aac -b:a 16k "$@" "camera-$name.mp4"
}
make usual 640x480 -profile:v baseline
make headers-first 640x480 -profile:v high -movflags +faststart
make portrait 480x640 -profile:v main
make repeated-headers 640x480 -profile:v baseline -x264-params repeat-headers=1
make padded 960x540 -profile:v high
make interlaced 640x480 -profile:v main -flags +ildct+ilme
make square 320x320 -profile:v baseline
