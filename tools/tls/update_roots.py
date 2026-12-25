"""Обновляет корневые сертификаты Mozilla: src/Golub.Tls/Roots/mozilla.pem. Запуск: python3 tools/tls/update_roots.py

Файл готовит из исходников Firefox проект curl: https://curl.se/docs/caextract.html. Новый набор сравнивается с прежним, и
скрипт говорит, что добавилось и что исчезло: просмотрите это, прежде чем сохранять в репозиторий.
"""
import base64
import hashlib
import pathlib
import re
import subprocess
import sys
import urllib.request

URL = "https://curl.se/ca/cacert.pem"
target = pathlib.Path(__file__).resolve().parents[2] / "src/Golub.Tls/Roots/mozilla.pem"


def names(text):
    """Отпечаток сертификата -> его название. Над сертификатом стоят название, черта из знаков «=» и строка с отпечатком."""
    found = {}
    pattern = r"^([^\n]+)\n=+\n# Fingerprint \(SHA-256\): ([0-9A-F:]+)\n-----BEGIN CERTIFICATE-----\n([^-]+)-----END CERTIFICATE-----"
    for name, fingerprint, body in re.findall(pattern, text, re.M):
        actual = hashlib.sha256(base64.b64decode(body)).hexdigest()
        if actual != fingerprint.replace(":", "").lower():
            sys.exit(f"Отпечаток не совпал: {name}")
        found[actual] = name
    return found


def download(url):
    # Встроенные в Python средства в Windows не всегда знают свежие корневые сертификаты, а curl есть везде.
    return subprocess.run(["curl", "-fsSL", "--retry", "3", "--proto", "=https", url], check=True, capture_output=True).stdout


data = download(URL)
expected = download(URL + ".sha256").split()[0].decode()
if hashlib.sha256(data).hexdigest() != expected:
    sys.exit("Контрольная сумма не совпала: файл скачался не целиком")
text = data.decode("utf-8")
new = names(text)
if len(new) < 100 or len(new) != text.count("BEGIN CERTIFICATE"):
    sys.exit(f"В файле {len(new)} сертификатов: формат изменился, или это не тот файл")

old = names(target.read_text("utf-8")) if target.exists() else {}
for fingerprint in new.keys() - old.keys():
    print("добавлен:", new[fingerprint], fingerprint)
for fingerprint in old.keys() - new.keys():
    print("исчез:   ", old[fingerprint], fingerprint)
target.parent.mkdir(parents=True, exist_ok=True)
target.write_bytes(data)
print(re.search(r"Certificate data from Mozilla as of: .+", text).group(0))
print(f"Всего {len(new)}, было {len(old)}")
