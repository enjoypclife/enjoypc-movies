# ストア版（MSIX）の絵を作る。アプリのアイコン A3 と同じ形を、大きさごとに描き直す（拡大してぼかさない）。
#   使い方：python packaging\make-assets.py     （Pillow が要る。出力先：packaging\Assets\ と packaging\store-listing\logo-300.png）
# 形は docs\DESIGN_REVIEW.md の「A3」（64×64 の枠）。16・24 だけは ZIP 版と同じ「簡単な形」。
import os
from PIL import Image, ImageDraw

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.join(HERE, "Assets")
os.makedirs(OUT, exist_ok=True)

BG = (0x16, 0x1B, 0x24, 255)
WHITE = (0xF4, 0xF4, 0xF5, 255)
BLUE = (0x60, 0xA5, 0xFA, 255)
RED = (0xEF, 0x44, 0x44, 255)
SS = 8  # 描くときの倍率（縮めてなめらかにする）

# 形：(枠の大きさ, 外の角, [(x, y, w, h, 角, 色)], 三角)
A3 = (64, 14, [(6, 20, 16, 24, 3, WHITE), (24, 17, 16, 30, 3, BLUE), (42, 20, 16, 24, 3, RED)], [(29, 25), (37, 32), (29, 39)])
S24 = (24, 4, [(2, 7, 4, 10, 1, WHITE), (7, 4, 10, 16, 1.5, BLUE), (18, 7, 4, 10, 1, RED)], [(10, 8), (15, 12), (10, 16)])
S16 = (16, 3, [(1, 5, 3, 6, 0.5, WHITE), (5, 3, 6, 10, 1, BLUE), (12, 5, 3, 6, 0.5, RED)], [(7, 5), (10, 8), (7, 11)])


def draw_icon(shape, px, plated=True):
    """px 四方の絵を返す。plated=False は、紺の台なし（3 つの場面だけ）。"""
    grid, outer, rects, tri = shape
    k = px * SS / grid
    img = Image.new("RGBA", (px * SS, px * SS), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    if plated:
        d.rounded_rectangle([0, 0, px * SS - 1, px * SS - 1], radius=outer * k, fill=BG)
    for x, y, w, h, r, c in rects:
        d.rounded_rectangle([x * k, y * k, (x + w) * k - 1, (y + h) * k - 1], radius=r * k, fill=c)
    d.polygon([(x * k, y * k) for x, y in tri], fill=BG)
    return img.resize((px, px), Image.LANCZOS)


def icon_for(px, plated=True):
    return draw_icon(S16 if px <= 16 else S24 if px <= 24 else A3, px, plated)


def wide(w, h):
    """横長のタイル：紺の地に、絵を中央に大きく置く。"""
    img = Image.new("RGBA", (w, h), BG)
    s = round(h * 1.5)  # 3 つの場面は枠の中ほどだけなので、枠を大きめに描いて中央を使う
    ic = draw_icon(A3, s, False)
    # 台なしの 3 つの場面を、紺の地に直接置く（台と地が同じ色のため）
    left, top = (s - w) // 2, (s - h) // 2
    img.alpha_composite(ic.crop((left, top, left + w, top + h)), (0, 0))
    return img


def save(img, name):
    img.save(os.path.join(OUT, name), optimize=True)


SCALES = [100, 125, 150, 200, 400]
for sc in SCALES:
    f = sc / 100
    suf = "" if sc == 100 else f".scale-{sc}"
    save(draw_icon(A3, round(50 * f)), f"StoreLogo{suf}.png")          # 50×50
    save(draw_icon(A3, round(150 * f)), f"MedTile{suf}.png")            # 150×150
    save(wide(round(310 * f), round(150 * f)), f"WideTile{suf}.png")    # 310×150
    save(icon_for(round(44 * f)), f"AppList{suf}.png")                   # 44×44

for t in [16, 20, 24, 30, 32, 36, 40, 48, 60, 64, 72, 80, 96, 256]:
    save(icon_for(t), f"AppList.targetsize-{t}.png")
    save(icon_for(t, False), f"AppList.targetsize-{t}_altform-unplated.png")
save(icon_for(24, False), "AppList.targetsize-24_altform-lightunplated.png")

# ストアの一覧に出す 300×300（1:1）
os.makedirs(os.path.join(HERE, "store-listing"), exist_ok=True)
draw_icon(A3, 300).save(os.path.join(HERE, "store-listing", "logo-300.png"), optimize=True)
print("できあがり：", len(os.listdir(OUT)), "枚")
