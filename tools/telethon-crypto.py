"""Шифрует сообщения кодом Telethon: эталон для MessageCipher.

    pip install telethon==1.46.0
    python tools/telethon-crypto.py > tests/Golub.Tests/Fixtures/telethon-crypto.jsonl
"""
import json
import random
import struct
from hashlib import sha256

from telethon.crypto import AES
from telethon.network.mtprotostate import MTProtoState

rnd = random.Random(236)

for i, size in enumerate([4, 12, 16, 20, 100, 1000, 1024, 5000]):
    for from_client in (True, False):
        key = rnd.randbytes(256)
        salt, session, msg_id = (rnd.randrange(-2 ** 63, 2 ** 63) for _ in range(3))
        body = rnd.randbytes(size)
        # Клиент дополняет до наименьшей длины, сервер вправе прислать до 1024 байт.
        padding = rnd.randbytes(-(32 + size + 12) % 16 + 12 + (0 if from_client else rnd.randrange(60) * 16))
        plain = struct.pack('<qqqii', salt, session, msg_id, i, size) + body + padding
        x = 0 if from_client else 8
        msg_key = sha256(key[88 + x:120 + x] + plain).digest()[8:24]
        aes_key, aes_iv = MTProtoState._calc_key(key, msg_key, from_client)
        print(json.dumps({
            'client': from_client, 'key': key.hex(), 'salt': salt, 'session': session, 'msg_id': msg_id,
            'seq_no': i, 'body': body.hex(), 'padding': padding.hex(),
            'packet': (msg_key + AES.encrypt_ige(plain, aes_key, aes_iv)).hex(),
        }))
