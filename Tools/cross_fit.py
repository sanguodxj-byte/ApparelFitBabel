"""Generalized cross-race apparel mesh vertex deformer (build-time static PNG generator).
Zero programmatic drawing: 100% piecewise-affine mesh warping of genuine upstream apparel PNGs.
Supports bidirectional race-to-race adaptation and optional color mask (*m.png / *_m.png) warping.
"""
from __future__ import annotations
import argparse, hashlib, json
from pathlib import Path
import numpy as np
from PIL import Image
from scipy.ndimage import gaussian_filter1d, distance_transform_edt, map_coordinates
from scipy.interpolate import PchipInterpolator

ROOT = Path(__file__).resolve().parents[1]
DEFAULT_PROFILE = ROOT / "Profiles" / "nivarian_moelotl_pilot.json"
DIRECTIONS = ("south", "east", "north")
N = 512


def sha256_bytes(b: bytes) -> str:
    return hashlib.sha256(b).hexdigest()


def extract_silhouette(img: Image.Image, alpha_thresh: int = 80):
    """Return (y128, left128, right128) smoothed horizontal bounds in 128-unit UV space."""
    im = np.asarray(img.resize((512, 512), Image.Resampling.BILINEAR))[:, :, 3] > alpha_thresh
    yy = np.nonzero(im.any(axis=1))[0]
    if len(yy) < 8:
        raise ValueError("Silhouette too small or empty")
    l = np.argmax(im[yy], axis=1) / 4.0
    r = (512 - np.argmax(im[yy, ::-1], axis=1)) / 4.0
    return (yy + 0.5) / 4.0, gaussian_filter1d(l, 3.0), gaussian_filter1d(r, 3.0)


def sample_lr(sil, y: float):
    return float(np.interp(y, sil[0], sil[1])), float(np.interp(y, sil[0], sil[2]))


def deduplicate_rows(candidates: list[float], min_gap: float = 1.2) -> list[float]:
    """Keep sorted rows with at least min_gap spacing so no razor-thin high-shear triangles form."""
    s = sorted(candidates)
    out = [s[0]]
    for v in s[1:-1]:
        if v - out[-1] >= min_gap and (s[-1] - v) >= min_gap * 0.6:
            out.append(v)
    if s[-1] - out[-1] >= 0.5:
        out.append(s[-1])
    else:
        out[-1] = s[-1]
    return out


