"""Full-batch bidirectional mesh vertex deformation for Nivarian <-> MoeLotl.
1. Auto-discovers all adult torso apparel from both workshop mods (with fallback for upstream filename typos).
2. Precomputes 12 smooth full-canvas 128x128 piecewise-affine deformation fields (1 per body-pair x direction).
3. Warps all 78 outfits (474 PNGs + all color masks *m.png / *_m.png) with premultiplied alpha + RGB dilation.
4. Auto-generates conflict-free HAR XML patch (individualPaths + whiteApparelList + DLC MayRequire).
5. Assembles master overview contact sheets (总表) for rapid visual review.
"""
from __future__ import annotations
import hashlib, json, re, time, xml.etree.ElementTree as ET
from pathlib import Path
import numpy as np
from PIL import Image, ImageDraw
from scipy.ndimage import gaussian_filter1d, distance_transform_edt, map_coordinates
from scipy.interpolate import PchipInterpolator

ROOT = Path(__file__).resolve().parents[1]
NIV_MOD = Path(r"D:\Steam\steamapps\workshop\content\294100\3624805128")
MOE_MOD = Path(r"D:\Steam\steamapps\workshop\content\294100\3292351432")

DIRECTIONS = ("south", "east", "north")
N = 512
LANDMARKS = [0.0, 0.14, 0.30, 0.50, 0.72, 0.88, 1.0]

DLC_FOLDERS = {
    "Royalty": "Ludeon.RimWorld.Royalty",
    "Ideology": "Ludeon.RimWorld.Ideology",
    "Biotech": "Ludeon.RimWorld.Biotech",
    "Anomaly": "Ludeon.RimWorld.Anomaly",
    "Odyssey": "Ludeon.RimWorld.Odyssey",
}

SKIP_DEFS = {
    "Apparel_NivarianRespirator",      # Facewear mask (head-mounted)
    "Apparel_NivarianVacsuitChildren", # Child-only vacsuit
    "Axolotl_WarmWinterRobe",          # Child-only robe
}


def sha256_bytes(b: bytes) -> str:
    return hashlib.sha256(b).hexdigest()


def extract_silhouette(img: Image.Image, alpha_thresh: int = 80):
    im = np.asarray(img.resize((512, 512), Image.Resampling.BILINEAR))[:, :, 3] > alpha_thresh
    yy = np.nonzero(im.any(axis=1))[0]
    l = np.argmax(im[yy], axis=1) / 4.0
    r = (512 - np.argmax(im[yy, ::-1], axis=1)) / 4.0
    return (yy + 0.5) / 4.0, gaussian_filter1d(l, 3.0), gaussian_filter1d(r, 3.0)


def sample_lr(sil, y: float):
    return float(np.interp(y, sil[0], sil[1])), float(np.interp(y, sil[0], sil[2]))


def deduplicate_rows(candidates: list[float], min_gap: float = 1.2) -> list[float]:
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


