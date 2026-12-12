"""Full 42-race visual + quantitative pre-audit for UniversalApparelCrossFit.

Simulates the EXACT 16x24 vertex-deformed mesh from MeshDeformer.cs on real
race body PNGs and real apparel PNGs, saves QA contact sheets ONLY under
QA/AllHAR/PreAudit/ (never inside shipped mod folders), and computes exact
anatomical torso position, size, and clipping metrics across all 42 races.
"""
from __future__ import annotations

import json
import math
import os
import re
import xml.etree.ElementTree as ET
from pathlib import Path
from typing import Any

import numpy as np
from PIL import Image, ImageDraw, ImageFont

ROOT = Path(__file__).resolve().parents[1]
PROFILE_JSON = ROOT / "Common" / "CrossFitProfiles" / "race_profiles.json"
TUNING_JSON = ROOT / "Common" / "CrossFitProfiles" / "tuning_overrides.json"
OUT_DIR = ROOT / "QA" / "AllHAR" / "PreAudit"
OUT_DIR.mkdir(parents=True, exist_ok=True)

GAME = Path(r"D:\Steam\steamapps\common\RimWorld")
VANILLA_TEX_ROOT = Path(r"D:\rimmod\rimdevtools\RimWorld_Vanilla_Textures_1.6\Core\textures")
WORKSHOP = Path(r"D:\Steam\steamapps\workshop\content\294100")
LOCAL_MODS = Path(r"D:\Steam\steamapps\common\RimWorld\Mods")

GX, GY = 16, 24


def smoothstep(x: float) -> float:
    x = max(0.0, min(1.0, x))
    return x * x * (3.0 - 2.0 * x)


def sample_sil(d: dict[str, Any], frac: float) -> tuple[float, float]:
    cx, hw = d["cx"], d["hw"]
    n = len(cx)
    if n == 0:
        return 0.5, 0.12
    f = max(0.0, min(1.0, frac)) * (n - 1)
    i0 = max(0, min(n - 1, int(math.floor(f))))
    i1 = max(0, min(n - 1, i0 + 1))
    t = f - i0
    return cx[i0] * (1.0 - t) + cx[i1] * t, hw[i0] * (1.0 - t) + hw[i1] * t


def enforce_asc(arr: list[float], lo: float, hi: float, ms: float) -> None:
    n = len(arr)
    arr[0] = max(lo, min(hi - ms * (n - 1), arr[0]))
    for i in range(1, n):
        if arr[i] < arr[i - 1] + ms:
            arr[i] = arr[i - 1] + ms
    if arr[-1] > hi:
        arr[-1] = hi
        for i in range(n - 2, -1, -1):
            if arr[i] > arr[i + 1] - ms:
                arr[i] = arr[i + 1] - ms


def enforce_desc(arr: list[float], lo: float, hi: float, ms: float) -> None:
    n = len(arr)
    arr[0] = max(lo + ms * (n - 1), min(hi, arr[0]))
    for i in range(1, n):
        if arr[i] > arr[i - 1] - ms:
            arr[i] = arr[i - 1] - ms
    if arr[-1] < lo:
        arr[-1] = lo
        for i in range(n - 2, -1, -1):
            if arr[i] < arr[i + 1] + ms:
                arr[i] = arr[i + 1] + ms


