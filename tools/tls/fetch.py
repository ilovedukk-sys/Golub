"""Скачивает исходники Mbed TLS и проверяет, что это именно тот выпуск. Запуск: python tools/tls/fetch.py <папка>
Чтобы перейти на новый выпуск, поменяйте номер и контрольную сумму.
"""
import hashlib
import io
import pathlib
import sys
import tarfile
import urllib.request

VERSION = "4.1.2"
SHA256 = "392215e5e4846df04e2f4c4516079303bd73edde837d8f3e68fb4d4d7ddf0126"

target = pathlib.Path(sys.argv[1])
if (target / f"mbedtls-{VERSION}").exists():
    sys.exit(0)
url = f"https://github.com/Mbed-TLS/mbedtls/releases/download/mbedtls-{VERSION}/mbedtls-{VERSION}.tar.bz2"
data = urllib.request.urlopen(url, timeout=120).read()
if hashlib.sha256(data).hexdigest() != SHA256:
    sys.exit("The checksum is wrong: this is another file")
target.mkdir(parents=True, exist_ok=True)
with tarfile.open(fileobj=io.BytesIO(data)) as archive:
    archive.extractall(target, filter="data")
print(target / f"mbedtls-{VERSION}")