def build_full_canvas_field(src_body: Image.Image, tar_body: Image.Image, direction: str, ease128: float = 0.4):
    """Precompute full 128x128 canvas deformation field (xy, inv_xy, field_stats) once per body pair + direction."""
    s_sil = extract_silhouette(src_body)
    t_sil = extract_silhouette(tar_body)

    s_lo, s_hi = float(s_sil[0][0]), float(s_sil[0][-1])
    t_lo, t_hi = float(t_sil[0][0]), float(t_sil[0][-1])
    s_h = s_hi - s_lo
    t_h = t_hi - t_lo

    lm = np.asarray(LANDMARKS, dtype=float)
    t_rows = t_lo + lm * t_h
    spline = PchipInterpolator(lm, t_rows)
    d0 = float(spline.derivative()(0.0)) / s_h
    d1 = float(spline.derivative()(1.0)) / s_h

    def map_y(sy: float) -> float:
        t = (sy - s_lo) / s_h
        if t < 0.0:
            avail_src = max(1.0, s_lo)
            avail_tar = max(1.0, float(t_rows[0]) - 0.5)
            slope_top = min(float(np.clip(d0, 0.55, 1.35)), avail_tar / avail_src)
            return float(t_rows[0]) + (sy - s_lo) * slope_top
        if t > 1.0:
            avail_src = max(1.0, 128.0 - s_hi)
            avail_tar = max(0.5, 127.5 - float(t_rows[-1]))
            slope_bot = min(float(np.clip(d1, 0.55, 1.35)), avail_tar / avail_src)
            return float(t_rows[-1]) + (sy - s_hi) * slope_bot
        return float(spline(t))

    raw_rows = list(np.r_[-12.0, np.arange(-8.0, 140.1, 2.5), 140.0, s_lo + lm * s_h])
    rows = deduplicate_rows([round(float(v), 4) for v in raw_rows], min_gap=1.2)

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
        s_outer = float(np.clip(np.sqrt(s_body * max(0.5, slope_y)), 0.72, 1.02))
        core_r = max(6.0, 0.58 * sw)

        z_dst = np.zeros_like(z_offsets)
        zero_i = int(np.where(z_offsets == 0)[0][0])
        for sign in (1, -1):
            cur_z = 0.0
            cur_zd = 0.0
            max_tar_span = (127.5 - tc) if sign == 1 else (tc - 0.5)
            max_src_span = (128.0 - sc) if sign == 1 else sc
            step_range = range(zero_i + 1, len(z_offsets)) if sign == 1 else range(zero_i - 1, -1, -1)
            for k in step_range:
                nxt_z = float(z_offsets[k])
                mid_abs = 0.5 * (abs(cur_z) + abs(nxt_z))
                u = float(np.clip((mid_abs - core_r) / 14.0, 0.0, 1.0))
                w = u * u * (3.0 - 2.0 * u)
                local_scale = s_body * (1.0 - w) + s_outer * w
                if mid_abs > core_r + 10.0:
                    rem_src = max(1.0, max_src_span - abs(cur_z))
                    rem_tar = max(0.5, max_tar_span - abs(cur_zd))
                    local_scale = min(local_scale, max(0.45, rem_tar / rem_src))
                cur_zd += (nxt_z - cur_z) * local_scale
                z_dst[k] = cur_zd
                cur_z = nxt_z

        src_grid.append(np.c_[sc + z_offsets, np.full_like(z_offsets, y)])
        dst_grid.append(np.c_[tc + z_dst, np.full_like(z_offsets, dy)])

    src = np.asarray(src_grid)
    dst = np.asarray(dst_grid)

    # Rasterize once for the full 512x512 canvas
    sh = (N, N)
    coord = np.full((*sh, 2), np.nan, np.float32)
    inv_coord = np.full((*sh, 2), np.nan, np.float32)
    min_j, max_aniso = 999.0, 0.0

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
                # Track quality inside canonical active canvas [16..112]
                if 16 <= s[:, 0].mean() <= 112 and 24 <= s[:, 1].mean() <= 126:
                    min_j = min(min_j, float(np.linalg.det(A)))
                    max_aniso = max(max_aniso, float(sing[0] / max(1e-6, sing[1])))
                raster_tri(s, d, coord)
                raster_tri(d, s, inv_coord)

    return coord, inv_coord, {"minJacobian": round(min_j, 4), "maxAnisotropy": round(max_aniso, 3)}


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


def resolve_dir_file(tex_root: Path, wgp: str, body: str, direction: str) -> Path | None:
    """Resolve apparel PNG with fallback for known upstream typos (e.g. missing _Thin or _Noerth)."""
    candidates = [
        tex_root / f"{wgp}_{body}_{direction}.png",
        tex_root / f"{wgp}_{direction}.png",
    ]
    if direction == "north":
        candidates.append(tex_root / f"{wgp}_{body}_Noerth.png")
    for c in candidates:
        if c.is_file():
            return c
    return None