def build_grid_mapping(
    s: dict[str, Any], d: dict[str, Any], strength: float = 1.0, tuning: dict[str, float] | None = None
) -> tuple[np.ndarray, np.ndarray]:
    """Exact 1:1 parity with MeshDeformer.BuildDeformedQuad in C#."""
    tune_ox = (tuning or {}).get("offsetX", 0.0)
    tune_oy = (tuning or {}).get("offsetY", 0.0)
    tune_sx = max(0.5, min(1.8, (tuning or {}).get("scaleX", 1.0)))
    tune_sy = max(0.5, min(1.8, (tuning or {}).get("scaleY", 1.0)))
    strength = (tuning or {}).get("strength", strength)

    sh = max(0.05, s["yBot"] - s["yTop"])
    dh = max(0.05, d["yBot"] - d["yTop"])
    dst_cy = 0.5 * (d["yTop"] + d["yBot"])

    y_row = []
    frac_row = []
    for iy in range(GY + 1):
        v = iy / GY
        ys = 1.0 - v
        fr = (ys - s["yTop"]) / sh
        frac_row.append(fr)
        if fr < 0.0:
            yd = ys * max(0.7, min(1.3, d["yTop"] / max(0.05, s["yTop"])))
        elif fr > 1.0:
            src_rem = max(0.04, 1.0 - s["yBot"])
            dst_rem = max(0.04, 1.0 - d["yBot"])
            yd = d["yBot"] + (ys - s["yBot"]) * max(0.45, min(1.45, dst_rem / src_rem))
        else:
            yd = d["yTop"] + fr * dh
        yd = dst_cy + (yd - dst_cy) * tune_sy + tune_oy
        vg = smoothstep(min(ys, 1.0 - ys) / 0.04)
        y_row.append(max(0.002, min(0.998, ys + (yd - ys) * (strength * vg))))
    enforce_desc(y_row, 0.002, 0.998, 0.004)

    x_dst = np.zeros((GY + 1, GX + 1), dtype=np.float64)
    y_dst = np.zeros((GY + 1, GX + 1), dtype=np.float64)

    for iy in range(GY + 1):
        fr = frac_row[iy]
        scx, shw = sample_sil(s, fr)
        dcx, dhw = sample_sil(d, fr)
        sx = max(0.32, min(3.2, (dhw / max(0.03, shw)) * tune_sx))
        shx = (dcx + tune_ox) - scx
        if fr < 0.0:
            bf = max(0.0, min(1.0, 1.0 + fr * 1.5))
        elif fr > 1.0:
            bf = max(0.0, min(1.0, 1.0 - (fr - 1.0) * 1.2))
        else:
            bf = 1.0

        plateau = max(0.035, shw * 1.04)
        trans_w = max(0.035, shw * 0.45)
        outer_scale = max(0.46, min(0.96, 1.0 / (sx ** 0.72))) if sx >= 1.0 else max(0.72, math.sqrt(sx))

        x_col = []
        for ix in range(GX + 1):
            xs = ix / GX
            delta = xs - scx
            dist = abs(delta)
            sign = 1.0 if delta >= 0.0 else -1.0
            excess = max(0.0, dist - plateau)

            if excess <= 0.0:
                mapped_dist = dist * sx
                rf = 1.0
            else:
                mapped_dist = (
                    plateau * sx
                    + outer_scale * excess
                    + (sx - outer_scale) * trans_w * (1.0 - math.exp(-excess / trans_w))
                )
                rf = 1.0 / (1.0 + (excess / max(0.10, shw * 1.8)) ** 2.2)

            hg = smoothstep(min(xs, 1.0 - xs) / 0.045)
            xm = (dcx + tune_ox) + sign * mapped_dist
            xo = xs + shx * rf
            xt = xo + (xm - xo) * bf
            x_col.append(max(0.002, min(0.998, xs + (xt - xs) * (strength * hg))))
        enforce_asc(x_col, 0.002, 0.998, 0.004)

        r_idx = GY - iy
        y_dst[r_idx, :] = y_row[iy]
        x_dst[r_idx, :] = x_col

    return x_dst, y_dst


