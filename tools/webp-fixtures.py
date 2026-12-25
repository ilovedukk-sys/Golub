"""Создаёт tests/Golub.Media.Tests/Fixtures/webp.jsonl: картинки WebP со всеми возможностями формата и хеш точек,
которые получает из них libwebp. Нужны: pip install webp pillow, а также ffmpeg с libvpx.
Запуск: python tools/webp-fixtures.py
"""
import base64
import hashlib
import io
import json
import pathlib
import random
import struct
import subprocess

import webp
from PIL import Image, ImageDraw

TARGET = pathlib.Path(__file__).parent.parent / "tests/Golub.Media.Tests/Fixtures/webp.jsonl"
random.seed(7)


def drawing(width, height, noise=0, colors=None, alpha=False):
    """Рисунок, похожий на стикер: заливки, плавные переходы, линии и, если нужно, шум."""
    image = Image.new("RGBA", (width, height), (0, 0, 0, 0) if alpha else (240, 230, 210, 255))
    pixels = image.load()
    palette = [tuple(random.randrange(256) for _ in range(3)) + ((random.randrange(256),) if alpha else (255,)) for _ in range(colors or 0)]
    for y in range(height):
        for x in range(width):
            if colors:
                pixels[x, y] = palette[(x // 5 + y // 7 * 3 + (x * y // 50)) % colors]
            elif not alpha or (x - width / 2) ** 2 + (y - height / 2) ** 2 < (min(width, height) / 2.2) ** 2:
                shade = [x * 255 // width, y * 255 // height, (x + y) * 255 // (width + height)]
                edge = 255 if not alpha else min(255, 40 + x * 300 // width)
                pixels[x, y] = tuple(max(0, min(255, s + random.randint(-noise, noise))) for s in shade) + (edge,)
    if not colors and min(width, height) > 20:
        draw = ImageDraw.Draw(image)
        draw.ellipse([width * 0.3, height * 0.2, width * 0.7, height * 0.5], fill=(250, 60, 40, 255), outline=(0, 0, 0, 255), width=2)
        draw.line([0, height, width, 0], fill=(20, 20, 200, 255), width=3)
    return image


def encode(image, **options):
    config = webp.WebPConfig.new(quality=options.pop("quality", 75), lossless=options.pop("lossless", False))
    for name, value in options.items():
        setattr(config.ptr, name, value)
    return bytes(webp.WebPPicture.from_pil(image).encode(config).buffer())


def encode_vp8(image, *options):
    """Кадр от другого кодировщика: libvpx делит данные на части и иначе пользуется настройками."""
    source = io.BytesIO()
    image.convert("RGB").save(source, "PNG")
    ivf = subprocess.run(["ffmpeg", "-v", "error", "-i", "-", "-pix_fmt", "yuv420p", "-c:v", "libvpx", *options, "-frames:v", "1", "-f", "ivf", "-"],
                         input=source.getvalue(), capture_output=True, check=True).stdout
    size = struct.unpack("<I", ivf[32:36])[0]
    frame = ivf[44:44 + size]
    chunk = b"VP8 " + struct.pack("<I", size) + frame + b"\0" * (size % 2)
    return b"RIFF" + struct.pack("<I", 4 + len(chunk)) + b"WEBP" + chunk


def cases():
    plain = drawing(97, 61)
    noisy = drawing(120, 90, noise=60)
    clear = drawing(130, 110, alpha=True)
    for size in [(1, 1), (2, 1), (1, 2), (15, 17), (16, 16), (33, 32)]:
        yield f"размер {size[0]}×{size[1]}", encode(drawing(*size, noise=20))
        yield f"без потерь {size[0]}×{size[1]}", encode(drawing(*size, noise=20), lossless=1)
    for quality in [0, 20, 50, 90, 100]:
        yield f"качество {quality}", encode(noisy, quality=quality)
    for method in range(7):
        yield f"способ {method}", encode(noisy, quality=40, method=method)
    for sharpness in [0, 3, 7]:
        yield f"простое сглаживание, резкость {sharpness}", encode(noisy, quality=15, filter_type=0, filter_strength=60, filter_sharpness=sharpness)
        yield f"сильное сглаживание, резкость {sharpness}", encode(noisy, quality=15, filter_type=1, filter_strength=100, filter_sharpness=sharpness)
    yield "без сглаживания", encode(noisy, quality=30, filter_strength=0)
    for segments in [1, 2, 4]:
        yield f"участков {segments}", encode(noisy, quality=30, segments=segments, sns_strength=100)
    for filtering in [0, 1, 2]:
        yield f"прозрачность, фильтр {filtering}", encode(clear, alpha_filtering=filtering)
    yield "прозрачность без сжатия", encode(clear, alpha_compression=0)
    yield "прозрачность с потерями", encode(clear, alpha_quality=30)
    for colors in [1, 2, 3, 4, 9, 16, 17, 200]:
        yield f"цветов {colors}", encode(drawing(75, 50, colors=colors, alpha=colors % 2 == 1), lossless=1)
    for method in [0, 3, 6]:
        yield f"без потерь, способ {method}", encode(noisy, lossless=1, method=method, quality=100)
        yield f"без потерь с прозрачностью, способ {method}", encode(clear, lossless=1, method=method)
        yield f"без потерь, плавно, способ {method}", encode(plain, lossless=1, method=method)
    yield "почти стикер", encode(drawing(512, 460, alpha=True), quality=60)
    yield "libvpx", encode_vp8(noisy, "-crf", "20", "-b:v", "1M")
    yield "libvpx, четыре части", encode_vp8(noisy.resize((240, 180)), "-slices", "4", "-crf", "30", "-b:v", "500k")
    yield "libvpx, восемь частей", encode_vp8(noisy.resize((240, 180)), "-slices", "8", "-crf", "50", "-b:v", "100k", "-sharpness", "5")
    animation = io.BytesIO()
    clear.save(animation, "WEBP", save_all=True, append_images=[noisy.convert("RGBA").resize(clear.size)], duration=100, quality=70)
    yield "движущаяся", animation.getvalue()


with TARGET.open("w", encoding="utf-8") as output:
    for name, data in cases():
        with Image.open(io.BytesIO(data)) as image:
            image.load()
            pixels = image.convert("RGBA").tobytes("raw", "BGRA")
            line = {"name": name, "width": image.width, "height": image.height, "sha256": hashlib.sha256(pixels).hexdigest(), "data": base64.b64encode(data).decode()}
        output.write(json.dumps(line, ensure_ascii=False) + "\n")
print(TARGET, TARGET.stat().st_size, "байт")