def detect_may_require(xml_path: Path, td: ET.Element) -> str | None:
    mr = td.attrib.get("MayRequire")
    if mr:
        return mr
    parts = set(xml_path.parts)
    for folder, pkg in DLC_FOLDERS.items():
        if folder in parts:
            return pkg
    return None


def discover_apparel(mod_root: Path, xml_roots: list[Path], tex_roots: list[Path], default_body: str = "Thin"):
    items = {}
    for xr in xml_roots:
        for xp in sorted(xr.rglob("*.xml")):
            try:
                tree = ET.parse(xp)
            except Exception:
                continue
            for td in tree.getroot().findall(".//ThingDef"):
                dn_el = td.find("defName")
                if dn_el is None or not dn_el.text:
                    continue
                dn = dn_el.text.strip()
                if dn in SKIP_DEFS or dn in items:
                    continue
                app = td.find("apparel")
                if app is None:
                    continue
                wgp_el = app.find("wornGraphicPath")
                if wgp_el is None or not wgp_el.text or not wgp_el.text.strip():
                    continue
                wgp = wgp_el.text.strip().replace("\\", "/")
                label_el = td.find("label")
                label = label_el.text.strip() if (label_el is not None and label_el.text) else dn

                matched = None
                for tr in tex_roots:
                    # Must have body-type suffixed south AND east to qualify as torso apparel
                    p_s = tr / f"{wgp}_{default_body}_south.png"
                    p_e = tr / f"{wgp}_{default_body}_east.png"
                    p_n = resolve_dir_file(tr, wgp, default_body, "north")
                    if p_s.is_file() and p_e.is_file() and p_n is not None:
                        matched = {
                            "defName": dn,
                            "label": label,
                            "wornGraphicPath": wgp,
                            "texRoot": tr,
                            "sourceBody": default_body,
                            "mayRequire": detect_may_require(xp, td),
                            "dirFiles": {"south": p_s, "east": p_e, "north": p_n},
                        }
                        break
                if matched:
                    items[dn] = matched
    return [items[k] for k in sorted(items.keys())]


