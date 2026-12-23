#!/usr/bin/env python3
"""Проверяет Golub.Calls настоящим собеседником: ntgcalls звонит в Telegram через ту же библиотеку WebRTC, что и официальные
приложения. Обе стороны говорят тоном своей частоты и слушают чужой.

Запуск: pip install ntgcalls numpy && dotnet build tools/call-interop -c Release && python3 tools/call-interop/run.py [out|in] [direct|relay] [версия] [секунды]
"""
import asyncio, os, socket, struct, sys, pathlib
import ntgcalls
import numpy as np

role, path, version, seconds = (sys.argv[1:] + ['out', 'direct', '9.0.0', '8'][len(sys.argv) - 1:])[:4]
RATE, STEP = 48000, 480
PEER = 1
key = os.urandom(256)
probe = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
probe.connect(('10.255.255.255', 1))
own_ip = probe.getsockname()[0]


class Reflector(asyncio.DatagramProtocol):
    """Посредник: помнит, у кого какая метка, и пересылает пакет её владельцу."""

    def __init__(self, tag):
        self.tag, self.peers, self.count = tag, {}, 0

    def connection_made(self, transport):
        self.transport = transport

    def datagram_received(self, data, address):
        if data[:12] != self.tag[:12]:
            return
        if data[16:28] == b'\xff' * 12:
            self.peers[data[12:16]] = address
            self.transport.sendto(data, address)
        elif data[12:16] in self.peers:
            self.count += 1
            self.transport.sendto(data, self.peers[data[12:16]])


def share(samples, frequency):
    x = np.asarray(samples, dtype=float)
    if not len(x) or not np.any(x):
        return 0
    t = np.arange(len(x)) / RATE
    return 2 * abs(np.sum(x * np.exp(-2j * np.pi * frequency * t))) ** 2 / len(x) / np.sum(x * x)


async def main():
    loop = asyncio.get_running_loop()
    tag = os.urandom(16)
    transport, reflector = await loop.create_datagram_endpoint(lambda: Reflector(tag), local_addr=(own_ip, 0))
    port = transport.get_extra_info('sockname')[1]
    build = pathlib.Path(__file__).parent / 'bin/Release/net10.0/call-interop'
    relays = [f'1;{own_ip};{port};{tag.hex()}'] if path == 'relay' else []
    ours = await asyncio.create_subprocess_exec(str(build), key.hex(), role, path, own_ip, seconds, *relays, stdin=asyncio.subprocess.PIPE, stdout=asyncio.subprocess.PIPE)

    peer = ntgcalls.NTgCalls()
    heard = []
    peer.on_signaling_data(lambda _, data: loop.call_soon_threadsafe(ours.stdin.write, data.hex().encode() + b'\n'))
    peer.on_connection_change(lambda _, info: print('ntgcalls:', info.state.name, flush=True))
    peer.on_frames(lambda _, mode, device, frames: heard.extend(np.frombuffer(frames[0].data, dtype=np.int16)) if device == ntgcalls.StreamDevice.MICROPHONE or mode == ntgcalls.StreamMode.PLAYBACK else None)
    sound = ntgcalls.AudioDescription(ntgcalls.MediaSource.EXTERNAL, RATE, 1, '', True)
    await peer.create_p2p_call(PEER)
    await peer.set_stream_sources(PEER, ntgcalls.StreamMode.CAPTURE, ntgcalls.MediaDescription(sound, None, None, None))
    await peer.set_stream_sources(PEER, ntgcalls.StreamMode.PLAYBACK, ntgcalls.MediaDescription(sound, None, None, None))
    await peer.skip_exchange(PEER, key, role == 'in')
    servers = [ntgcalls.RTCServer(77, own_ip, '', port, None, None, False, False, False, tag)] if path == 'relay' else []

    async def talk():
        number = 0
        while True:
            t = (np.arange(STEP) + number * STEP) / RATE
            try:
                await peer.send_external_frame(PEER, ntgcalls.StreamDevice.MICROPHONE, (8000 * np.sin(2 * np.pi * 700 * t)).astype(np.int16).tobytes(), ntgcalls.FrameData(0, ntgcalls.VideoRotation.VIDEO_ROTATION_0, 0, 0))
            except Exception as error:
                if number < 3:
                    print('ntgcalls, звук:', error)
            number += 1
            await asyncio.sleep(0.01)

    async def listen():
        waiting = []
        async for line in ours.stdout:
            line = line.decode().strip()
            if line.startswith('S '):
                try:
                    await peer.send_signaling_data(PEER, bytes.fromhex(line[2:]))
                except Exception as error:
                    print('ntgcalls, служебный пакет:', error)
            else:
                print('мы:', line, flush=True)

    listening = asyncio.create_task(listen())
    try:
        await asyncio.wait_for(peer.connect_p2p(PEER, servers, [version], path == 'direct', None), 25)
    except Exception as error:
        print('ntgcalls, соединение:', type(error).__name__, error)
    talking = asyncio.create_task(talk())
    await listening
    talking.cancel()
    last = heard[-2 * RATE:]
    print(f'ntgcalls слышит 440 Гц: {share(last, 440):.2f}, всего {len(heard) / RATE:.1f} с')
    if path == 'relay':
        print('через посредника прошло пакетов:', reflector.count)
    os._exit(0)

asyncio.run(main())