def warp_image_mesh(src_img: Image.Image, s_sil: dict, d_sil: dict, out_size: int = 192, tuning: dict | None = None) -> Image.Image:
    """Exact inverse-mapped piecewise-bilinear warp matching the 16x24 MeshDeformer quad."""
    src_rgba = np.array(src_img.convert("RGBA"), dtype=np.float32)
    sh, sw = src_rgba.shape[:2]
    x_dst, y_dst = build_grid_mapping(s_sil, d_sil, 1.0, tuning)

    ys = (np.arange(out_size, dtype=np.float64) + 0.5) / out_size
    xs = (np.arange(out_size, dtype=np.float64) + 0.5) / out_size

    y_nodes = y_dst[:, 0]
    r_f = np.interp(ys, y_nodes, np.arange(GY + 1, dtype=np.float64))
    r0 = np.clip(np.floor(r_f).astype(np.int32), 0, GY - 1)
    rt = np.clip(r_f - r0, 0.0, 1.0)

    x_nodes_row = x_dst[r0] * (1.0 - rt[:, None]) + x_dst[r0 + 1] * rt[:, None]

    src_u = np.zeros((out_size, out_size), dtype=np.float64)
    col_idx = np.arange(GX + 1, dtype=np.float64) / GX
    for y_i in range(out_size):
        src_u[y_i, :] = np.interp(xs, x_nodes_row[y_i], col_idx)
    src_v = np.broadcast_to((r_f / GY)[:, None], (out_size, out_size))

    in_bounds = (
        (ys[:, None] >= y_nodes[0])
        & (ys[:, None] <= y_nodes[-1])
        & (xs[None, :] >= x_nodes_row[:, 0:1])
        & (xs[None, :] <= x_nodes_row[:, -1:])
    )

    px = np.clip(src_u * (sw - 1), 0.0, sw - 1.0001)
    py = np.clip(src_v * (sh - 1), 0.0, sh - 1.0001)
    x0 = np.floor(px).astype(np.int32)
    y0 = np.floor(py).astype(np.int32)
    x1 = np.minimum(x0 + 1, sw - 1)
    y1 = np.minimum(y0 + 1, sh - 1)
    fx = (px - x0)[:, :, None]
    fy = (py - y0)[:, :, None]

    c00 = src_rgba[y0, x0]
    c10 = src_rgba[y0, x1]
    c01 = src_rgba[y1, x0]
    c11 = src_rgba[y1, x1]
    out = (c00 * (1 - fx) * (1 - fy) + c10 * fx * (1 - fy) + c01 * (1 - fx) * fy + c11 * fx * fy)
    out[~in_bounds] = 0.0
    return Image.fromarray(np.clip(out, 0, 255).astype(np.uint8), "RGBA")


def resolve_race_assets(db: dict[str, Any]) -> tuple[dict[str, dict[str, Path]], dict[str, dict[str, Path]]]:
    """Find actual body PNGs (south/east) and 1 representative torso apparel PNG (south/east) per race."""
    import sys
    sys.path.insert(0, str(ROOT / "Tools"))
    import extract_all_har_profiles as ext

    body_pngs: dict[str, dict[str, Path]] = {}
    app_pngs: dict[str, dict[str, Path]] = {}
    skip_set = set(db.get("skipDeform", []))
    owners = db.get("apparelOwner", {})

    body_pngs["Human"] = {
        "south": VANILLA_TEX_ROOT / "things" / "pawn" / "humanlike" / "bodies" / "naked_female_south.png",
        "east": VANILLA_TEX_ROOT / "things" / "pawn" / "humanlike" / "bodies" / "naked_female_east.png",
    }
    app_pngs["Human"] = {
        "south": VANILLA_TEX_ROOT / "things" / "pawn" / "humanlike" / "apparel" / "shirtbasic" / "shirtbasic_female_south.png",
        "east": VANILLA_TEX_ROOT / "things" / "pawn" / "humanlike" / "apparel" / "shirtbasic" / "shirtbasic_female_east.png",
    }

    pkg_to_dir: dict[str, Path] = {}
    for base in (WORKSHOP, LOCAL_MODS):
        if not base.is_dir():
            continue
        for p in sorted(base.iterdir()):
            if not p.is_dir() or p.is_symlink():
                continue
            ab = p / "About" / "About.xml"
            if ab.is_file():
                try:
                    pkg = (ET.parse(ab).getroot().findtext("packageId") or "").strip().lower()
                    if pkg:
                        pkg_to_dir[pkg] = p
                except Exception:
                    pass

    races = db["races"]
    for dn, r in races.items():
        if dn == "Human":
            continue
        pkg = r.get("packageId", "").lower()
        mdir = pkg_to_dir.get(pkg)
        if not mdir:
            continue
        tex_roots = ext.collect_texture_roots(mdir) + [VANILLA_TEX_ROOT]
        bt = r["adultBodyTypes"][0]

        scanned_races, app_recs, _, _ = ext.scan_mod_races_and_apparel(mdir)
        rec = next((x for x in scanned_races if x["defName"] == dn), None)
        dmap = None
        if rec:
            cand_paths = []
            if bt in rec["btBodyPaths"]:
                cand_paths.append(rec["btBodyPaths"][bt])
            if rec["defaultBodyPath"]:
                bp = rec["defaultBodyPath"]
                if bp.endswith("/"):
                    cand_paths.append(f"{bp}Naked_{bt}")
                else:
                    cand_paths.append(bp)
                    cand_paths.append(f"{bp}_{bt}")
                    cand_paths.append(re.sub(r"_(Thin|Female|Male|Hulk|Fat)$", f"_{bt}", bp))
            for cp in cand_paths:
                dmap = ext.resolve_tex_dirs(tex_roots, cp)
                if dmap:
                    break
        if not dmap:
            dmap = ext.find_fallback_body_dirs(tex_roots, bt)
        if not dmap:
            dl = dn.lower()
            for parent_key in ("Kiiro_Race", "Milira_Race", "Alien_Epona"):
                if parent_key in body_pngs and (
                    ("ling" in dl and parent_key == "Kiiro_Race")
                    or ("milira" in dl and parent_key == "Milira_Race")
                    or ("epona" in dl and parent_key == "Alien_Epona")
                ):
                    dmap = body_pngs[parent_key]
                    break
        if dmap:
            body_pngs[dn] = {"south": dmap["south"], "east": dmap["east"]}

        # Prefer XML-verified non-skipped torso apparel owned by dn
        found_app = None
        for adn, arec in sorted(app_recs.items()):
            if adn in skip_set or owners.get(adn) != dn:
                continue
            wgp = arec["wgp"]
            for rel in (f"{wgp}_{bt}", wgp):
                admap = ext.resolve_tex_dirs(tex_roots, rel)
                if admap:
                    found_app = {"south": admap["south"], "east": admap["east"], "defName": adn}
                    break
            if found_app:
                break
        if found_app:
            app_pngs[dn] = found_app

    return body_pngs, app_pngs


