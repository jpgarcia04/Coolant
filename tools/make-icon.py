"""Genera src/Coolant/Assets/coolant.ico (gota de refrigerante con ventilador) y las gotas de color de la bandeja
(coolant-warm/hot/critical/alert.ico: la gota cambia de color con la temperatura cuando la ventana está cerrada).
Uso: python tools/make-icon.py   (requiere Pillow)
Cada tamaño se dibuja a 8x y se reduce, para que se vea nítido a 16 px."""
import math
from pathlib import Path
from PIL import Image, ImageDraw

SIZES = [16, 20, 24, 32, 40, 48, 64, 256]
TOP = (40, 214, 240)      # cian
BOTTOM = (8, 112, 214)    # azul
OUTLINE = (4, 60, 120)

# Gotas de la bandeja (solo tamaños de bandeja: 16 px al 100 % ... 32 px al 200 %, 40/48 por si acaso).
# Colores de la escala de calor de la interfaz (UI/Theme.cs: ámbar 0xFFB547, brasa 0xFF5A36).
TRAY_SIZES = [16, 20, 24, 32, 40, 48]
TRAY = {
    "warm": ((255, 214, 120), (232, 150, 42), (120, 70, 10), False),      # templada
    "hot": ((255, 170, 100), (226, 92, 30), (120, 40, 8), False),         # caliente
    "critical": ((255, 122, 92), (200, 38, 26), (100, 14, 8), False),     # muy caliente
    "alert": ((255, 122, 92), (200, 38, 26), (100, 14, 8), True),         # EC colgado o error de lectura: con "!"
}


def drop_mask(s, inset=0.0):
    """Gota: círculo abajo + punta arriba, en un lienzo s x s. inset encoge la forma (para el borde)."""
    m = Image.new("L", (s, s), 0)
    d = ImageDraw.Draw(m)
    r = s * 0.37 - inset
    cx, cy = s / 2, s * 0.60
    d.ellipse([cx - r, cy - r, cx + r, cy + r], fill=255)
    # punta: vértice arriba unido a los puntos de tangencia del círculo
    tip_y = s * 0.03 + inset * 1.6
    a = math.asin(r / (cy - tip_y))
    tx, ty = r * math.cos(a), r * math.sin(a)
    d.polygon([(cx, tip_y), (cx - tx, cy - ty), (cx + tx, cy - ty)], fill=255)
    return m


def render(size, top=TOP, bottom=BOTTOM, outline=OUTLINE, mark=False):
    k = 8
    s = size * k
    mask = drop_mask(s)
    grad = Image.new("RGB", (s, s))
    gd = ImageDraw.Draw(grad)
    for y in range(s):
        t = y / (s - 1)
        gd.line([(0, y), (s, y)], fill=tuple(int(top[i] + (bottom[i] - top[i]) * t) for i in range(3)))
    img = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    # borde oscuro (para que se vea sobre barra de tareas clara)
    border = Image.new("RGBA", (s, s), outline + (255,))
    img.paste(border, (0, 0), mask)
    inner = drop_mask(s, inset=max(k, s * 0.05))
    img.paste(grad, (0, 0), inner)

    d = ImageDraw.Draw(img)
    cx, cy = s / 2, s * 0.60
    if mark:
        # signo de admiración blanco en el centro de la gota
        w = s * 0.11
        d.rounded_rectangle([cx - w / 2, cy - s * 0.24, cx + w / 2, cy + s * 0.06], radius=w / 2, fill=(255, 255, 255, 255))
        d.ellipse([cx - w * 0.6, cy + s * 0.11, cx + w * 0.6, cy + s * 0.11 + w * 1.2], fill=(255, 255, 255, 255))
    else:
        # ventilador de 3 aspas en blanco, en todos los tamaños (antes, por debajo de 32 px solo un brillo, y la barra de
        # tareas y la bandeja enseñaban una gota distinta de la del menú Inicio). A tamaños pequeños, aspas más grandes.
        R = s * (0.24 if size >= 32 else 0.29)
        for i in range(3):
            base = math.radians(i * 120 - 90)
            pts = []
            for j in range(13):
                t = j / 12
                ang = base + t * math.radians(70)
                rad = R * (0.25 + 0.75 * math.sin(math.pi * t) ** 0.6) if 0 < t < 1 else R * 0.25
                pts.append((cx + rad * math.cos(ang), cy + rad * math.sin(ang)))
            d.polygon(pts, fill=(255, 255, 255, 240 if size >= 32 else 255))
        hub = s * (0.06 if size >= 32 else 0.07)
        d.ellipse([cx - hub, cy - hub, cx + hub, cy + hub], fill=(255, 255, 255, 255))
    return img.resize((size, size), Image.LANCZOS)


def main():
    root = Path(__file__).resolve().parents[1]
    out = root / "src" / "Coolant" / "Assets" / "coolant.ico"
    imgs = [render(sz) for sz in SIZES]
    imgs[-1].save(out, format="ICO", sizes=[(sz, sz) for sz in SIZES], append_images=imgs[:-1])
    preview = Image.new("RGBA", (sum(SIZES) + 10 * len(SIZES), 256), (240, 240, 240, 255))
    x = 0
    for im in imgs:
        preview.paste(im, (x, 0), im)
        x += im.width + 10
    preview.save("/tmp/icon-preview.png")
    print(out)
    tray_preview = Image.new("RGBA", ((sum(TRAY_SIZES) + 10 * len(TRAY_SIZES)), 60 * len(TRAY)), (240, 240, 240, 255))
    for row, (name, (top, bottom, outline, mark)) in enumerate(TRAY.items()):
        path = out.with_name(f"coolant-{name}.ico")
        timgs = [render(sz, top, bottom, outline, mark) for sz in TRAY_SIZES]
        timgs[-1].save(path, format="ICO", sizes=[(sz, sz) for sz in TRAY_SIZES], append_images=timgs[:-1])
        x = 0
        for im in timgs:
            tray_preview.paste(im, (x, row * 60), im)
            x += im.width + 10
        print(path)
    tray_preview.save("/tmp/tray-preview.png")


if __name__ == "__main__":
    main()
