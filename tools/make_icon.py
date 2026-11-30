# -*- coding: utf-8 -*-
"""FanHud 图标：深色圆角底 + 青绿风扇 + RGB 光环。先出 1024 母图再缩各尺寸。"""
import math
from PIL import Image, ImageDraw, ImageFilter

S = 1024
SS = 3
W = S * SS

CYAN  = (0, 229, 190)
CYAN2 = (0, 184, 217)
PURP  = (138, 43, 226)
PINK  = (255, 45, 149)
BG_T  = (40, 48, 59)
BG_B  = (12, 16, 21)
DARK  = (13, 17, 22)


def squircle_mask(size, radius_ratio=0.225):
    img = Image.new("L", (size, size), 0)
    ImageDraw.Draw(img).rounded_rectangle(
        [0, 0, size - 1, size - 1], radius=size * radius_ratio, fill=255)
    return img


def diag_gradient(size, c0, c1):
    img = Image.new("RGB", (size, size))
    px = img.load()
    denom = 2.0 * (size - 1)
    for y in range(size):
        for x in range(size):
            t = (x + y) / denom
            px[x, y] = (int(c0[0] + (c1[0] - c0[0]) * t),
                        int(c0[1] + (c1[1] - c0[1]) * t),
                        int(c0[2] + (c1[2] - c0[2]) * t))
    return img


def blade_points(a0_deg, r0, r1, skew_deg, width_deg, steps=36):
    """一片风车叶：沿半径外扩 + 角度偏移，两侧边缘按宽度开合。"""
    pts_hi, pts_lo = [], []
    for i in range(steps + 1):
        t = i / steps
        r = r0 + (r1 - r0) * t
        a = a0_deg + skew_deg * t
        half = width_deg * (0.30 + 0.70 * t) * 0.5
        for sign, bucket in ((+1, pts_hi), (-1, pts_lo)):
            ang = math.radians(a + sign * half)
            bucket.append((r * math.cos(ang), r * math.sin(ang)))
    return pts_hi + pts_lo[::-1]


def draw_fan(draw, cx, cy, scale, fill, blades=5):
    r0, r1 = 96 * scale, 296 * scale
    for k in range(blades):
        pts = blade_points(k * (360.0 / blades) - 90, r0, r1, skew_deg=38, width_deg=46)
        draw.polygon([(cx + p[0], cy + p[1]) for p in pts], fill=fill)


def build(detail=True):
    img = Image.new("RGBA", (W, W), (0, 0, 0, 0))

    base = diag_gradient(W, BG_T, BG_B).convert("RGBA")
    img.paste(base, (0, 0), squircle_mask(W, 0.225))

    # 青绿描边 + 外发光
    edge = Image.new("RGBA", (W, W), (0, 0, 0, 0))
    lw = max(2, int(W * (0.011 if detail else 0.030)))
    ImageDraw.Draw(edge).rounded_rectangle(
        [lw, lw, W - lw - 1, W - lw - 1], radius=W * 0.222,
        outline=CYAN + (255,), width=lw)
    img = Image.alpha_composite(img, edge.filter(ImageFilter.GaussianBlur(W * 0.016)))
    img = Image.alpha_composite(img, edge)

    # RGB 光环
    if detail:
        ring = Image.new("RGBA", (W, W), (0, 0, 0, 0))
        rd = ImageDraw.Draw(ring)
        c = W / 2.0
        R = W * 0.372
        thick = int(W * 0.028)
        box = [c - R, c - R, c + R, c + R]
        for col, s, e in [(CYAN, 10, 86), (CYAN2, 100, 176),
                          (PURP, 190, 266), (PINK, 280, 352)]:
            rd.arc(box, start=s, end=e, fill=col + (255,), width=thick)
        img = Image.alpha_composite(img, ring.filter(ImageFilter.GaussianBlur(W * 0.005)))

    # 风扇
    fan = Image.new("RGBA", (W, W), (0, 0, 0, 0))
    fd = ImageDraw.Draw(fan)
    scale = (W / 1024.0) * (0.82 if detail else 0.98)
    draw_fan(fd, W / 2, W / 2, scale, CYAN + (255,))
    cr = W * (0.050 if detail else 0.095)
    c = W / 2
    fd.ellipse([c - cr, c - cr, c + cr, c + cr], fill=DARK + (255,))
    fd.ellipse([c - cr * .52, c - cr * .52, c + cr * .52, c + cr * .52], fill=CYAN + (255,))

    return Image.alpha_composite(img, fan).resize((S, S), Image.LANCZOS)


big = build(True)
small = build(False)
big.save("icon_1024.png")
big.resize((256, 256), Image.LANCZOS).save("icon_256.png")

sizes = [256, 128, 96, 64, 48, 40, 32, 24, 20, 16]
frames = [(big if s >= 48 else small).resize((s, s), Image.LANCZOS) for s in sizes]
frames[0].save("FanHud.ico", format="ICO",
               sizes=[(f.width, f.height) for f in frames],
               append_images=frames[1:])
print("ok", [f.size for f in frames])