def measure_fit(
    body_im: Image.Image,
    app_im: Image.Image,
    dst_sil: dict[str, Any] | None = None,
    is_east: bool = False,
    native_body_im: Image.Image | None = None,
    raw_app_im: Image.Image | None = None,
    src_sil: dict[str, Any] | None = None,
) -> dict[str, float]:
    """Compute anatomical torso clipping, center offset, and width ratio between body and deformed apparel.

    When native_body_im + raw_app_im + src_sil are also provided, subtracts intentional native cutout/cropped
    exposure (e.g. tactical half-chest plates, sleeveless leotards) so clip_pct reflects true cross-race excess clipping.
    """
    ba = np.array(body_im, dtype=np.uint8)[:, :, 3] > 32
    aa = np.array(app_im, dtype=np.uint8)[:, :, 3] > 32
    h, w = ba.shape

    if dst_sil is not None:
        ty0 = max(0, min(h - 1, int(round(dst_sil["yTop"] * h))))
        ty1 = max(ty0 + 4, min(h - 1, int(round(dst_sil["yBot"] * h))))
        th = max(8, ty1 - ty0)
        ba_torso = np.zeros_like(ba)
        for y in range(ty0, ty1 + 1):
            frac = (y / float(h) - dst_sil["yTop"]) / max(0.05, dst_sil["yBot"] - dst_sil["yTop"])
            dcx, dhw = sample_sil(dst_sil, frac)
            x_lo = max(0, int(math.floor((dcx - dhw) * w)) - 1)
            x_hi = min(w, int(math.ceil((dcx + dhw) * w)) + 2)
            ba_torso[y, x_lo:x_hi] = ba[y, x_lo:x_hi]
        ba = ba_torso
        by0, by1 = ty0, ty1
    else:
        bys_raw, _ = np.where(ba)
        if len(bys_raw) < 20:
            return {"clip_pct": 100.0, "raw_clip_pct": 100.0, "native_wr": 1.0, "cx_err": 1.0, "width_ratio": 0.0, "y_top_diff": 1.0}
        by0, by1 = int(bys_raw.min()), int(bys_raw.max())
        th = max(8, by1 - by0)

    bys, _ = np.where(ba)
    ays, _ = np.where(aa)
    if len(bys) < 20 or len(ays) < 20:
        return {"clip_pct": 100.0, "raw_clip_pct": 100.0, "native_wr": 1.0, "cx_err": 1.0, "width_ratio": 0.0, "y_top_diff": 1.0}

    ay0, ay1 = int(ays.min()), int(ays.max())
    top_frac = 0.28 if is_east else 0.16
    torso_band0 = by0 + int(round(th * top_frac))
    torso_band1 = by0 + int(round(th * 0.90))

    g_band0 = ay0 + int(round((ay1 - ay0) * 0.06))
    g_band1 = ay1 - int(round((ay1 - ay0) * 0.04))
    band0 = max(torso_band0, g_band0)
    band1 = min(torso_band1, g_band1)

    core0 = by0 + int(round(th * 0.36))
    core1 = by0 + int(round(th * 0.58))
    if ay0 > core0:
        band0 = min(band0, core0)
    if ay1 < core1:
        band1 = max(band1, core1)
    if band1 <= band0 + 2:
        band0, band1 = torso_band0, torso_band1

    body_in_band = 0
    clip_in_band = 0
    width_ratios = []
    cx_diffs = []
    for y in range(band0, band1 + 1):
        bx = np.where(ba[y])[0]
        if len(bx) < 3:
            continue
        ax = np.where(aa[y])[0]
        if len(ax) < 3:
            if core0 <= y <= core1 and (y < ay0 or y > ay1):
                body_in_band += len(bx)
                clip_in_band += len(bx)
            continue
        body_in_band += len(bx)
        outside = int(((bx < ax[0] - 1) | (bx > ax[-1] + 1)).sum())
        clip_in_band += outside
        bw = max(1.0, float(bx[-1] - bx[0]))
        aw = max(1.0, float(ax[-1] - ax[0]))
        width_ratios.append(aw / bw)
        # Bound asymmetric rear backpack / cape drape when measuring core torso centering
        c_ax0 = max(float(ax[0]), float(bx[0]) - 0.22 * bw) if ax[-1] >= bx[-1] - 1 else float(ax[0])
        c_ax1 = min(float(ax[-1]), float(bx[-1]) + 0.22 * bw) if ax[0] <= bx[0] + 1 else float(ax[-1])
        cx_diffs.append(((c_ax0 + c_ax1) * 0.5 - (bx[0] + bx[-1]) * 0.5) / w)

    raw_clip_pct = 100.0 * clip_in_band / max(1, body_in_band)
    eff_clip_pct = raw_clip_pct
    native_wr = 1.05
    if native_body_im is not None and raw_app_im is not None and src_sil is not None:
        nb = native_body_im.resize((w, h), Image.Resampling.LANCZOS) if native_body_im.size != (w, h) else native_body_im
        na = raw_app_im.resize((w, h), Image.Resampling.LANCZOS) if raw_app_im.size != (w, h) else raw_app_im
        nm = measure_fit(nb, na, src_sil, is_east=is_east)
        eff_clip_pct = max(0.0, raw_clip_pct - nm["raw_clip_pct"] * 0.95)
        if nm["width_ratio"] > 0.05:
            native_wr = nm["width_ratio"]

    med_wr = float(np.median(width_ratios)) if width_ratios else 0.0
    med_cx = float(np.median(cx_diffs)) if cx_diffs else 0.0
    y_top_diff = (ay0 - by0) / float(h)
    return {
        "clip_pct": round(eff_clip_pct, 2),
        "raw_clip_pct": round(raw_clip_pct, 2),
        "native_wr": round(native_wr, 3),
        "cx_err": round(med_cx, 4),
        "width_ratio": round(med_wr, 3),
        "y_top_diff": round(y_top_diff, 4),
    }


