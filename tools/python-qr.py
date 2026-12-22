"""Создаёт tests/Golub.Tests/Fixtures/python-qr.txt: QR-коды независимой библиотеки qrcode для сверки.

Запуск: pip install qrcode && python3 tools/python-qr.py > tests/Golub.Tests/Fixtures/python-qr.txt
Строка: номер маски, текст, модули по строкам (1 — тёмный) в шестнадцатеричном виде.
"""
import qrcode
from qrcode.util import MODE_8BIT_BYTE, QRData

LINK = "tg://login?token="
ALPHABET = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_"

# Наибольшая длина для каждой версии от 1 до 10 на уровне M.
CAPACITY = [0, 14, 26, 42, 62, 84, 106, 122, 152, 180, 213]
for version in range(1, 11):
    for length in (CAPACITY[version - 1] + 1, CAPACITY[version]):
        text = (LINK + "".join(ALPHABET[(i * 29 + version * 7) % 64] for i in range(length)))[:length]
        for mask in range(8) if length == CAPACITY[version] else (version % 8,):
            code = qrcode.QRCode(error_correction=qrcode.constants.ERROR_CORRECT_M, mask_pattern=mask, border=0)
            code.add_data(QRData(text.encode(), mode=MODE_8BIT_BYTE))
            code.make(fit=True)
            assert code.version == version
            bits = "".join(str(int(bool(m))) for row in code.modules for m in row)
            print(mask, text, "%x" % int("1" + bits, 2))
