"""Generate src/KeyPulse/Assets/app.ico and a 256px PNG.

Usage: python tools/make_icon.py src/KeyPulse/Assets/app.ico docs/icon.png
"""
from PIL import Image, ImageDraw
import sys
S = 1024
def render(size):
    s = S
    im = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    d = ImageDraw.Draw(im)
    # black rounded square (case)
    d.rounded_rectangle([40, 40, s-40, s-40], radius=210, fill=(23, 23, 23, 255))
    # key shadow
    d.rounded_rectangle([190, 250, s-190, s-150], radius=120, fill=(0, 0, 0, 255))
    # skirt
    d.rounded_rectangle([190, 200, s-190, s-200], radius=120, fill=(212, 212, 216, 255))
    # top surface
    d.rounded_rectangle([250, 225, s-250, s-300], radius=80, fill=(255, 255, 255, 255))
    # legend: three beats with irregular spacing (random rhythm)
    y0, y1 = 470, 560
    for x0, w in [(330, 70), (450, 70), (610, 70)]:
        d.rounded_rectangle([x0, y0, x0+w, y1], radius=22, fill=(23, 23, 23, 255))
    # accent bar under key
    d.rounded_rectangle([330, s-210, s-330, s-160], radius=25, fill=(250, 250, 250, 255))
    return im.resize((size, size), Image.LANCZOS)
sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]
imgs = [render(z) for z in sizes]
imgs[-1].save(sys.argv[1], format="ICO", sizes=[(z, z) for z in sizes], append_images=imgs[:-1])
render(256).save(sys.argv[2])
