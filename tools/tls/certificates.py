"""Создаёт тестовые сертификаты: годные и негодные. Нужны пакет cryptography и программа openssl.
Запуск: python tools/tls/certificates.py <папка>
"""
import datetime
import pathlib
import subprocess
import sys

from cryptography import x509
from cryptography.hazmat.primitives import hashes, serialization
from cryptography.hazmat.primitives.asymmetric import ec, rsa
from cryptography.x509.oid import NameOID

target = pathlib.Path(sys.argv[1])
target.mkdir(parents=True, exist_ok=True)
now = datetime.datetime.now(datetime.timezone.utc)
day = datetime.timedelta(days=1)


def create(name, host, issuer=None, is_ec=False, start=-1, end=100, is_ca=False, rsa_size=2048):
    key = ec.generate_private_key(ec.SECP256R1()) if is_ec else rsa.generate_private_key(65537, rsa_size)
    subject = x509.Name([x509.NameAttribute(NameOID.COMMON_NAME, host)])
    issuer_name, issuer_key = (issuer[0].subject, issuer[1]) if issuer else (subject, key)
    builder = (x509.CertificateBuilder().subject_name(subject).issuer_name(issuer_name).public_key(key.public_key())
               .serial_number(x509.random_serial_number()).not_valid_before(now + start * day).not_valid_after(now + end * day)
               .add_extension(x509.BasicConstraints(ca=is_ca, path_length=None), critical=True))
    if not is_ca:
        builder = builder.add_extension(x509.SubjectAlternativeName([x509.DNSName(host)]), critical=False)
    certificate = builder.sign(issuer_key, hashes.SHA256())
    (target / f"{name}.pem").write_bytes(certificate.public_bytes(serialization.Encoding.PEM))
    (target / f"{name}.key").write_bytes(key.private_bytes(serialization.Encoding.PEM, serialization.PrivateFormat.PKCS8, serialization.NoEncryption()))
    return certificate, key


root = create("root", "Golub test root", is_ca=True)
stranger = create("stranger", "Unknown root", is_ca=True)
create("rsa", "test.local", root)
create("ec", "test.local", root, is_ec=True)
create("wrong-host", "other.local", root)
create("expired", "test.local", root, start=-30, end=-1)
create("not-yet-valid", "test.local", root, start=10, end=100)
create("untrusted-root", "test.local", stranger)
create("self-signed", "test.local")
create("weak-key", "test.local", root, rsa_size=1024)

# Подписывать SHA-1 библиотека cryptography отказывается, а программа openssl ещё соглашается.
key = rsa.generate_private_key(65537, 2048)
request = x509.CertificateSigningRequestBuilder().subject_name(x509.Name([x509.NameAttribute(NameOID.COMMON_NAME, "test.local")])).sign(key, hashes.SHA256())
(target / "sha1.csr").write_bytes(request.public_bytes(serialization.Encoding.PEM))
(target / "sha1.key").write_bytes(key.private_bytes(serialization.Encoding.PEM, serialization.PrivateFormat.PKCS8, serialization.NoEncryption()))
(target / "sha1.ext").write_text("subjectAltName=DNS:test.local\n")
subprocess.run(["openssl", "x509", "-req", "-sha1", "-days", "100", "-in", "sha1.csr", "-CA", "root.pem", "-CAkey", "root.key", "-set_serial", "1", "-extfile", "sha1.ext",
                "-out", "sha1.pem"], cwd=target, check=True, stderr=subprocess.DEVNULL)
