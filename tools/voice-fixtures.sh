#!/bin/sh
# Создаёт tests/Golub.Tests/Fixtures/voice-*.ogg: по секунде звука 300, 800 и 1500 Гц, записанные libopus по-разному.
# Нужен ffmpeg с libopus.
set -eu
cd "$(dirname "$0")/../tests/Golub.Tests/Fixtures"
make() {
    name=$1
    shift
    ffmpeg -v error -y -bitexact -f lavfi -i "sine=300:d=1:r=48000" -f lavfi -i "sine=800:d=1:r=48000" -f lavfi -i "sine=1500:d=1:r=48000" \
        -filter_complex "[0][1][2]concat=n=3:v=0:a=1,volume=4[a]" -map "[a]" -c:a libopus "$@" "voice-$name.ogg"
}
make usual -b:a 24k -application voip
make long-packets -b:a 16k -application voip -frame_duration 60
make short-packets -b:a 64k -application lowdelay -frame_duration 2.5
make stereo -b:a 32k -ac 2 -application audio