def generate_patch_xml(niv_items: list[dict], moe_items: list[dict], out_path: Path):
    def attr(mr: str | None) -> str:
        return f' MayRequire="{mr}"' if mr else ""

    niv_ind = "\n".join(
        f'          <li{attr(it["mayRequire"])}>\n'
        f'            <key>{it["defName"]}</key>\n'
        f'            <value>HACF/Nivarian/{it["wornGraphicPath"]}</value>\n'
        f'          </li>'
        for it in moe_items
    )
    niv_wl = "\n".join(
        f'          <li{attr(it["mayRequire"])}>{it["defName"]}</li>'
        for it in moe_items
    )
    moe_ind = "\n".join(
        f'          <li{attr(it["mayRequire"])}>\n'
        f'            <key>{it["defName"]}</key>\n'
        f'            <value>HACF/Axolotl/{it["wornGraphicPath"]}</value>\n'
        f'          </li>'
        for it in niv_items
    )
    moe_wl = "\n".join(
        f'          <li{attr(it["mayRequire"])}>{it["defName"]}</li>'
        for it in niv_items
    )

    xml_text = f"""<?xml version="1.0" encoding="utf-8"?>
<Patch>
  <!-- Auto-generated by Tools/batch_full.py: Nivarian ({len(moe_items)} MoeLotl outfits) <-> MoeLotl ({len(niv_items)} Nivarian outfits) -->
  <!-- Uses HAR individualPaths to stay 100% conflict-free with any pathPrefix mods -->
  <Operation Class="PatchOperationSequence">
    <operations>
      <li Class="PatchOperationConditional">
        <xpath>Defs/AlienRace.ThingDef_AlienRace[defName="NivarianRace_Pawn"]/alienRace</xpath>
        <nomatch Class="PatchOperationAdd">
          <xpath>Defs/AlienRace.ThingDef_AlienRace[defName="NivarianRace_Pawn"]</xpath>
          <value><alienRace /></value>
        </nomatch>
      </li>
      <li Class="PatchOperationConditional">
        <xpath>Defs/AlienRace.ThingDef_AlienRace[defName="NivarianRace_Pawn"]/alienRace/graphicPaths</xpath>
        <nomatch Class="PatchOperationAdd">
          <xpath>Defs/AlienRace.ThingDef_AlienRace[defName="NivarianRace_Pawn"]/alienRace</xpath>
          <value><graphicPaths /></value>
        </nomatch>
      </li>
      <li Class="PatchOperationConditional">
        <xpath>Defs/AlienRace.ThingDef_AlienRace[defName="NivarianRace_Pawn"]/alienRace/graphicPaths/apparel</xpath>
        <nomatch Class="PatchOperationAdd">
          <xpath>Defs/AlienRace.ThingDef_AlienRace[defName="NivarianRace_Pawn"]/alienRace/graphicPaths</xpath>
          <value><apparel /></value>
        </nomatch>
      </li>
      <li Class="PatchOperationConditional">
        <xpath>Defs/AlienRace.ThingDef_AlienRace[defName="NivarianRace_Pawn"]/alienRace/graphicPaths/apparel/individualPaths</xpath>
        <nomatch Class="PatchOperationAdd">
          <xpath>Defs/AlienRace.ThingDef_AlienRace[defName="NivarianRace_Pawn"]/alienRace/graphicPaths/apparel</xpath>
          <value><individualPaths /></value>
        </nomatch>
      </li>
      <li Class="PatchOperationAdd">
        <xpath>Defs/AlienRace.ThingDef_AlienRace[defName="NivarianRace_Pawn"]/alienRace/graphicPaths/apparel/individualPaths</xpath>
        <value>
{niv_ind}
        </value>
      </li>
      <li Class="PatchOperationConditional">
        <xpath>Defs/AlienRace.ThingDef_AlienRace[defName="NivarianRace_Pawn"]/alienRace/raceRestriction</xpath>
        <nomatch Class="PatchOperationAdd">
          <xpath>Defs/AlienRace.ThingDef_AlienRace[defName="NivarianRace_Pawn"]/alienRace</xpath>
          <value><raceRestriction /></value>
        </nomatch>
      </li>
      <li Class="PatchOperationConditional">
        <xpath>Defs/AlienRace.ThingDef_AlienRace[defName="NivarianRace_Pawn"]/alienRace/raceRestriction/whiteApparelList</xpath>
        <nomatch Class="PatchOperationAdd">
          <xpath>Defs/AlienRace.ThingDef_AlienRace[defName="NivarianRace_Pawn"]/alienRace/raceRestriction</xpath>
          <value><whiteApparelList /></value>
        </nomatch>
      </li>
      <li Class="PatchOperationAdd">
        <xpath>Defs/AlienRace.ThingDef_AlienRace[defName="NivarianRace_Pawn"]/alienRace/raceRestriction/whiteApparelList</xpath>
        <value>
{niv_wl}
        </value>
      </li>
    </operations>
  </Operation>

  <Operation Class="PatchOperationSequence">
    <operations>
      <li Class="PatchOperationConditional">
        <xpath>Defs/AlienRace.ThingDef_AlienRace[defName="Axolotl"]/alienRace/graphicPaths/apparel</xpath>
        <nomatch Class="PatchOperationAdd">
          <xpath>Defs/AlienRace.ThingDef_AlienRace[defName="Axolotl"]/alienRace/graphicPaths</xpath>
          <value><apparel /></value>
        </nomatch>
      </li>
      <li Class="PatchOperationConditional">
        <xpath>Defs/AlienRace.ThingDef_AlienRace[defName="Axolotl"]/alienRace/graphicPaths/apparel/individualPaths</xpath>
        <nomatch Class="PatchOperationAdd">
          <xpath>Defs/AlienRace.ThingDef_AlienRace[defName="Axolotl"]/alienRace/graphicPaths/apparel</xpath>
          <value><individualPaths /></value>
        </nomatch>
      </li>
      <li Class="PatchOperationAdd">
        <xpath>Defs/AlienRace.ThingDef_AlienRace[defName="Axolotl"]/alienRace/graphicPaths/apparel/individualPaths</xpath>
        <value>
{moe_ind}
        </value>
      </li>
      <li Class="PatchOperationConditional">
        <xpath>Defs/AlienRace.ThingDef_AlienRace[defName="Axolotl"]/alienRace/raceRestriction/whiteApparelList</xpath>
        <nomatch Class="PatchOperationAdd">
          <xpath>Defs/AlienRace.ThingDef_AlienRace[defName="Axolotl"]/alienRace/raceRestriction</xpath>
          <value><whiteApparelList /></value>
        </nomatch>
      </li>
      <li Class="PatchOperationAdd">
        <xpath>Defs/AlienRace.ThingDef_AlienRace[defName="Axolotl"]/alienRace/raceRestriction/whiteApparelList</xpath>
        <value>
{moe_wl}
        </value>
      </li>
    </operations>
  </Operation>
</Patch>
"""
    out_path.write_text(xml_text, "utf8")