def make_contact_sheet(
    cells: list[tuple[str, Image.Image, Image.Image, dict[str, float]]],
    out_path: Path,
    title: str,
    cols: int = 3,
) -> None:
    cell_sz = 160
    pad = 8
    header_h = 34
    label_h = 34
    cell_w = cell_sz * 2 + 6
    cell_h = cell_sz + label_h
    rows = max(1, math.ceil(len(cells) / cols))
    W = pad + cols * (cell_w + pad)
    H = header_h + pad + rows * (cell_h + pad)

    canvas = Image.new("RGBA", (W, H), (28, 30, 36, 255))
    draw = ImageDraw.Draw(canvas)
    try:
        font = ImageFont.truetype("C:/Windows/Fonts/consola.ttf", 12)
        font_title = ImageFont.truetype("C:/Windows/Fonts/consolab.ttf", 16)
    except Exception:
        font = ImageFont.load_default()
        font_title = font

    draw.text((12, 8), title, fill=(240, 244, 250, 255), font=font_title)

    for idx, (label, img_s, img_e, m) in enumerate(cells):
        r = idx // cols
        c = idx % cols
        x0 = pad + c * (cell_w + pad)
        y0 = header_h + pad + r * (cell_h + pad)

        min_wr = min(0.88, m.get("native_wr", 1.0) * 0.88)
        flag = m["clip_pct"] > 6.5 or abs(m["cx_err"]) > 0.038 or m["width_ratio"] < min_wr or m["width_ratio"] > 1.70
        bg = (48, 34, 34, 255) if flag else (38, 42, 50, 255)
        border = (240, 95, 85, 255) if flag else (70, 78, 92, 255)
        draw.rectangle([x0, y0, x0 + cell_w, y0 + cell_h], fill=bg, outline=border, width=2 if flag else 1)

        s_res = img_s.resize((cell_sz, cell_sz), Image.Resampling.LANCZOS)
        e_res = img_e.resize((cell_sz, cell_sz), Image.Resampling.LANCZOS)
        canvas.alpha_composite(s_res, (x0 + 2, y0 + 2))
        canvas.alpha_composite(e_res, (x0 + cell_sz + 4, y0 + 2))

        t1 = label[:36]
        t2 = f"clip:{m['clip_pct']:.1f}% wr:{m['width_ratio']:.2f} cx:{m['cx_err']:+.3f}"
        draw.text((x0 + 6, y0 + cell_sz + 3), t1, fill=(235, 240, 248, 255), font=font)
        draw.text((x0 + 6, y0 + cell_sz + 18), t2, fill=(255, 165, 145, 255) if flag else (165, 215, 175, 255), font=font)

    canvas.convert("RGB").save(out_path, quality=92)