def build_mesh_field(
    src_body: Image.Image,
    tar_body: Image.Image,
    art: Image.Image,
    direction: str,
    src_landmarks: list[float],
    tar_landmarks: list[float],
    ease128: float = 0.4,
):
    """Build (src_uv, dst_uv) vertex grids in 128x128 UV space."""
    s_sil = extract_silhouette(src_body)
    t_sil = extract_silhouette(tar_body)
    g_sil = extract_silhouette(art, alpha_thresh=40)

    s_lo, s_hi = float(s_sil[0][0]), float(s_sil[0][-1])
    t_lo, t_hi = float(t_sil[0][0]), float(t_sil[0][-1])
    s_h = s_hi - s_lo
    t_h = t_hi - t_lo

    s_lm = np.asarray(src_landmarks, dtype=float)
    t_lm = np.asarray(tar_landmarks, dtype=float)
    t_rows = t_lo + t_lm * t_h
    spline = PchipInterpolator(s_lm, t_rows)
    d0 = float(spline.derivative()(0.0)) / s_h
    d1 = float(spline.derivative()(1.0)) / s_h

    def map_y(sy: float) -> float:
        t = (sy - s_lo) / s_h
        if t < 0.0:
            return float(t_rows[0]) + (sy - s_lo) * np.clip(d0, 0.55, 1.45)
        if t > 1.0:
            return float(t_rows[-1]) + (sy - s_hi) * np.clip(d1, 0.55, 1.45)
        return float(spline(t))

    # Build clean, well-spaced row grid covering the entire garment + safety margin
    g_lo, g_hi = float(g_sil[0][0]), float(g_sil[0][-1])
    y_start = min(g_lo, s_lo) - 4.0
    y_end = max(g_hi, s_hi) + 4.0
    raw_rows = list(np.r_[y_start, np.arange(y_start + 2.5, y_end, 2.5), y_end, s_lo + s_lm * s_h])
    rows = deduplicate_rows([round(float(v), 4) for v in raw_rows], min_gap=1.2)

    # Pre-smooth centerline & width curves across rows to prevent local kinks
    raw_sc, raw_tc, raw_sw, raw_tw, raw_dy = [], [], [], [], []
    for y in rows:
        t = (y - s_lo) / s_h
        dy = map_y(y)
        t_clamp = float(np.clip(t, 0.06, 0.92))
        sy_c = s_lo + t_clamp * s_h
        dy_c = map_y(sy_c)
        ls, rs = sample_lr(s_sil, sy_c)
        lt, rt = sample_lr(t_sil, dy_c)
        sw = max(6.0, rs - ls)
        tw = max(6.0, rt - lt + 2.0 * ease128)
        sc = 0.5 * (ls + rs)
        tc = 0.5 * (lt + rt)
        if direction != "east":
            sc = 64.0
            tc = 64.0
        raw_sc.append(sc)
        raw_tc.append(tc)
        raw_sw.append(sw)
        raw_tw.append(tw)
        raw_dy.append(dy)

    sm_sc = gaussian_filter1d(np.asarray(raw_sc), 1.8)
    sm_tc = gaussian_filter1d(np.asarray(raw_tc), 1.8)
    sm_sw = gaussian_filter1d(np.asarray(raw_sw), 1.8)
    sm_tw = gaussian_filter1d(np.asarray(raw_tw), 1.8)

    z_offsets = np.array(
        [-96, -64, -44, -30, -20, -13, -8, -4, 0, 4, 8, 13, 20, 30, 44, 64, 96],
        dtype=float,
    )

    src_grid, dst_grid = [], []
    for idx, y in enumerate(rows):
        sc = float(sm_sc[idx])
        tc = float(sm_tc[idx])
        sw = float(sm_sw[idx])
        tw = float(sm_tw[idx])
        dy = float(raw_dy[idx])
        slope_y = (map_y(y + 0.5) - map_y(y - 0.5)) / 1.0

        s_body = float(np.clip(tw / sw, 0.65, 1.55))
        s_outer = float(np.clip(np.sqrt(s_body * max(0.5, slope_y)), 0.72, 1.30))
        core_r = max(6.0, 0.58 * sw)

        z_dst = np.zeros_like(z_offsets)
        zero_i = int(np.where(z_offsets == 0)[0][0])
        for sign in (1, -1):
            cur_z = 0.0
            cur_zd = 0.0
            step_range = range(zero_i + 1, len(z_offsets)) if sign == 1 else range(zero_i - 1, -1, -1)
            for k in step_range:
                nxt_z = float(z_offsets[k])
                mid_abs = 0.5 * (abs(cur_z) + abs(nxt_z))
                u = float(np.clip((mid_abs - core_r) / 18.0, 0.0, 1.0))
                w = u * u * (3.0 - 2.0 * u)
                local_scale = s_body * (1.0 - w) + s_outer * w
                cur_zd += (nxt_z - cur_z) * local_scale
                z_dst[k] = cur_zd
                cur_z = nxt_z

        src_grid.append(np.c_[sc + z_offsets, np.full_like(z_offsets, y)])
        dst_grid.append(np.c_[tc + z_dst, np.full_like(z_offsets, dy)])

    return np.asarray(src_grid), np.asarray(dst_grid)