def compose_thumb(body_img: Image.Image, head_img: Image.Image | None, head_dx: int, head_dy: int, app_path: Path, sz: int) -> Image.Image:
    canvas = Image.new("RGBA", (sz, sz), (40, 46, 54, 255))
    canvas.alpha_composite(body_img)
    app = Image.open(app_path).convert("RGBA").resize((sz, sz), Image.Resampling.LANCZOS)
    canvas.alpha_composite(app)
    if head_img is not None:
        shifted = Image.new("RGBA", (sz, sz), (0, 0, 0, 0))
        shifted.paste(head_img, (head_dx, head_dy))
        canvas.alpha_composite(shifted)
    return canvas


def prep_head(head_path: Path, sz: int, scale: float) -> Image.Image | None:
    if not head_path.is_file():
        return None
    h = Image.open(head_path).convert("RGBA").resize((sz, sz), Image.Resampling.LANCZOS)
    if abs(scale - 1.0) > 1e-3:
        nw = int(round(sz * scale))
        hs = h.resize((nw, nw), Image.Resampling.LANCZOS)
        tmp = Image.new("RGBA", (sz, sz), (0, 0, 0, 0))
        pad = (sz - nw) // 2
        tmp.alpha_composite(hs, (pad, pad))
        return tmp
    return h


