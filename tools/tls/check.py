"""Соединяется программой probe с локальными серверами OpenSSL: с годными обязана соединиться, негодные — отвергнуть.
Запуск: python tools/tls/check.py <probe> <папка с сертификатами> [openssl]
"""
import pathlib
import socket
import subprocess
import sys
import time

probe, certificates = sys.argv[1], pathlib.Path(sys.argv[2])
openssl = sys.argv[3] if len(sys.argv) > 3 else "openssl"

# Сертификат, настройки сервера и что должно быть в ответе: успех или причина отказа.
CASES = [
    ("rsa", ["-tls1_3"], True, "TLSv1.3"),
    ("ec", ["-tls1_3"], True, "TLSv1.3"),
    ("rsa", ["-tls1_3", "-ciphersuites", "TLS_CHACHA20_POLY1305_SHA256"], True, "CHACHA20"),
    ("rsa", ["-tls1_3", "-groups", "P-384"], True, "TLSv1.3"),
    ("rsa", ["-tls1_2", "-cipher", "ECDHE-RSA-AES128-GCM-SHA256"], True, "TLSv1.2 TLS-ECDHE-RSA-WITH-AES-128-GCM"),
    ("ec", ["-tls1_2", "-cipher", "ECDHE-ECDSA-AES256-GCM-SHA384"], True, "TLSv1.2 TLS-ECDHE-ECDSA-WITH-AES-256-GCM"),
    ("rsa", ["-tls1_2", "-cipher", "ECDHE-RSA-CHACHA20-POLY1305"], True, "CHACHA20"),
    ("rsa", ["-tls1_2", "-cipher", "ECDHE-RSA-AES128-SHA256"], False, "handshake"),  # CBC мы не поддерживаем
    ("expired", [], False, "expired "),
    ("not-yet-valid", [], False, "not yet valid "),
    ("wrong-host", [], False, "wrong host "),
    ("untrusted-root", [], False, "untrusted "),
    ("self-signed", [], False, "untrusted "),
    # Такие сертификаты сервер соглашается показать, только если снизить его собственные требования.
    ("sha1", ["-cipher", "DEFAULT:@SECLEVEL=0"], False, "bad certificate "),
    ("weak-key", ["-cipher", "DEFAULT:@SECLEVEL=0"], False, "bad certificate "),
    ("sha1", ["-tls1_2", "-cipher", "DEFAULT:@SECLEVEL=0"], False, "bad certificate "),
    ("weak-key", ["-tls1_2", "-cipher", "DEFAULT:@SECLEVEL=0"], False, "bad certificate "),
]


def free_port():
    with socket.socket() as s:
        s.bind(("127.0.0.1", 0))
        return s.getsockname()[1]


failed = 0
for name, options, is_good, expected in CASES:
    port = free_port()
    server = subprocess.Popen([openssl, "s_server", "-accept", f"127.0.0.1:{port}", "-cert", certificates / f"{name}.pem", "-key", certificates / f"{name}.key",
                               "-alpn", "http/1.1", "-www", "-quiet", *options], stdout=subprocess.DEVNULL, stderr=subprocess.PIPE)
    try:
        for _ in range(100):
            try:
                socket.create_connection(("127.0.0.1", port), 1).close()
                break
            except OSError:
                if server.poll() is not None:
                    sys.exit("openssl: " + server.stderr.read().decode())
                time.sleep(0.05)
        run = subprocess.run([probe, "connect", "127.0.0.1", str(port), "test.local", certificates / "root.pem"], capture_output=True, text=True, timeout=30)
    finally:
        server.kill()
    answer = " | ".join((run.stdout + run.stderr).split("\n")).strip(" |")
    is_right = (run.returncode == 0) == is_good and expected in answer and (not is_good or "200" in answer)
    failed += not is_right
    print("ok    " if is_right else "FAILED", name, " ".join(options), "->", answer, flush=True)
print(f"{len(CASES) - failed} из {len(CASES)}")
sys.exit(failed != 0)
