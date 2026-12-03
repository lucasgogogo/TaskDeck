# 画 DMG 窗口里的底图（640×420）：中间一支箭头，下面一句话。
import sys
from PIL import Image, ImageDraw, ImageFont
W, H, S = 640, 420, 2
im = Image.new('RGB', (W * S, H * S), (246, 245, 250))
d = ImageDraw.Draw(im)
for y in range(H * S):
    t = y / (H * S)
    d.line([(0, y), (W * S, y)], fill=(int(246 - 6 * t), int(245 - 8 * t), int(250 - 2 * t)))
c = (150, 140, 215)
y = 200 * S
d.line([(262 * S, y), (372 * S, y)], fill=c, width=7 * S)
d.polygon([(372 * S, y - 16 * S), (398 * S, y), (372 * S, y + 16 * S)], fill=c)
font = None
for path in ('/System/Library/Fonts/PingFang.ttc', '/System/Library/Fonts/STHeiti Medium.ttc', '/System/Library/Fonts/Hiragino Sans GB.ttc'):
    try:
        font = ImageFont.truetype(path, 17 * S); break
    except Exception:
        pass
text = '把 TaskDeck 拖进“应用程序”，然后在“应用程序”里打开它'
if font:
    w = d.textlength(text, font=font)
    d.text(((W * S - w) / 2, 330 * S), text, fill=(90, 86, 110), font=font)
im.save(sys.argv[1], dpi=(144, 144))