def resolve_tuning(
    tuning_db: dict[str, Any],
    apparel_def: str,
    src_race: str, src_bt: str,
    dst_race: str, dst_bt: str,
    direction: str,
) -> dict[str, float] | None:
    """Exact parity with ProfileDatabase.ResolveTuning (protects native src_race == dst_race wearers)."""
    is_native_race = bool(src_race and dst_race and src_race.lower() == dst_race.lower())
    app_map = tuning_db.get("apparel") or {}
    race_map = tuning_db.get("races") or {}

    entry = None
    if apparel_def and isinstance(app_map.get(apparel_def), dict):
        anode = app_map[apparel_def]
        tr_node = (anode.get("byTargetRace") or {}).get(dst_race)
        if isinstance(tr_node, dict):
            entry = (tr_node.get("bodyTypes") or {}).get(dst_bt) or tr_node.get("default")
        if entry is None and not is_native_race:
            entry = anode.get("default")

    if entry is None and not is_native_race and isinstance(race_map.get(dst_race), dict):
        rnode = race_map[dst_race]
        entry = (rnode.get("bodyTypes") or {}).get(dst_bt) or rnode.get("default")

    if not isinstance(entry, dict):
        return None

    out = {k: v for k, v in entry.items() if k in ("offsetX", "offsetY", "scaleX", "scaleY", "strength")}
    dsub = entry.get(direction)
    if isinstance(dsub, dict):
        for k in ("offsetX", "offsetY", "scaleX", "scaleY", "strength"):
            if k in dsub:
                out[k] = dsub[k]
    return out


