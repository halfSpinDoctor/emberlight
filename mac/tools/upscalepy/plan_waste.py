"""How much of the model's work is wasted on padding/overlap: the shipped 512 tile vs sets of allowed tile shapes (same tiling rule as UpscalePlan.Axis).
  pixi run python plan_waste.py"""
import math

def count(length, tile, m=8):
    if length <= tile: return 1
    return max(2, math.ceil((length - 2 * m) / (tile - 2 * m)))

def work(w, h, shapes):
    return min(count(w, tw) * count(h, th) * tw * th for tw, th in shapes)

sq = lambda *s: [(a, a) for a in s]
rects = lambda *s: [(a, b) for a in s for b in s]
sets = {
    "512 only (now)": sq(512),
    "256/384/512 squares": sq(256, 384, 512),
    "enum7 (256,384,512 rects)": [(256,256),(384,256),(256,384),(384,384),(512,384),(384,512),(512,512)],
    "all 256..768 step 128": rects(256, 384, 512, 640, 768),
    "all 256..512 step 64": rects(256, 320, 384, 448, 512),
}
pics = [(640,480),(800,600),(1024,768),(1280,720),(1280,960),(1600,900),(1600,1200),(1200,800),(960,1280),(800,1200),(1000,667),(1500,1000),(1920,1080),(1100,1650),(700,700)]
print(f"{'set':28s} mean work/pixel (1.0 = no waste)")
for name, s in sets.items():
    r = [work(w, h, s) / (w * h) for w, h in pics]
    print(f"{name:28s} {sum(r)/len(r):.2f}   per picture: {' '.join(f'{x:.2f}' for x in r)}")