def rasterize_mesh(src: np.ndarray, dst: np.ndarray, art: Image.Image):
    sh = (N, N)
    coord = np.full((*sh, 2), np.nan, np.float32)
    inv_coord = np.full((*sh, 2), np.nan, np.float32)
    measures = []

    art_128 = np.asarray(art.resize((128, 128), Image.Resampling.BILINEAR))[:, :, 3]

    def raster_tri(s, d, field):
        mat = np.column_stack((d[1] - d[0], d[2] - d[0]))
        det = float(np.linalg.det(mat))
        if det <= 1e-6:
            raise ValueError(f"Inverted/singular triangle: det={det}")
        inv = np.linalg.inv(mat)
        scale = N / 128.0
        xmin = max(0, int(np.floor(d[:, 0].min() * scale - 0.5)))
        ymin = max(0, int(np.floor(d[:, 1].min() * scale - 0.5)))
        xmax = min(N - 1, int(np.ceil(d[:, 0].max() * scale - 0.5)))
        ymax = min(N - 1, int(np.ceil(d[:, 1].max() * scale - 0.5)))
        if xmin > xmax or ymin > ymax:
            return
        yy, xx = np.mgrid[ymin : ymax + 1, xmin : xmax + 1]
        xy = np.stack(((xx + 0.5) / scale, (yy + 0.5) / scale), axis=-1)
        ba = (xy - d[0]) @ inv.T
        inside = (ba.min(axis=-1) >= -1e-6) & (ba.sum(axis=-1) <= 1.0 + 1e-6)
        val = s[0] + ba @ np.stack((s[1] - s[0], s[2] - s[0]))
        field[ymin : ymax + 1, xmin : xmax + 1][inside] = val[inside]

    for j in range(src.shape[0] - 1):
        for i in range(src.shape[1] - 1):
            for tri in (((j, i), (j, i + 1), (j + 1, i + 1)), ((j, i), (j + 1, i + 1), (j + 1, i))):
                s = np.array([src[a] for a in tri])
                d = np.array([dst[a] for a in tri])
                S = np.stack((s[1] - s[0], s[2] - s[0]), axis=-1)
                D = np.stack((d[1] - d[0], d[2] - d[0]), axis=-1)
                A = D @ np.linalg.inv(S)
                sing = np.linalg.svd(A, compute_uv=False)
                has_mat = False
                for t in (0.15, 0.45, 0.75):
                    for v in (0.15, 0.45, 0.75):
                        if t + v < 1.0:
                            px, py = s[0] + t * (s[1] - s[0]) + v * (s[2] - s[0])
                            if 0 <= px < 128 and 0 <= py < 128 and art_128[int(py), int(px)] > 80:
                                has_mat = True
                                break
                    if has_mat:
                        break
                if has_mat:
                    measures.append([float(np.linalg.det(A)), float(sing[0] / max(1e-6, sing[1]))])
                raster_tri(s, d, coord)
                raster_tri(d, s, inv_coord)

    return coord, inv_coord, np.asarray(measures, dtype=float)


def sample_image(im: Image.Image, xy: np.ndarray, *, dilate: bool = True) -> Image.Image:
    orig = np.asarray(im.convert("RGBA"), dtype=np.float32) / 255.0
    orig[:, :, :3] *= orig[:, :, 3:4]
    uv = np.nan_to_num(xy, nan=-99999.0)
    iy = uv[:, :, 1] * im.height / 128.0 - 0.5
    ix = uv[:, :, 0] * im.width / 128.0 - 0.5
    a = np.stack(
        [map_coordinates(orig[:, :, c], [iy, ix], order=1, mode="constant", cval=0.0, prefilter=False) for c in range(4)],
        axis=-1,
    )
    a[:, :, :3] /= np.maximum(1e-6, a[:, :, 3:4])
    out = np.uint8(np.rint(np.clip(a, 0.0, 1.0) * 255.0))
    if dilate:
        zero = out[:, :, 3] == 0
        if not np.all(zero):
            near = distance_transform_edt(zero, return_distances=False, return_indices=True)
            out[zero, :3] = out[near[0, zero], near[1, zero], :3]
    return Image.fromarray(out)


