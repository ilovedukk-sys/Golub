"""Доказывает знание облачного пароля кодом Telethon: эталон для PasswordProof.

    pip install telethon==1.46.0
    python tools/telethon-srp.py > tests/Golub.Tests/Fixtures/telethon-srp.jsonl
"""
import json
import os
import random

from telethon.password import compute_check, compute_hash
from telethon.tl import types

rnd = random.Random(236)

# Простое число, которое серверы используют сейчас.
P = int(
    'c71caeb9c6b1c9048e6c522f70f13f73980d40238e3e21c14934d037563d930f48198a0aa7c14058229493d22530f4db'
    'fa336f6e0ac925139543aed44cce7c3720fd51f69458705ac68cd4fe6b6b13abdc9746512969328454f18faf8c595f64'
    '2477fe96bb2a941d5bcd1d4ac8cc49880708fa9b378e3c4f3a9060bee67cf9a4a4a695811051907e162753b56b0f6b41'
    '0dba74d8a84b2a14b3144e0ef1284754fd17ed950d5965b4b9dd46582db1178d169c6bc465b0d6ff9ca3928fef5b9ae4'
    'e418fc15e83ebea0f87fa9ff5eed70050ded2849f47bf959d956850ce929851f0d8115f635b105ee2e4e15d04b2454bf'
    '6f4fadf034b10403119cd8e3b92fcc5b', 16)

for i, password in enumerate(['123', 'correct horse battery staple', 'пароль с пробелом и эмодзи 🕊', 'x' * 200]):
    algo = types.PasswordKdfAlgoSHA256SHA256PBKDF2HMACSHA512iter100000SHA256ModPow(
        salt1=rnd.randbytes(8 + 32 * (i % 2)), salt2=rnd.randbytes(16), g=3, p=P.to_bytes(256, 'big'))
    a = rnd.randbytes(256)
    # B произвольно: клиент не может отличить его от честного. Без ведущего нуля и с ним.
    b = (rnd.getrandbits(2030 if i == 1 else 2046)).to_bytes(256, 'big').lstrip(b'\0')
    os.urandom = lambda size, a=a: a
    request = types.account.Password(new_algo=algo, new_secure_algo=None, secure_random=b'', current_algo=algo,
                                     srp_B=b, srp_id=1000 + i, has_password=True)
    check = compute_check(request, password)
    print(json.dumps({'password': password, 'salt1': algo.salt1.hex(), 'salt2': algo.salt2.hex(), 'b': b.hex(),
                      'a': a.hex(), 'hash': compute_hash(algo, password).hex(), 'A': check.A.hex(), 'M1': check.M1.hex()}))
