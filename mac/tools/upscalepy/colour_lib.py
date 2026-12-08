"""Shared colour metrics (CIE Lab) for the colour scripts: to_lab, compare, report."""
import numpy as np
from scipy.ndimage import gaussian_filter


def to_lab(a):
    c = a / 255.0
    lin = np.where(c <= 0.04045, c / 12.92, ((c + 0.055) / 1.055) ** 2.4)
    M = np.array([[0.4124564, 0.3575761, 0.1804375], [0.2126729, 0.7151522, 0.0721750], [0.0193339, 0.1191920, 0.9503041]])
    xyz = (lin @ M.T) / np.array([0.95047, 1.0, 1.08883])
    f = np.where(xyz > 216 / 24389, np.cbrt(xyz), (24389 / 27 * xyz + 16) / 116)
    return np.stack([116 * f[..., 1] - 16, 500 * (f[..., 0] - f[..., 1]), 200 * (f[..., 1] - f[..., 2])], -1)


def compare(a_list, b_list):
    """a = output, b = reference. Returns per-crop arrays."""
    rows = []
    for a, b in zip(a_list, b_list):
        la, lb = to_lab(a), to_lab(b)
        de = np.sqrt(((la - lb) ** 2).sum(-1))
        la4, lb4 = to_lab(gaussian_filter(a, (4, 4, 0))), to_lab(gaussian_filter(b, (4, 4, 0)))
        de_lf = np.sqrt(((la4 - lb4) ** 2).sum(-1))
        ca, cb = np.hypot(la[..., 1], la[..., 2]), np.hypot(lb[..., 1], lb[..., 2])
        sat = cb > 25   # clearly coloured pixels of the reference
        rows.append(dict(
            shift=(a - b).mean((0, 1)), dL=(la[..., 0] - lb[..., 0]).mean(),
            de=de.mean(), de_lf=de_lf.mean(), de_lf95=np.percentile(de_lf, 95),
            chroma=ca.mean() / max(cb.mean(), 1e-6),
            da=(la[..., 1] - lb[..., 1])[sat].mean() if sat.sum() > 200 else np.nan,
            db=(la[..., 2] - lb[..., 2])[sat].mean() if sat.sum() > 200 else np.nan,
            sat_frac=sat.mean()))
    return rows


def report(title, rows):
    g = lambda k: np.array([r[k] for r in rows])
    sh = np.array([r["shift"] for r in rows])
    print(f"\n{title}")
    print(f"  mean RGB shift {np.round(sh.mean(0), 2)}   per-crop spread (std) {np.round(sh.std(0), 2)}   worst crop |shift| {np.round(np.abs(sh).max(0), 2)}")
    print(f"  dL {g('dL').mean():+.2f} (std {g('dL').std():.2f})   chroma ratio mean {g('chroma').mean():.3f} (min {g('chroma').min():.3f}, max {g('chroma').max():.3f})")
    print(f"  on coloured pixels: da {np.nanmean(g('da')):+.2f}, db {np.nanmean(g('db')):+.2f}   (worst crop da {np.nanmax(np.abs(g('da'))):.2f}, db {np.nanmax(np.abs(g('db'))):.2f})")
    print(f"  dE all {g('de').mean():.2f}   dE colour-only (blurred) mean {g('de_lf').mean():.2f}, median {np.median(g('de_lf')):.2f}, worst crop {g('de_lf').max():.2f}, 95th-pct pixel avg {g('de_lf95').mean():.2f}")