def run(profile_path: Path):
    cfg = json.loads(profile_path.read_text("utf8"))
    races = cfg["races"]
    tex_out_root = ROOT / "1.7" / "Textures"
    audit_dir = ROOT / "QA" / "Mesh"
    audit_dir.mkdir(parents=True, exist_ok=True)

    report = {"profile": str(profile_path.name), "entries": []}

    for tr in cfg["pilotTransfers"]:
        src_race = races[tr["sourceRace"]]
        tar_race = races[tr["targetRace"]]
        src_mod = Path(src_race["modRoot"])
        tar_mod = Path(tar_race["modRoot"])
        src_body_name = tr.get("sourceBody", src_race["defaultSourceBody"])
        ease128 = float(tr.get("ease128", 0.4))

        for tar_body_name in tr["targetBodies"]:
            for d in DIRECTIONS:
                src_body_path = src_mod / src_race["bodyTemplate"].format(body=src_body_name, direction=d)
                tar_body_path = tar_mod / tar_race["bodyTemplate"].format(body=tar_body_name, direction=d)
                art_path = src_mod / tr["sourceTextureRoot"] / f"{tr['wornGraphicPath']}_{src_body_name}_{d}.png"

                src_body = Image.open(src_body_path).convert("RGBA")
                tar_body = Image.open(tar_body_path).convert("RGBA")
                art = Image.open(art_path).convert("RGBA")

                src_uv, dst_uv = build_mesh_field(
                    src_body,
                    tar_body,
                    art,
                    d,
                    src_race["landmarks"],
                    tar_race["landmarks"],
                    ease128=ease128,
                )
                xy, inv_xy, dist = rasterize_mesh(src_uv, dst_uv, art)
                res = sample_image(art, xy, dilate=True)

                out_file = tex_out_root / tar_race["prefix"] / f"{tr['wornGraphicPath']}_{tar_body_name}_{d}.png"
                out_file.parent.mkdir(parents=True, exist_ok=True)
                res.save(out_file)

                masks_written = []
                for msuf in ("m", "_m"):
                    m_in = src_mod / tr["sourceTextureRoot"] / f"{tr['wornGraphicPath']}_{src_body_name}_{d}{msuf}.png"
                    if m_in.is_file():
                        m_img = Image.open(m_in).convert("RGBA")
                        m_res = sample_image(m_img, xy, dilate=False)
                        m_out = tex_out_root / tar_race["prefix"] / f"{tr['wornGraphicPath']}_{tar_body_name}_{d}{msuf}.png"
                        m_res.save(m_out)
                        masks_written.append(str(m_out.relative_to(ROOT)).replace("\\", "/"))

                a = np.asarray(art.resize((N, N), Image.Resampling.BILINEAR))[:, :, 3]
                active = a > 100
                valid = np.isfinite(inv_xy).all(axis=2) & (inv_xy.min(axis=2) >= 0) & (inv_xy.max(axis=2) < 128)
                clip_frac = float((active & ~valid).sum() / max(1, active.sum()))

                small = art.resize((N, N), Image.Resampling.BILINEAR)
                back = sample_image(res, inv_xy, dilate=False)
                mae = float(np.mean(np.abs(np.asarray(small, float)[active, :3] - np.asarray(back, float)[active, :3])))

                entry = {
                    "id": tr["id"],
                    "sourceRace": tr["sourceRace"],
                    "targetRace": tr["targetRace"],
                    "defName": tr["defName"],
                    "targetBody": tar_body_name,
                    "direction": d,
                    "output": str(out_file.relative_to(ROOT)).replace("\\", "/"),
                    "outputSha256": sha256_bytes(out_file.read_bytes()),
                    "masks": masks_written,
                    "minJacobian": round(float(dist[:, 0].min()), 4) if len(dist) else 0.0,
                    "maxAnisotropy": round(float(dist[:, 1].max()), 3) if len(dist) else 0.0,
                    "clippedSourceFraction": round(clip_frac, 5),
                    "roundtripRGB_MAE": round(mae, 2),
                }
                report["entries"].append(entry)
                print(
                    f"[OK] {tr['id']:26s} {tar_body_name:6s} {d:5s} | "
                    f"minJ={entry['minJacobian']:.3f} maxAniso={entry['maxAnisotropy']:.2f} "
                    f"clip={entry['clippedSourceFraction']:.4f} MAE={entry['roundtripRGB_MAE']:.2f}"
                )

    rep_path = audit_dir / "cross_fit_report.json"
    rep_path.write_text(json.dumps(report, indent=2, ensure_ascii=False), "utf8")
    print(f"\nDone: {len(report['entries'])} fitted textures generated. Report: {rep_path}")


if __name__ == "__main__":
    ap = argparse.ArgumentParser()
    ap.add_argument("--profile", type=Path, default=DEFAULT_PROFILE)
    args = ap.parse_args()
    run(args.profile)