def main() -> None:
    db = json.loads(PROFILE_JSON.read_text(encoding="utf8"))
    tuning_db = json.loads(TUNING_JSON.read_text(encoding="utf8")) if TUNING_JSON.is_file() else {}
    races = db["races"]
    body_pngs, app_pngs = resolve_race_assets(db)

    human_shirt_s = Image.open(app_pngs["Human"]["south"]).convert("RGBA")
    human_shirt_e = Image.open(app_pngs["Human"]["east"]).convert("RGBA")
    human_body_s = Image.open(body_pngs["Human"]["south"]).convert("RGBA").resize((192, 192), Image.Resampling.LANCZOS)
    human_body_e = Image.open(body_pngs["Human"]["east"]).convert("RGBA").resize((192, 192), Image.Resampling.LANCZOS)
    human_sil_f = races["Human"]["profiles"]["Female"]

    # --- Audit 1: All 42 races wearing Vanilla Human BasicShirt (Female) ---
    cells_a1 = []
    metrics_a1 = {}
    for dn, r in races.items():
        if dn not in body_pngs:
            continue
        bt = "Female" if dn == "Human" else r["adultBodyTypes"][0]
        dst_sil = r["profiles"][bt]
        bs = Image.open(body_pngs[dn]["south"]).convert("RGBA").resize((192, 192), Image.Resampling.LANCZOS)
        be = Image.open(body_pngs[dn]["east"]).convert("RGBA").resize((192, 192), Image.Resampling.LANCZOS)
        if dn == "Human" and bt == "Female":
            ws = human_shirt_s.resize((192, 192), Image.Resampling.LANCZOS)
            we = human_shirt_e.resize((192, 192), Image.Resampling.LANCZOS)
        else:
            ts = resolve_tuning(tuning_db, "Apparel_BasicShirt", "Human", "Female", dn, bt, "south")
            te = resolve_tuning(tuning_db, "Apparel_BasicShirt", "Human", "Female", dn, bt, "east")
            ws = warp_image_mesh(human_shirt_s, human_sil_f["south"], dst_sil["south"], 192, ts)
            we = warp_image_mesh(human_shirt_e, human_sil_f["east"], dst_sil["east"], 192, te)

        ms = measure_fit(bs, ws, dst_sil["south"], is_east=False, native_body_im=human_body_s, raw_app_im=human_shirt_s, src_sil=human_sil_f["south"])
        me = measure_fit(be, we, dst_sil["east"], is_east=True, native_body_im=human_body_e, raw_app_im=human_shirt_e, src_sil=human_sil_f["east"])
        m_comb = {
            "clip_pct": round(max(ms["clip_pct"], me["clip_pct"]), 2),
            "clip_s": ms["clip_pct"],
            "clip_e": me["clip_pct"],
            "cx_err": ms["cx_err"] if abs(ms["cx_err"]) >= abs(me["cx_err"]) else me["cx_err"],
            "width_ratio": ms["width_ratio"],
            "width_ratio_e": me["width_ratio"],
            "y_top_diff": ms["y_top_diff"],
        }
        metrics_a1[dn] = m_comb

        comp_s = bs.copy()
        comp_s.alpha_composite(ws)
        comp_e = be.copy()
        comp_e.alpha_composite(we)
        cells_a1.append((f"{dn} ({bt})", comp_s, comp_e, m_comb))

    make_contact_sheet(cells_a1[:21], OUT_DIR / "Audit1A_Races01to21_Wear_HumanShirt.png",
                       "Pre-Audit 1A: Races 01-21 Wearing Vanilla Human BasicShirt (South | East)", cols=3)
    make_contact_sheet(cells_a1[21:], OUT_DIR / "Audit1B_Races22to42_Wear_HumanShirt.png",
                       "Pre-Audit 1B: Races 22-42 Wearing Vanilla Human BasicShirt (South | East)", cols=3)

    # --- Audit 2: Vanilla Human (Female) wearing 1 representative torso garment from each HAR mod ---
    cells_a2 = []
    metrics_a2 = {}
    for dn, r in races.items():
        if dn == "Human" or dn not in app_pngs:
            continue
        bt = r["adultBodyTypes"][0]
        src_sil = r["profiles"][bt]
        adn = app_pngs[dn].get("defName", "")
        as_im = Image.open(app_pngs[dn]["south"]).convert("RGBA")
        ae_im = Image.open(app_pngs[dn]["east"]).convert("RGBA")
        src_bs = Image.open(body_pngs[dn]["south"]).convert("RGBA").resize((192, 192), Image.Resampling.LANCZOS) if dn in body_pngs else None
        src_be = Image.open(body_pngs[dn]["east"]).convert("RGBA").resize((192, 192), Image.Resampling.LANCZOS) if dn in body_pngs else None
        ts = resolve_tuning(tuning_db, adn, dn, bt, "Human", "Female", "south")
        te = resolve_tuning(tuning_db, adn, dn, bt, "Human", "Female", "east")
        ws = warp_image_mesh(as_im, src_sil["south"], human_sil_f["south"], 192, ts)
        we = warp_image_mesh(ae_im, src_sil["east"], human_sil_f["east"], 192, te)
        ms = measure_fit(human_body_s, ws, human_sil_f["south"], is_east=False, native_body_im=src_bs, raw_app_im=as_im, src_sil=src_sil["south"])
        me = measure_fit(human_body_e, we, human_sil_f["east"], is_east=True, native_body_im=src_be, raw_app_im=ae_im, src_sil=src_sil["east"])
        m_comb = {
            "clip_pct": round(max(ms["clip_pct"], me["clip_pct"]), 2),
            "clip_s": ms["clip_pct"],
            "clip_e": me["clip_pct"],
            "cx_err": ms["cx_err"] if abs(ms["cx_err"]) >= abs(me["cx_err"]) else me["cx_err"],
            "width_ratio": ms["width_ratio"],
            "width_ratio_e": me["width_ratio"],
            "y_top_diff": ms["y_top_diff"],
            "app_def": adn,
            "app_file": app_pngs[dn]["south"].name,
        }
        metrics_a2[dn] = m_comb
        comp_s = human_body_s.copy()
        comp_s.alpha_composite(ws)
        comp_e = human_body_e.copy()
        comp_e.alpha_composite(we)
        cells_a2.append((f"Human <- {dn}", comp_s, comp_e, m_comb))

    if cells_a2:
        mid = math.ceil(len(cells_a2) / 2)
        make_contact_sheet(cells_a2[:mid], OUT_DIR / "Audit2A_Human_Wear_HAR_Part1.png",
                           "Pre-Audit 2A: Vanilla Human Wearing HAR Apparel Part 1 (South | East)", cols=3)
        make_contact_sheet(cells_a2[mid:], OUT_DIR / "Audit2B_Human_Wear_HAR_Part2.png",
                           "Pre-Audit 2B: Vanilla Human Wearing HAR Apparel Part 2 (South | East)", cols=3)

    report = {
        "audit1_races_count": len(cells_a1),
        "audit2_har_apparel_count": len(cells_a2),
        "audit1_metrics": metrics_a1,
        "audit2_metrics": metrics_a2,
    }
    (OUT_DIR / "preaudit_metrics.json").write_text(json.dumps(report, indent=2, ensure_ascii=False), encoding="utf8")

    print(f"=== PRE-AUDIT SHEETS GENERATED ===")
    print(f"Audit 1 (All races wear HumanShirt): {len(cells_a1)} races")
    print(f"Audit 2 (Human wears HAR apparel)  : {len(cells_a2)} HAR races")
    print("\n--- Audit 1 Flagged Outliers (clip>5% or |cx|>0.035 or wr<0.9 or wr>1.65) ---")
    for dn, m in sorted(metrics_a1.items(), key=lambda kv: -kv[1]["clip_pct"]):
        if m["clip_pct"] > 5.0 or abs(m["cx_err"]) > 0.035 or m["width_ratio"] < 0.9 or m["width_ratio"] > 1.65:
            print(f"  [A1] {dn:28s} | clipS={m['clip_s']:5.1f}% clipE={m['clip_e']:5.1f}% wrS={m['width_ratio']:.2f} wrE={m['width_ratio_e']:.2f} cx={m['cx_err']:+.3f} yTop={m['y_top_diff']:+.3f}")
    print("\n--- Audit 2 Flagged Outliers (clip>5% or |cx|>0.035 or wr<0.9 or wr>1.65) ---")
    for dn, m in sorted(metrics_a2.items(), key=lambda kv: -kv[1]["clip_pct"]):
        if m["clip_pct"] > 5.0 or abs(m["cx_err"]) > 0.035 or m["width_ratio"] < 0.9 or m["width_ratio"] > 1.65:
            print(f"  [A2] {dn:28s} | clipS={m['clip_s']:5.1f}% clipE={m['clip_e']:5.1f}% wrS={m['width_ratio']:.2f} wrE={m['width_ratio_e']:.2f} cx={m['cx_err']:+.3f} def={m['app_def']}")


if __name__ == "__main__":
    main()