def render_master_sheet(
    title: str,
    entries: list[tuple[str, Path, Path]],
    left_body_path: Path,
    right_body_path: Path,
    left_head_path: Path,
    right_head_path: Path,
    head_scale: float,
    left_head_off: tuple[float, float],
    right_head_off: tuple[float, float],
    pair_label: str,
    out_path: Path,
    cols: int = 5,
    sz: int = 148,
):
    rows = (len(entries) + cols - 1) // cols
    title_h = 38
    cell_label_h = 22
    pad = 8
    card_w = sz * 2 + 4
    card_h = sz + cell_label_h + 4
    total_w = pad + cols * (card_w + pad)
    total_h = title_h + pad + rows * (card_h + pad)

    sheet = Image.new("RGBA", (total_w, total_h), (24, 28, 34, 255))
    draw = ImageDraw.Draw(sheet)
    draw.text((14, 11), f"{title}   |   Each tile: {pair_label}   |   Total: {len(entries)}", fill=(235, 240, 245, 255))

    lb = Image.open(left_body_path).convert("RGBA").resize((sz, sz), Image.Resampling.LANCZOS)
    rb = Image.open(right_body_path).convert("RGBA").resize((sz, sz), Image.Resampling.LANCZOS)
    lh = prep_head(left_head_path, sz, head_scale)
    rh = prep_head(right_head_path, sz, head_scale)
    ldx, ldy = int(round(left_head_off[0] / 1.5 * sz)), int(round(-left_head_off[1] / 1.5 * sz))
    rdx, rdy = int(round(right_head_off[0] / 1.5 * sz)), int(round(-right_head_off[1] / 1.5 * sz))

    for idx, (short_name, lp, rp) in enumerate(entries):
        r, c = divmod(idx, cols)
        x0 = pad + c * (card_w + pad)
        y0 = title_h + pad + r * (card_h + pad)
        draw.rectangle([x0, y0, x0 + card_w - 1, y0 + card_h - 1], fill=(32, 37, 44, 255), outline=(65, 76, 90, 255))
        draw.text((x0 + 6, y0 + 4), f"{idx+1:02d}. {short_name[:30]}", fill=(215, 225, 235, 255))

        t1 = compose_thumb(lb, lh, ldx, ldy, lp, sz)
        t2 = compose_thumb(rb, rh, rdx, rdy, rp, sz)
        sheet.alpha_composite(t1, (x0 + 2, y0 + cell_label_h))
        sheet.alpha_composite(t2, (x0 + 2 + sz, y0 + cell_label_h))

    sheet.save(out_path)
    jpg_path = out_path.with_suffix('.jpg')
    sheet.convert('RGB').save(jpg_path, quality=88)
    print(f"[MASTER] Saved {out_path} ({sheet.size[0]}x{sheet.size[1]}, {len(entries)} outfits; jpg={jpg_path.stat().st_size//1024}KB)")


