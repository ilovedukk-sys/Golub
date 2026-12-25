"""Собирает ядро Golub.Tls отдельной библиотекой для проверок на компьютере. Нужен gcc или clang; исходники Mbed TLS скачаются сами.
Запуск: python3 tools/tls/build_core.py. Готовый файл: out/tls/libgolub_tls.so

С ключом --probe собирает вместо неё программу out/tls/probe: в ней включены проверки памяти (AddressSanitizer и
UndefinedBehaviorSanitizer), а запускает её tools/tls/check.py.
"""
import concurrent.futures
import os
import pathlib
import subprocess
import sys

root = pathlib.Path(__file__).resolve().parents[2]
out = root / "out" / "tls"
is_probe = "--probe" in sys.argv
subprocess.run([sys.executable, root / "tools/tls/fetch.py", out], check=True)
mbed = next(out.glob("mbedtls-*/"))
crypto = mbed / "tf-psa-crypto"
native = root / "src/Golub.Tls/Native"

folders = [native, mbed / "include", mbed / "library"] + [crypto / name for name in (
    "include", "core", "dispatch", "platform", "utilities", "extras", "drivers/builtin/include", "drivers/builtin/src",
    "drivers/everest/include", "drivers/p256-m")]
sources = [file for folder in (native, mbed / "library", crypto / "core", crypto / "platform", crypto / "utilities", crypto / "extras",
                               crypto / "drivers/builtin/src") for file in sorted(folder.glob("*.c"))]
flags = ["-std=c99", "-D_GNU_SOURCE", "-Wall", "-Wextra", "-Werror", "-O2", "-g", "-fPIC", "-DGOLUB_TLS_PC",
         "-DMBEDTLS_CONFIG_FILE=<mbedtls_config.h>", "-DTF_PSA_CRYPTO_CONFIG_FILE=<crypto_config.h>", *(f"-I{folder}" for folder in folders)]
if is_probe:
    flags += ["-DGOLUB_TLS_SELF_TEST", "-fsanitize=address,undefined", "-fno-sanitize-recover=all"]
    sources.append(root / "tools/tls/probe.c")
objects = out / ("objects-probe" if is_probe else "objects")
objects.mkdir(parents=True, exist_ok=True)
compiler = os.environ.get("CC", "gcc")


def compile_file(file):
    target = objects / (file.stem + ".o")
    result = subprocess.run([compiler, *flags, "-c", file, "-o", target], capture_output=True, text=True)
    if result.returncode:
        sys.exit(result.stderr)
    return target


with concurrent.futures.ThreadPoolExecutor(os.cpu_count()) as pool:
    built = list(pool.map(compile_file, sources))
result = out / ("probe" if is_probe else "libgolub_tls.so")
options = ["-fsanitize=address,undefined"] if is_probe else ["-shared", "-Wl,-z,defs"]
subprocess.run([compiler, *options, *built, "-lpthread", "-o", result], check=True)
print(result)