def main():
    t0 = time.time()
    niv_tex_roots = [
        NIV_MOD / "Content/Textures",
        NIV_MOD / "Content/ApparelConvenience/Textures",
        NIV_MOD / "Content/Military/Textures",
        NIV_MOD / "Content/MentalHarness/Textures",
        NIV_MOD / "Content/Draconiture/Textures",
        NIV_MOD / "1.7/Core/Textures",
    ]
    niv_items = discover_apparel(NIV_MOD, [NIV_MOD / "1.7"], niv_tex_roots, "Thin")
    moe_items = discover_apparel(MOE_MOD, [MOE_MOD / "1.6/Defs"], [MOE_MOD / "Textures"], "Thin")
    print(f"Discovered: {len(niv_items)} Nivarian adult outfits, {len(moe_items)} MoeLotl adult outfits.")

    # Precompute 12 full-canvas deformation fields
    fields = {}
    field_stats = {}
    pairs = [
        ("Nivarian", "Thin", "MoeLotl", "Thin"),
        ("MoeLotl", "Thin", "Nivarian", "Thin"),
        ("MoeLotl", "Thin", "Nivarian", "Female"),
        ("MoeLotl", "Thin", "Nivarian", "Hulk"),
    ]
    body_paths = {
        ("Nivarian", "Thin"): NIV_MOD / "Content/Textures/Nivarian/Race/Bodies/F/NivarianBodies_Thin_{d}.png",
        ("Nivarian", "Female"): NIV_MOD / "Content/Textures/Nivarian/Race/Bodies/F/NivarianBodies_Female_{d}.png",
        ("Nivarian", "Hulk"): NIV_MOD / "Content/Textures/Nivarian/Race/Bodies/F/NivarianBodies_Hulk_{d}.png",
        ("MoeLotl", "Thin"): MOE_MOD / "Textures/Axolotl_bodies/bodies/Naked_Thin_{d}.png",
    }

    for sr, sb, tr, tb in pairs:
        for d in DIRECTIONS:
            s_img = Image.open(str(body_paths[(sr, sb)]).format(d=d)).convert("RGBA")
            t_img = Image.open(str(body_paths[(tr, tb)]).format(d=d)).convert("RGBA")
            xy, inv_xy, st = build_full_canvas_field(s_img, t_img, d, ease128=0.4)
            fields[(sr, sb, tr, tb, d)] = (xy, inv_xy)
            field_stats[f"{sr}_{sb}_to_{tr}_{tb}_{d}"] = st
            print(f"[FIELD] {sr}:{sb} -> {tr}:{tb} ({d:5s}) | minJ={st['minJacobian']:.3f} maxAniso={st['maxAnisotropy']:.2f}")

    tex_out = ROOT / "1.7" / "Textures"
    tex_count = 0
    mask_count = 0
    anomalies = []

    def warp_item_set(items, sr, tr, tar_bodies, prefix):
        nonlocal tex_count, mask_count
        for it in items:
            sb = it["sourceBody"]
            for tb in tar_bodies:
                for d in DIRECTIONS:
                    xy, inv_xy = fields[(sr, sb, tr, tb, d)]
                    art_p = it["dirFiles"][d]
                    art = Image.open(art_p).convert("RGBA")
                    res = sample_image(art, xy, dilate=True)
                    out_p = tex_out / prefix / f"{it['wornGraphicPath']}_{tb}_{d}.png"
                    out_p.parent.mkdir(parents=True, exist_ok=True)
                    res.save(out_p)
                    tex_count += 1

                    # Quick clip check
                    a = np.asarray(art.resize((N, N), Image.Resampling.BILINEAR))[:, :, 3]
                    active = a > 100
                    valid = np.isfinite(inv_xy).all(axis=2) & (inv_xy.min(axis=2) >= 0) & (inv_xy.max(axis=2) < 128)
                    clip_frac = float((active & ~valid).sum() / max(1, active.sum()))
                    if clip_frac > 0.005:
                        anomalies.append(f"{it['defName']} -> {tr}({tb}) {d}: clip={clip_frac:.4f}")

                    # Warp masks if present
                    stem = str(art_p)[:-4]
                    for msuf in ("m", "_m"):
                        mp = Path(f"{stem}{msuf}.png")
                        if mp.is_file():
                            m_res = sample_image(Image.open(mp).convert("RGBA"), xy, dilate=False)
                            m_out = tex_out / prefix / f"{it['wornGraphicPath']}_{tb}_{d}{msuf}.png"
                            m_res.save(m_out)
                            mask_count += 1

    print("\nWarping Nivarian -> MoeLotl (Thin)...")
    warp_item_set(niv_items, "Nivarian", "MoeLotl", ["Thin"], "HACF/Axolotl")
    print("Warping MoeLotl -> Nivarian (Thin / Female / Hulk)...")
    warp_item_set(moe_items, "MoeLotl", "Nivarian", ["Thin", "Female", "Hulk"], "HACF/Nivarian")

    # Generate full HAR XML Patch
    patch_path = ROOT / "1.7" / "Patches" / "CrossFit_Nivarian_MoeLotl.xml"
    generate_patch_xml(niv_items, moe_items, patch_path)

    # Save JSON report
    rep_dir = ROOT / "QA" / "Overview"
    rep_dir.mkdir(parents=True, exist_ok=True)
    report = {
        "nivarian_to_moelotl_outfits": len(niv_items),
        "moelotl_to_nivarian_outfits": len(moe_items),
        "total_outfits": len(niv_items) + len(moe_items),
        "total_fitted_pngs": tex_count,
        "total_warped_masks": mask_count,
        "anomalies": anomalies,
        "field_stats": field_stats,
        "elapsed_sec": round(time.time() - t0, 2),
    }
    (rep_dir / "batch_report.json").write_text(json.dumps(report, indent=2, ensure_ascii=False), "utf8")

    # Render Master Overview Contact Sheets (总表)
    # 1) Nivarian -> MoeLotl (Thin): South + East per outfit
    e_n2m = [
        (
            it["defName"].replace("Apparel_Nivarian", "").replace("Nivarian_", ""),
            tex_out / "HACF/Axolotl" / f"{it['wornGraphicPath']}_Thin_south.png",
            tex_out / "HACF/Axolotl" / f"{it['wornGraphicPath']}_Thin_east.png",
        )
        for it in niv_items
    ]
    render_master_sheet(
        "MASTER 1: ALL Nivarian Apparel -> MoeLotl (Thin)",
        e_n2m,
        MOE_MOD / "Textures/Axolotl_bodies/bodies/Naked_Thin_south.png",
        MOE_MOD / "Textures/Axolotl_bodies/bodies/Naked_Thin_east.png",
        MOE_MOD / "Textures/Axolotl_bodies/heads/Axolotl_HeadType_1_south.png",
        MOE_MOD / "Textures/Axolotl_bodies/heads/Axolotl_HeadType_1_east.png",
        0.93,
        (0.0, 0.315),
        (0.0, 0.315),
        "SOUTH + EAST (Fitted)",
        rep_dir / "master1_niv_to_moe_all38.png",
        cols=5,
        sz=148,
    )

    # 2) MoeLotl -> Nivarian (Thin): South + East per outfit
    e_m2n_thin = [
        (
            it["defName"].replace("Axolotl_", ""),
            tex_out / "HACF/Nivarian" / f"{it['wornGraphicPath']}_Thin_south.png",
            tex_out / "HACF/Nivarian" / f"{it['wornGraphicPath']}_Thin_east.png",
        )
        for it in moe_items
    ]
    render_master_sheet(
        "MASTER 2: ALL MoeLotl Apparel -> Nivarian (Thin)",
        e_m2n_thin,
        NIV_MOD / "Content/Textures/Nivarian/Race/Bodies/F/NivarianBodies_Thin_south.png",
        NIV_MOD / "Content/Textures/Nivarian/Race/Bodies/F/NivarianBodies_Thin_east.png",
        NIV_MOD / "Content/Textures/Nivarian/Race/Heads/F/NivarianHeads_Unisex_south.png",
        NIV_MOD / "Content/Textures/Nivarian/Race/Heads/F/NivarianHeads_Unisex_east.png",
        1.0,
        (0.0, 0.34),
        (0.0, 0.33),
        "SOUTH + EAST (Fitted)",
        rep_dir / "master2_moe_to_niv_thin_all40.png",
        cols=5,
        sz=148,
    )

    # 3) MoeLotl -> Nivarian (Female + Hulk South side-by-side per outfit)
    e_m2n_fh = [
        (
            it["defName"].replace("Axolotl_", ""),
            tex_out / "HACF/Nivarian" / f"{it['wornGraphicPath']}_Female_south.png",
            tex_out / "HACF/Nivarian" / f"{it['wornGraphicPath']}_Hulk_south.png",
        )
        for it in moe_items
    ]
    render_master_sheet(
        "MASTER 3: ALL MoeLotl Apparel -> Nivarian (Female | Hulk)",
        e_m2n_fh,
        NIV_MOD / "Content/Textures/Nivarian/Race/Bodies/F/NivarianBodies_Female_south.png",
        NIV_MOD / "Content/Textures/Nivarian/Race/Bodies/F/NivarianBodies_Hulk_south.png",
        NIV_MOD / "Content/Textures/Nivarian/Race/Heads/F/NivarianHeads_Unisex_south.png",
        NIV_MOD / "Content/Textures/Nivarian/Race/Heads/F/NivarianHeads_Unisex_south.png",
        1.0,
        (0.0, 0.34),
        (0.0, 0.34),
        "FEMALE South | HULK South (Fitted)",
        rep_dir / "master3_moe_to_niv_female_hulk_all40.png",
        cols=5,
        sz=148,
    )

    print(f"\nALL DONE in {report['elapsed_sec']}s! Outfits={report['total_outfits']}, PNGs={tex_count}, Masks={mask_count}, Anomalies={len(anomalies)}")
    if anomalies:
        print("Anomalies:", anomalies[:10])


if __name__ == "__main__":
    main()
