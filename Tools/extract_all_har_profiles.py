"""Extract lightweight parametric anatomical-torso silhouette profiles for Vanilla Human + ALL local HAR races.

ZERO-TEXTURE POLICY:
This script NEVER copies, saves, or redistributes any upstream PNG texture.
It outputs ONLY compact numeric silhouette parameters (yTop, yBot, cx[25], hw[25], customDrawSize),
apparel->sourceRace ownership metadata, and non-torso skipDeform apparel lists into
Common/CrossFitProfiles/race_profiles.json.
"""
from __future__ import annotations

import json
import os
import re
import xml.etree.ElementTree as ET
from pathlib import Path
from typing import Any

import numpy as np
from PIL import Image

ROOT = Path(__file__).resolve().parents[1]
GAME = Path(r"D:\Steam\steamapps\common\RimWorld")
VANILLA_ROOT = Path(r"D:\rimmod\rimdevtools\RimWorld_Vanilla_Textures_1.6")
VANILLA_DLCS = ("Core", "Royalty", "Ideology", "Biotech", "Anomaly", "Odyssey")
VANILLA_TEX_ROOT = VANILLA_ROOT / "Core" / "textures"
WORKSHOP = Path(r"D:\Steam\steamapps\workshop\content\294100")
LOCAL_MODS = Path(r"D:\Steam\steamapps\common\RimWorld\Mods")

ADULT_BODY_TYPES = ("Thin", "Female", "Male", "Hulk", "Fat")
DIRS = ("south", "east", "north")
N_SAMPLES = 25

LEGLESS_BEAN_RACES = {
    "Human",
    "Ratkin",
    "Ratkin_Su",
    "Rabbie",
    "MNRace",
    "Alien_Cinder",
}

SKIP_WALK_DIRS = {
    "Languages", "Patches", "About", "Textures", "Sounds", "Source",
    "Assemblies", "Work", ".git", "obj", "bin", "QA", "Docs", "1.0", "1.1", "1.2", "1.3",
}

NON_TORSO_SUBSTRINGS = (
    "backpack", "backbag", "backbow", "headband", "headdress", "headwear",
    "headset", "headbond", "headcloth", "dollhead", "fengguan", "mianguan",
    "melonik", "eyepatch", "monocle", "respirator", "goggle", "glasses",
    "visor", "helmet", "tiara", "bandana", "muzzle", "gagball", "neckbell",
    "necklace", "choker", "pendant", "muffler", "quiver", "gunlink",
    "sandevistan", "targeter", "biomutationlance", "bandolier", "sachet",
    "grenade", "accumulator", "bandwidth", "autoloading", "tacticalassist",
    "magnifier", "m320", "korossa_apparel_law", "korossa_apparel_pf",
    "korossa_apparel_dragon", "har_ot_apparel_s_", "har_zc_shell_",
    "demigod_", "littletoy", "liitletoy", "buttplug", "gstring", "shibari",
    "milking", "shose", "stocking", "garter", "earring", "brooch",
    "talisman", "antler", "gustd", "childapp", "children", "childswim",
)

NON_TORSO_TOKENS = {
    "hat", "hats", "cap", "beret", "helm", "crown", "veil", "mask", "gag",
    "kamen", "horn", "horns", "halo", "hair", "hairpin", "ribbon", "scarf",
    "tie", "wing", "wings", "tail", "shield", "rpg", "launcher", "lance",
    "pouch", "gourd", "bottle", "booster", "ornament", "badge", "medal",
    "sticker", "card", "shoe", "shoes", "boot", "boots", "heel", "heels",
    "sock", "socks", "glove", "gloves", "paws", "thong", "bra", "bikini",
    "child", "baby", "kid",
}


def tokenize_identifier(text: str) -> set[str]:
    spaced = re.sub(r"([a-z0-9])([A-Z])", r"\1 \2", text)
    return {tok.lower() for tok in re.split(r"[^A-Za-z0-9]+", spaced) if tok}


def has_semantic_nontorso_name(def_name: str, wgp: str) -> bool:
    combined_low = f"{def_name} {wgp}".lower()
    if any(sub in combined_low for sub in NON_TORSO_SUBSTRINGS):
        return True
    tokens = tokenize_identifier(def_name) | tokenize_identifier(Path(wgp).name)
    return bool(tokens & NON_TORSO_TOKENS)


def parse_vec2(s: str | None, default=(1.0, 1.0)) -> list[float]:
    if not s:
        return [float(default[0]), float(default[1])]
    nums = re.findall(r"[-+]?\d*\.?\d+", s)
    if len(nums) >= 2:
        return [round(float(nums[0]), 4), round(float(nums[1]), 4)]
    if len(nums) == 1:
        v = round(float(nums[0]), 4)
        return [v, v]
    return [float(default[0]), float(default[1])]


def keep_largest_component(mask: np.ndarray) -> np.ndarray:
    """Keep only the largest 4-connected foreground component to strip stray pixels / detached artifacts."""
    h, w = mask.shape
    visited = np.zeros((h, w), dtype=bool)
    best_pixels: list[tuple[int, int]] = []
    ys, xs = np.where(mask)
    if len(ys) == 0:
        return mask
    for sy, sx in zip(ys.tolist(), xs.tolist()):
        if visited[sy, sx]:
            continue
        stack = [(sy, sx)]
        visited[sy, sx] = True
        comp = []
        while stack:
            cy, cx = stack.pop()
            comp.append((cy, cx))
            if cy > 0 and mask[cy - 1, cx] and not visited[cy - 1, cx]:
                visited[cy - 1, cx] = True; stack.append((cy - 1, cx))
            if cy + 1 < h and mask[cy + 1, cx] and not visited[cy + 1, cx]:
                visited[cy + 1, cx] = True; stack.append((cy + 1, cx))
            if cx > 0 and mask[cy, cx - 1] and not visited[cy, cx - 1]:
                visited[cy, cx - 1] = True; stack.append((cy, cx - 1))
            if cx + 1 < w and mask[cy, cx + 1] and not visited[cy, cx + 1]:
                visited[cy, cx + 1] = True; stack.append((cy, cx + 1))
        if len(comp) > len(best_pixels):
            best_pixels = comp
    out = np.zeros((h, w), dtype=bool)
    if best_pixels:
        by, bx = zip(*best_pixels)
        out[np.array(by), np.array(bx)] = True
    return out


def extract_branch_silhouettes(dmap: dict[str, Path], race_dn: str = "") -> dict[str, dict[str, Any]] | None:
    """Jointly extract synchronized 3-direction anatomical torso silhouettes [yTop..yBot].

    - Aligns legged HAR races' [yTop..yBot] to the collar-to-pelvis torso span (hip peak at frac=0.74,
      matching Vanilla Human legless torso anatomy) rather than ankle bottom.
    - Strips non-torso baked appendages such as Mincho_ThingDef's lower slime skirt puddle and
      Dragonian_Race's baked East/North dragon tail while preserving natural humanoid S-curve posture.
    """
    masks: dict[str, np.ndarray] = {}
    for d in DIRS:
        p = dmap.get(d)
        if p is None or not p.is_file():
            return None
        try:
            im = Image.open(p).convert("RGBA")
        except Exception:
            return None
        w, h = im.size
        if w < 32 or h < 32:
            return None
        alpha = keep_largest_component(np.array(im, dtype=np.uint8)[:, :, 3] > 24)
        if int(alpha.sum()) < 64:
            return None
        masks[d] = alpha

    ms = masks["south"]
    hs, ws = ms.shape
    ys, _ = np.where(ms)
    yt_raw, yb_raw = int(ys.min()), int(ys.max())
    raw_span = yb_raw - yt_raw
    if raw_span < 12:
        return None

    hw_row = np.zeros(hs, dtype=np.float64)
    cx_row = np.full(hs, 0.5, dtype=np.float64)
    leg_gaps = 0
    for y in range(yt_raw, yb_raw + 1):
        rx = np.where(ms[y])[0]
        if len(rx) >= 2:
            cx_row[y] = (rx[0] + rx[-1]) * 0.5 / ws
            hw_row[y] = max(1.0, (rx[-1] - rx[0]) * 0.5) / ws
            if (y - yt_raw) >= 0.46 * raw_span and (y - yt_raw) <= 0.96 * raw_span and (rx[-1] - rx[0]) >= 0.10 * ws:
                mx = int(round((rx[0] + rx[-1]) * 0.5))
                if not ms[y, max(0, mx - 1) : min(ws, mx + 2)].any():
                    leg_gaps += 1

    chest_slice = hw_row[yt_raw + int(0.12 * raw_span) : yt_raw + int(0.45 * raw_span) + 1]
    chest_hw = float(np.percentile(chest_slice, 75)) if len(chest_slice) > 0 else 0.10

    # Trim needle-thin neck spike at top (up to 10% of span)
    yt_px = yt_raw
    max_trim = yt_raw + int(0.10 * raw_span)
    while yt_px < max_trim and hw_row[yt_px] < 0.28 * chest_hw:
        yt_px += 1

    rem_span = yb_raw - yt_px
    max_low_hw = float(hw_row[yt_px + int(0.55 * rem_span) : yb_raw + 1].max()) if rem_span > 10 else chest_hw
    is_slime = (race_dn == "Mincho_ThingDef") or (max_low_hw > 1.85 * chest_hw and race_dn != "Human")

    if race_dn in LEGLESS_BEAN_RACES:
        is_bean = True
    elif is_slime:
        is_bean = False
    else:
        # Automatic geometric check for any unknown race: legless bean vs legged body
        s0_chk = yt_px + int(0.40 * rem_span)
        s1_chk = yt_px + int(0.84 * rem_span)
        hw_sm_chk = np.convolve(hw_row, np.ones(5) / 5.0, mode="same")
        y_hip_chk = s0_chk + int(np.argmax(hw_sm_chk[s0_chk : s1_chk + 1]))
        hip_frac_chk = (y_hip_chk - yt_px) / max(1.0, rem_span)
        hip_hw_chk = max(0.04, float(hw_sm_chk[y_hip_chk]))
        hw88_chk = float(np.median(hw_row[yt_px + int(0.84 * rem_span) : yt_px + int(0.92 * rem_span) + 1]))
        is_bean = (leg_gaps < 3) and (hip_frac_chk >= 0.645) and (hw88_chk >= 0.75 * hip_hw_chk)

    if is_slime:
        neck_slice = hw_row[yt_raw + int(0.04 * raw_span) : yt_raw + int(0.18 * raw_span) + 1]
        if len(neck_slice) > 2:
            yt_px = yt_raw + int(0.04 * raw_span) + int(np.argmin(neck_slice))
        yb_px = min(yb_raw, yt_px + max(20, int(round(3.15 * chest_hw * ws))))
    elif is_bean:
        yb_px = yb_raw
    else:
        hw_sm = np.convolve(hw_row, np.ones(5) / 5.0, mode="same")
        c0 = yt_px + int(0.16 * rem_span)
        c1 = yt_px + int(0.44 * rem_span)
        y_chest = c0 + int(np.argmax(hw_sm[c0 : c1 + 1])) if c1 > c0 else yt_px + int(0.28 * rem_span)
        w0 = max(y_chest + 1, yt_px + int(0.34 * rem_span))
        w1 = yt_px + int(0.56 * rem_span)
        y_waist = w0 + int(np.argmin(hw_sm[w0 : w1 + 1])) if w1 > w0 + 2 else yt_px + int(0.46 * rem_span)
        s0 = max(y_waist + 2, yt_px + int(0.48 * rem_span))
        s1 = yt_px + int(0.74 * rem_span)
        if s1 <= s0:
            s0 = yt_px + int(0.46 * rem_span)
            s1 = yt_px + int(0.74 * rem_span)
        y_hip = s0 + int(np.argmax(hw_sm[s0 : s1 + 1]))
        torso_span = int(round((y_hip - yt_px) / 0.77))
        t0 = min(yb_raw - 1, y_hip + max(2, int(0.05 * rem_span)))
        t1 = min(yb_raw, yt_px + int(0.78 * rem_span))
        if t1 > t0 + 2:
            y_pinch = t0 + int(np.argmin(hw_sm[t0 : t1 + 1]))
            if hw_sm[y_pinch] < 0.82 * hw_sm[y_hip]:
                torso_span = min(torso_span, y_pinch - yt_px)
        torso_span = max(int(0.66 * rem_span), min(int(0.84 * rem_span), torso_span))
        yb_px = min(yb_raw, yt_px + torso_span)

    yt_norm = yt_px / hs
    yb_norm = yb_px / hs

    out: dict[str, dict[str, Any]] = {}
    south_hw_ref = np.full(N_SAMPLES, chest_hw, dtype=np.float64)
    south_leg_hw_ref: np.ndarray | None = None
    south_cx_med = 0.5

    for d in DIRS:
        md = masks[d]
        hd, wd = md.shape
        yd_all = np.where(md)[0]
        raw_d_top = int(yd_all.min()) / hd
        d_ytop = max(yt_norm, min(yt_norm + 0.018, raw_d_top)) if d != "south" else yt_norm
        d_ybot = yb_norm

        y0_px = d_ytop * hd
        y1_px = d_ybot * hd
        span_px = max(8.0, y1_px - y0_px)
        band = max(1, int(round(span_px * 0.025)))

        xmin_a = np.zeros(N_SAMPLES, dtype=np.float64)
        xmax_a = np.zeros(N_SAMPLES, dtype=np.float64)
        valid = np.zeros(N_SAMPLES, dtype=bool)

        for i in range(N_SAMPLES):
            frac = i / (N_SAMPLES - 1)
            yc = int(round(y0_px + frac * span_px))
            r0 = max(0, yc - band)
            r1 = min(hd, yc + band + 1)
            rx = np.where(md[r0:r1, :].any(axis=0))[0]
            if len(rx) >= 2:
                xmin_a[i] = float(rx[0]) / wd
                xmax_a[i] = float(rx[-1]) / wd
                valid[i] = True

        if valid.sum() < 5:
            return None

        idx = np.arange(N_SAMPLES)
        xmin_a = np.interp(idx, idx[valid], xmin_a[valid])
        xmax_a = np.interp(idx, idx[valid], xmax_a[valid])

        if d == "south":
            cx_raw = 0.5 * (xmin_a + xmax_a)
            south_cx_med = float(np.median(cx_raw[3:11]))
            # Strip asymmetric baked appendages on south body textures (e.g. side-protruding tails/wings)
            # while preserving naturally symmetric wide/fat/curvy body silhouettes.
            if (not is_slime) and race_dn != "Human":
                for i in range(N_SAMPLES):
                    dl = max(0.0, south_cx_med - xmin_a[i])
                    dr = max(0.0, xmax_a[i] - south_cx_med)
                    if dl > dr * 1.35 + 0.015:
                        xmin_a[i] = south_cx_med - (dr * 1.15 + 0.010)
                    elif dr > dl * 1.35 + 0.015:
                        xmax_a[i] = south_cx_med + (dl * 1.15 + 0.010)
            cx_a = 0.5 * (xmin_a + xmax_a)
            hw_a = np.maximum(1.0 / wd, 0.5 * (xmax_a - xmin_a))
            if is_slime:
                cx_med = float(np.median(cx_a[2:11]))
                for i in range(N_SAMPLES):
                    if hw_a[i] > chest_hw * 1.10:
                        hw_a[i] = chest_hw * 1.08
                        cx_a[i] = cx_med
            elif not is_bean:
                hip_hw = float(np.max(hw_a[14:20]))
                for i in range(19, N_SAMPLES):
                    t_p = (i - 18) / (N_SAMPLES - 1 - 18)
                    min_p_hw = hip_hw * (1.0 - 0.24 * t_p)
                    hw_a[i] = max(min_p_hw, min(hip_hw * 1.04, hw_a[i]))
            south_hw_ref = hw_a.copy()
        elif d == "east":
            up_xmin = float(np.median(xmin_a[4:12]))
            up_xmax = float(np.median(xmax_a[4:12]))
            if is_slime:
                xmax_a[11:] = np.minimum(xmax_a[11:], up_xmax + 0.020)
                xmin_a[11:] = np.maximum(xmin_a[11:], up_xmin - 0.015)
            elif race_dn != "Human":
                # Strip rear (-X) baked tail overhangs relative to upper-back spine without
                # letting large front (+X) bust protrusions chop off the actual spine.
                spine_ref = float(np.percentile(xmin_a[4:13], 35))
                for i in range(N_SAMPLES):
                    min_allowed_back = spine_ref - max(0.085, south_hw_ref[i] * 0.65)
                    if xmin_a[i] < min_allowed_back:
                        xmin_a[i] = min_allowed_back
            cx_a = 0.5 * (xmin_a + xmax_a)
            hw_a = np.maximum(1.0 / wd, 0.5 * (xmax_a - xmin_a))
        else:
            up_cx = float(np.median(0.5 * (xmin_a[4:12] + xmax_a[4:12])))
            for i in range(N_SAMPLES):
                lim = south_hw_ref[i] * 1.06
                xmin_a[i] = max(xmin_a[i], up_cx - lim)
                xmax_a[i] = min(xmax_a[i], up_cx + lim)
            cx_a = 0.5 * (xmin_a + xmax_a)
            hw_a = np.maximum(1.0 / wd, 0.5 * (xmax_a - xmin_a))
            if not is_slime:
                for i in range(4, 17):
                    hw_a[i] = max(hw_a[i], south_hw_ref[i] * 0.98)

        if N_SAMPLES >= 5:
            # Prevent rounded bottom foot-tips on bean races (e.g. Ratkin east) from collapsing
            # hw[-1] to ~0.004, which otherwise causes extreme 3x bell-ballooning or hem pinch.
            if is_bean and d != "south":
                ref_lo_hw = float(np.median(hw_a[14:20]))
                min_tip_hw = max(0.035, ref_lo_hw * 0.68)
                for i in range(19, N_SAMPLES):
                    if hw_a[i] < min_tip_hw:
                        hw_a[i] = min_tip_hw
            cx_s = cx_a.copy()
            hw_s = hw_a.copy()
            cx_s[1:-1] = 0.25 * cx_a[:-2] + 0.5 * cx_a[1:-1] + 0.25 * cx_a[2:]
            hw_s[1:-1] = np.maximum(hw_a[1:-1] * 0.985, 0.25 * hw_a[:-2] + 0.5 * hw_a[1:-1] + 0.25 * hw_a[2:])
            cx_a, hw_a = cx_s, hw_s

        d_out: dict[str, Any] = {
            "yTop": round(d_ytop, 4),
            "yBot": round(d_ybot, 4),
            "cx": [round(float(v), 4) for v in cx_a],
            "hw": [round(float(v), 4) for v in hw_a],
        }

        # Extract lower-leg silhouette [yBot..yFoot] for legged races so socks, boots,
        # stockings, and leg-rings align cleanly across legged-to-legged cross-fits.
        if (not is_bean) and (not is_slime):
            d_yfoot = float(yd_all.max()) / hd
            if d_yfoot > d_ybot + 0.04:
                n_leg = 9
                ly0 = d_ybot * hd
                ly1 = d_yfoot * hd
                lspan = max(4.0, ly1 - ly0)
                lband = max(1, int(round(lspan * 0.04)))
                lxmin = np.zeros(n_leg, dtype=np.float64)
                lxmax = np.zeros(n_leg, dtype=np.float64)
                lvalid = np.zeros(n_leg, dtype=bool)
                for li in range(n_leg):
                    lf = li / (n_leg - 1)
                    lyc = int(round(ly0 + lf * lspan))
                    r0 = max(0, lyc - lband)
                    r1 = min(hd, lyc + lband + 1)
                    rx = np.where(md[r0:r1, :].any(axis=0))[0]
                    if len(rx) >= 2:
                        lxmin[li] = float(rx[0]) / wd
                        lxmax[li] = float(rx[-1]) / wd
                        lvalid[li] = True
                if lvalid.sum() >= 3:
                    lidx = np.arange(n_leg)
                    lxmin = np.interp(lidx, lidx[lvalid], lxmin[lvalid])
                    lxmax = np.interp(lidx, lidx[lvalid], lxmax[lvalid])
                    # Strip baked appendages from lower-leg silhouettes (e.g. Dragonian baked East/North dragon tail)
                    if d == "south":
                        if race_dn != "Human":
                            for li in range(n_leg):
                                dl = max(0.0, south_cx_med - lxmin[li])
                                dr = max(0.0, lxmax[li] - south_cx_med)
                                if dl > dr * 1.35 + 0.015:
                                    lxmin[li] = south_cx_med - (dr * 1.15 + 0.010)
                                elif dr > dl * 1.35 + 0.015:
                                    lxmax[li] = south_cx_med + (dl * 1.15 + 0.010)
                    elif d == "east":
                        leg_ref = south_leg_hw_ref if south_leg_hw_ref is not None else np.full(n_leg, float(south_hw_ref[-1]))
                        torso_bot_hw = max(0.04, float(hw_a[-1]))
                        for li in range(n_leg):
                            max_leg_depth = min(2.0 * float(leg_ref[li]) * 0.98, 2.0 * torso_bot_hw * 1.18)
                            if lxmax[li] - lxmin[li] > max_leg_depth:
                                # RimWorld east faces +X; baked tails protrude to the rear (-X), so trim from lxmin
                                lxmin[li] = lxmax[li] - max_leg_depth
                    else:
                        leg_ref = south_leg_hw_ref if south_leg_hw_ref is not None else np.full(n_leg, float(south_hw_ref[-1]))
                        leg_up_cx = float(np.median(cx_a[4:12]))
                        for li in range(n_leg):
                            lim = float(leg_ref[li]) * 1.06
                            lxmin[li] = max(lxmin[li], leg_up_cx - lim)
                            lxmax[li] = min(lxmax[li], leg_up_cx + lim)
                    lcx = 0.5 * (lxmin + lxmax)
                    lhw = np.maximum(0.015, 0.5 * (lxmax - lxmin))
                    # Anchor index 0 continuously to torso bottom (yBot)
                    lcx[0] = float(cx_a[-1])
                    lhw[0] = float(hw_a[-1])
                    # Mild 3-tap smoothing on interior leg samples
                    lcx_s = lcx.copy()
                    lhw_s = lhw.copy()
                    lcx_s[1:-1] = 0.25 * lcx[:-2] + 0.5 * lcx[1:-1] + 0.25 * lcx[2:]
                    lhw_s[1:-1] = 0.25 * lhw[:-2] + 0.5 * lhw[1:-1] + 0.25 * lhw[2:]
                    if d == "south":
                        south_leg_hw_ref = lhw_s.copy()
                    d_out["yFoot"] = round(d_yfoot, 4)
                    d_out["legCx"] = [round(float(v), 4) for v in lcx_s]
                    d_out["legHw"] = [round(float(v), 4) for v in lhw_s]

        out[d] = d_out

    return out


def collect_texture_roots(mod_dir: Path) -> list[Path]:
    """Return ordered Texture roots (newest RimWorld version first)."""
    preferred = [
        mod_dir / "1.7" / "Core" / "Textures",
        mod_dir / "1.7" / "Textures",
        mod_dir / "1.6" / "Core" / "Textures",
        mod_dir / "1.6" / "Textures",
        mod_dir / "1.5" / "Core" / "Textures",
        mod_dir / "1.5" / "Textures",
        mod_dir / "1.4" / "Textures",
        mod_dir / "Common" / "Textures",
        mod_dir / "Contents" / "Textures",
        mod_dir / "Content" / "Textures",
        mod_dir / "Textures",
    ]
    roots = [p for p in preferred if p.is_dir()]
    for p in sorted(mod_dir.glob("*/Textures")):
        if p.is_dir() and p not in roots:
            roots.append(p)
    for pat in ("*/Textures", "*/*/Textures", "*/*/*/Textures"):
        for p in sorted(mod_dir.glob(pat)):
            if p.is_dir() and p not in roots and "Languages" not in p.parts:
                roots.append(p)
    return roots


def resolve_tex_dirs(tex_roots: list[Path], rel_path: str) -> dict[str, Path] | None:
    if not rel_path:
        return None
    rel_clean = rel_path.strip().replace("\\", "/").lstrip("/")
    for r in tex_roots:
        found = {}
        for d in DIRS:
            for candidate_name in (
                f"{rel_clean}_{d}.png",
                f"{rel_clean.lower()}_{d}.png",
                f"{rel_clean}_{d.capitalize()}.png",
            ):
                cand = r / candidate_name
                if cand.is_file():
                    found[d] = cand
                    break
        if len(found) == 3:
            return found
    return None


def find_fallback_body_dirs(tex_roots: list[Path], bt: str) -> dict[str, Path] | None:
    """Fallback scan inside mod's own texture roots for Naked_{bt}_{dir}.png."""
    target_south = f"naked_{bt.lower()}_south.png"
    for r in tex_roots:
        if r == VANILLA_TEX_ROOT or not r.is_dir():
            continue
        for dirpath, _, filenames in os.walk(r):
            fn_map = {fn.lower(): fn for fn in filenames}
            if target_south in fn_map:
                e_name = fn_map.get(f"naked_{bt.lower()}_east.png")
                n_name = fn_map.get(f"naked_{bt.lower()}_north.png")
                if e_name and n_name:
                    dp = Path(dirpath)
                    return {
                        "south": dp / fn_map[target_south],
                        "east": dp / e_name,
                        "north": dp / n_name,
                    }
    return None


def extract_body_paths_from_el(el: ET.Element) -> tuple[str | None, dict[str, str]]:
    """Extract default body path and per-BodyType overrides from <graphicPaths>/<body>."""
    gp = el.find(".//graphicPaths")
    if gp is None:
        return None, {}
    body_el = gp.find("body")
    if body_el is None:
        return None, {}

    default_path = None
    if body_el.text and body_el.text.strip():
        default_path = body_el.text.strip()
    elif body_el.findtext("path"):
        default_path = body_el.findtext("path").strip()

    bt_paths: dict[str, str] = {}
    for bt_el in body_el.findall(".//BodyType"):
        bt_name = bt_el.attrib.get("For", "").strip()
        if not bt_name:
            continue
        p = bt_el.findtext("path") or (bt_el.text if bt_el.text else "")
        p = p.strip()
        if p and bt_name not in bt_paths:
            bt_paths[bt_name] = p

    return default_path, bt_paths


def check_nontorso_geometry(
    dmap: dict[str, Path],
    owner_profile: dict[str, Any],
    used_bt: str,
) -> tuple[bool, str]:
    """Inspect worn PNG pixel coverage relative to owner race's anatomical torso silhouette."""
    bt_prof = owner_profile["profiles"].get(used_bt) or next(iter(owner_profile["profiles"].values()))
    s_sil = bt_prof["south"]
    e_sil = bt_prof["east"]

    try:
        s_im = Image.open(dmap["south"]).convert("RGBA")
        e_im = Image.open(dmap["east"]).convert("RGBA")
    except Exception:
        return False, ""

    sa = np.array(s_im, dtype=np.uint8)[:, :, 3] > 24
    ea = np.array(e_im, dtype=np.uint8)[:, :, 3] > 24
    sh, sw = sa.shape
    eh, ew = ea.shape

    sys_px, sxs_px = np.where(sa)
    eys_px, exs_px = np.where(ea)
    if len(sys_px) < 24 and len(eys_px) < 24:
        return True, "blank_texture"
    if len(sys_px) < 16:
        return True, "empty_south"

    ay0 = float(sys_px.min()) / sh
    ay1 = float(sys_px.max()) / sh
    ax0 = float(sxs_px.min()) / sw
    ax1 = float(sxs_px.max()) / sw

    yt = float(s_sil["yTop"])
    yb = float(s_sil["yBot"])
    th = max(0.10, yb - yt)

    # 1. Pure headgear / face / neck collar sitting above chest
    if ay1 <= yt + 0.25 * th:
        return True, "head_neck_zone"

    # 2. Pure lower-body skirt / shorts / pants / belt / shoes starting below bust/mid-waist
    if ay0 >= yt + 0.54 * th:
        return True, "lower_body_zone"

    # 3. Tiny prop / badge / pouch / sticker / floating halo covering < 11% of torso box area
    cx_med = float(np.median(s_sil["cx"]))
    hw_med = max(0.05, float(np.median(s_sil["hw"])))
    ty0 = max(0, int(round(yt * sh)))
    ty1 = min(sh, int(round(yb * sh)))
    tx0 = max(0, int(round((cx_med - hw_med * 1.05) * sw)))
    tx1 = min(sw, int(round((cx_med + hw_med * 1.05) * sw)))
    torso_box_area = max(1, (ty1 - ty0) * (tx1 - tx0))
    torso_cov = float(sa[ty0:ty1, tx0:tx1].sum()) / torso_box_area
    if torso_cov < 0.11:
        return True, "tiny_or_detached_south"

    # 4. Back-mounted weapon / booster / floating pack in East view (almost zero overlap on East torso core)
    if len(eys_px) >= 16:
        e_cx_med = float(np.median(e_sil["cx"]))
        e_hw_med = max(0.04, float(np.median(e_sil["hw"])))
        ety0 = max(0, int(round((yt + 0.16 * th) * eh)))
        ety1 = min(eh, int(round((yt + 0.78 * th) * eh)))
        etx0 = max(0, int(round((e_cx_med - e_hw_med * 0.75) * ew)))
        etx1 = min(ew, int(round((e_cx_med + e_hw_med * 0.90) * ew)))
        e_core_area = max(1, (ety1 - ety0) * (etx1 - etx0))
        e_cov = float(ea[ety0:ety1, etx0:etx1].sum()) / e_core_area
        if e_cov < 0.09:
            return True, "detached_east_backprop"

    return False, ""


def scan_xml_apparel_records(xml_files: list[Path]) -> dict[str, dict[str, Any]]:
    """Parse ThingDef apparel records with XML ParentName inheritance for layers & bodyPartGroups."""
    by_name: dict[str, dict[str, Any]] = {}
    concrete: dict[str, dict[str, Any]] = {}

    for xp in xml_files:
        try:
            txt = xp.read_text(encoding="utf8", errors="ignore")
        except Exception:
            continue
        if "<apparel" not in txt and "<wornGraphicPath>" not in txt and "<bodyPartGroups>" not in txt:
            continue
        try:
            rt = ET.fromstring(txt)
        except Exception:
            continue
        for td in rt.findall(".//ThingDef"):
            dn = (td.findtext("defName") or "").strip()
            nm = (td.attrib.get("Name") or "").strip()
            parent = (td.attrib.get("ParentName") or "").strip()
            is_abs = td.attrib.get("Abstract", "").strip().lower() == "true"
            app = td.find("apparel")
            if app is None:
                if nm and parent and nm not in by_name:
                    by_name[nm] = {"ParentName": parent, "wgp": "", "layers": [], "bpgs": []}
                continue
            wgp = (app.findtext("wornGraphicPath") or "").strip()
            layers = [li.text.strip() for li in app.findall("layers/li") if li.text and li.text.strip()]
            bpgs = [li.text.strip() for li in app.findall("bodyPartGroups/li") if li.text and li.text.strip()]
            dev_stage = (app.findtext("developmentalStageFilter") or "").strip()
            rec = {
                "defName": dn,
                "Name": nm,
                "ParentName": parent,
                "wgp": wgp,
                "layers": layers,
                "bpgs": bpgs,
                "devStage": dev_stage,
            }
            if nm and nm not in by_name:
                by_name[nm] = rec
            if dn and not is_abs and dn not in concrete:
                concrete[dn] = rec

    resolved: dict[str, dict[str, Any]] = {}
    for dn, rec in concrete.items():
        wgp = rec["wgp"]
        layers = list(rec["layers"])
        bpgs = list(rec["bpgs"])
        dev_stage = rec.get("devStage", "")
        p = rec["ParentName"]
        seen: set[str] = set()
        while p and p not in seen:
            seen.add(p)
            pr = by_name.get(p)
            if not pr:
                break
            if not wgp and pr.get("wgp"):
                wgp = pr["wgp"]
            if not layers and pr.get("layers"):
                layers = list(pr["layers"])
            if not bpgs and pr.get("bpgs"):
                bpgs = list(pr["bpgs"])
            if not dev_stage and pr.get("devStage"):
                dev_stage = pr["devStage"]
            p = pr.get("ParentName", "")

        if not wgp:
            continue
        # Skip pure Overhead / EyeCover headgear from apparelOwner entirely
        if layers and all(l in ("Overhead", "EyeCover") for l in layers):
            continue
        resolved[dn] = {
            "defName": dn,
            "wgp": wgp,
            "layers": layers,
            "bpgs": bpgs,
            "devStage": dev_stage,
            "parentChain": sorted(seen),
        }
    return resolved


def classify_apparel_skip(
    app_rec: dict[str, Any],
    owner_profile: dict[str, Any],
    tex_roots: list[Path],
) -> tuple[bool, str]:
    """Determine if an apparel Def should skip 16x24 torso mesh deformation."""
    dn = app_rec["defName"]
    wgp = app_rec["wgp"]
    layers = app_rec["layers"]
    bpgs = app_rec["bpgs"]

    if layers and not any(l in ("OnSkin", "Middle", "Shell") for l in layers):
        return True, f"non_torso_layer:{','.join(layers)}"

    if layers and "Overhead" in layers:
        return True, f"includes_overhead:{','.join(layers)}"

    dev_stage = app_rec.get("devStage", "")
    if dev_stage and "Adult" not in dev_stage:
        return True, f"non_adult:{dev_stage}"

    if bpgs and "Torso" not in bpgs:
        return True, f"no_torso_bpg:{','.join(bpgs)}"

    for pc in app_rec.get("parentChain", []):
        pcl = pc.lower()
        if any(k in pcl for k in ("helmet", "hatmakeable", "headgear", "packbase", "utilitybase")):
            return True, f"parent:{pc}"

    if has_semantic_nontorso_name(dn, wgp):
        return True, "semantic_name"

    o_bts = owner_profile["adultBodyTypes"]
    bt_order = [b for b in ("Female", "Thin", "Male", "Hulk", "Fat") if b in o_bts] or list(o_bts)
    for bt in bt_order:
        for rel in (f"{wgp}_{bt}", wgp):
            dmap = resolve_tex_dirs(tex_roots, rel)
            if dmap:
                is_skip, reason = check_nontorso_geometry(dmap, owner_profile, bt)
                if is_skip:
                    return True, f"geom:{reason}"
                return False, ""

    return False, ""


def scan_mod_races_and_apparel(mod_dir: Path) -> tuple[list[dict], dict[str, dict[str, Any]], str, str]:
    about = mod_dir / "About" / "About.xml"
    if not about.is_file():
        return [], {}, "", ""
    try:
        ab_rt = ET.parse(about).getroot()
        mod_name = (ab_rt.findtext("name") or mod_dir.name).strip()
        pkg_id = (ab_rt.findtext("packageId") or "").strip().lower()
    except Exception:
        mod_name, pkg_id = mod_dir.name, ""

    xml_files: list[Path] = []
    for dirpath, dirnames, filenames in os.walk(mod_dir, followlinks=False):
        dirnames[:] = [d for d in dirnames if d not in SKIP_WALK_DIRS and not (Path(dirpath) / d).is_symlink()]
        for fn in filenames:
            if fn.lower().endswith(".xml"):
                xml_files.append(Path(dirpath) / fn)

    def ver_rank(p: Path) -> int:
        parts = set(p.relative_to(mod_dir).parts)
        for idx, v in enumerate(("1.7", "1.6", "1.5", "1.4", "Common")):
            if v in parts:
                return idx
        return 10

    xml_files.sort(key=ver_rank)

    by_name: dict[str, dict] = {}
    concrete: dict[str, dict] = {}

    for xp in xml_files:
        try:
            txt = xp.read_text(encoding="utf8", errors="ignore")
        except Exception:
            continue
        if "AlienRace.ThingDef_AlienRace" not in txt:
            continue
        try:
            rt = ET.fromstring(txt)
        except Exception:
            continue

        for el in rt.findall(".//AlienRace.ThingDef_AlienRace"):
            dn = (el.findtext("defName") or "").strip()
            nm = (el.attrib.get("Name") or "").strip()
            parent = (el.attrib.get("ParentName") or "").strip()
            is_abs = el.attrib.get("Abstract", "").strip().lower() == "true"
            bts = [li.text.strip() for li in el.findall(".//bodyTypes/li") if li.text and li.text.strip()]
            def_bp, bt_bps = extract_body_paths_from_el(el)
            draw_sz = el.findtext(".//customDrawSize")
            label = (el.findtext("label") or dn or nm).strip()

            rec = {
                "defName": dn,
                "Name": nm,
                "ParentName": parent,
                "label": label,
                "bodyTypes": bts,
                "adultGraphics": [e.get("For") for e in el.findall(
                    ".//graphicPaths/body//Age[@For='HumanlikeAdult']//BodyType")
                    if e.get("For") in bt_bps and not e.get("MayRequire")],
                "defaultBodyPath": def_bp,
                "btBodyPaths": bt_bps,
                "customDrawSize": draw_sz,
            }
            if nm and nm not in by_name:
                by_name[nm] = rec
            if dn and not is_abs and dn not in concrete:
                concrete[dn] = rec

    apparel_records = scan_xml_apparel_records(xml_files) if concrete else {}

    resolved_races = []
    for dn, rec in concrete.items():
        bts = list(rec["bodyTypes"])
        def_bp = rec["defaultBodyPath"]
        bt_bps = dict(rec["btBodyPaths"])
        draw_sz = rec["customDrawSize"]
        p = rec["ParentName"]
        seen = set()
        while p and p not in seen:
            seen.add(p)
            pr = by_name.get(p)
            if not pr:
                break
            if not bts and pr["bodyTypes"]:
                bts = list(pr["bodyTypes"])
            if not def_bp and pr["defaultBodyPath"]:
                def_bp = pr["defaultBodyPath"]
            for k, v in pr["btBodyPaths"].items():
                bt_bps.setdefault(k, v)
            if not draw_sz and pr["customDrawSize"]:
                draw_sz = pr["customDrawSize"]
            p = pr["ParentName"]

        if any(k in dn.lower() for k in ("mech", "turret", "drone")):
            continue

        resolved_races.append({
            "defName": dn,
            "label": rec["label"],
            "bodyTypes": bts,
            "adultGraphics": rec.get("adultGraphics", []),
            "defaultBodyPath": def_bp,
            "btBodyPaths": bt_bps,
            "customDrawSize": parse_vec2(draw_sz, (1.0, 1.0)),
        })

    return resolved_races, apparel_records, mod_name, pkg_id


def extract_vanilla_human() -> tuple[dict[str, Any], dict[str, dict[str, Any]], list[str], list[Path]]:
    tex_roots = [VANILLA_ROOT / d / "textures" for d in VANILLA_DLCS if (VANILLA_ROOT / d / "textures").is_dir()]
    if (GAME / "Data" / "Core" / "Textures").is_dir():
        tex_roots.append(GAME / "Data" / "Core" / "Textures")

    bt_profiles = {}
    for bt in ADULT_BODY_TYPES:
        dmap = resolve_tex_dirs(tex_roots, f"things/pawn/humanlike/bodies/naked_{bt.lower()}")
        if not dmap:
            dmap = resolve_tex_dirs(tex_roots, f"Things/Pawn/Humanlike/Bodies/Naked_{bt}")
        if not dmap:
            continue
        dirs_data = extract_branch_silhouettes(dmap, "Human")
        if dirs_data:
            bt_profiles[bt] = dirs_data

    vanilla_xmls: list[Path] = []
    vanilla_pkgs: list[str] = []
    data_dir = GAME / "Data"
    if data_dir.is_dir():
        for dlc_dir in sorted(data_dir.iterdir()):
            if not dlc_dir.is_dir():
                continue
            about = dlc_dir / "About" / "About.xml"
            if about.is_file():
                try:
                    pkg = (ET.parse(about).getroot().findtext("packageId") or "").strip().lower()
                    if pkg:
                        vanilla_pkgs.append(pkg)
                except Exception:
                    pass
            defs_dir = dlc_dir / "Defs"
            if defs_dir.is_dir():
                vanilla_xmls.extend(sorted(defs_dir.rglob("*.xml")))

    vanilla_app_records = scan_xml_apparel_records(vanilla_xmls)

    if "ludeon.rimworld" not in vanilla_pkgs:
        vanilla_pkgs.insert(0, "ludeon.rimworld")

    profile = {
        "defName": "Human",
        "label": "Human (Vanilla)",
        "packageId": "ludeon.rimworld",
        "modName": "RimWorld Core",
        "customDrawSize": [1.0, 1.0],
        "adultBodyTypes": list(bt_profiles.keys()),
        "profiles": bt_profiles,
    }
    return profile, vanilla_app_records, vanilla_pkgs, tex_roots


def main() -> None:
    races_db: dict[str, dict[str, Any]] = {}
    apparel_owner: dict[str, str] = {}
    skip_deform: dict[str, str] = {}  # defName -> reason
    pkg_to_race: dict[str, str] = {}

    # 1. Vanilla Human + Official DLCs
    human_prof, human_app_recs, human_pkgs, human_tex_roots = extract_vanilla_human()
    races_db["Human"] = human_prof
    for pkg in human_pkgs:
        pkg_to_race[pkg] = "Human"
    for adn, arec in sorted(human_app_recs.items()):
        apparel_owner[adn] = "Human"
        is_skip, reason = classify_apparel_skip(arec, human_prof, human_tex_roots)
        if is_skip:
            skip_deform[adn] = reason

    # 2. Scan Workshop + LocalMods
    mod_dirs: list[tuple[str, Path]] = []
    if WORKSHOP.is_dir():
        for p in sorted(WORKSHOP.iterdir()):
            if p.is_dir() and not p.is_symlink():
                mod_dirs.append(("Workshop", p))
    if LOCAL_MODS.is_dir():
        for p in sorted(LOCAL_MODS.iterdir()):
            if p.is_dir() and not p.is_symlink():
                mod_dirs.append(("LocalMods", p))

    skipped_races = []
    pending_cross_mod_apparel: list[tuple[dict[str, dict[str, Any]], list[Path], str]] = []

    for _src_label, mdir in mod_dirs:
        races, app_recs, mod_name, pkg_id = scan_mod_races_and_apparel(mdir)
        if not races:
            continue
        tex_roots = collect_texture_roots(mdir) + [VANILLA_TEX_ROOT]

        primary_race_for_mod = None
        for r in races:
            dn = r["defName"]
            if dn in races_db:
                continue

            # HAR mods may use race-owned BodyTypeDefs outside the vanilla five.
            adult_bts = [bt for bt in r["bodyTypes"]
                         if bt in ADULT_BODY_TYPES or
                         (not re.search(r"baby|child|infant|juvenile|toddler",bt,re.I)
                          and (bt in r["btBodyPaths"] or
                               (r["defaultBodyPath"] or "").endswith("_"+bt)))]
            for bt in r.get("adultGraphics", []):
                if bt not in adult_bts: adult_bts.append(bt)
            if not adult_bts:
                adult_bts = ["Female", "Thin"]

            bt_profiles: dict[str, dict[str, Any]] = {}
            for bt in adult_bts:
                cand_paths = []
                if bt in r["btBodyPaths"]:
                    cand_paths.append(r["btBodyPaths"][bt])
                if r["defaultBodyPath"]:
                    bp = r["defaultBodyPath"]
                    if bp.endswith("/"):
                        cand_paths.append(f"{bp}Naked_{bt}")
                    else:
                        cand_paths.append(bp)
                        cand_paths.append(f"{bp}_{bt}")
                        cand_paths.append(re.sub(r"_(Thin|Female|Male|Hulk|Fat)$", f"_{bt}", bp))

                dmap = None
                for cp in cand_paths:
                    dmap = resolve_tex_dirs(tex_roots, cp)
                    if dmap:
                        break
                if not dmap:
                    dmap = find_fallback_body_dirs(tex_roots, bt)
                if not dmap:
                    continue

                dirs_data = extract_branch_silhouettes(dmap, dn)
                if dirs_data:
                    bt_profiles[bt] = dirs_data

            if not bt_profiles:
                fallback_parent = None
                dl = dn.lower()
                if "ling" in dl and "Kiiro_Race" in races_db:
                    fallback_parent = "Kiiro_Race"
                elif "milira" in dl and "Milira_Race" in races_db:
                    fallback_parent = "Milira_Race"
                elif "epona" in dl and "Alien_Epona" in races_db:
                    fallback_parent = "Alien_Epona"
                if fallback_parent:
                    bt_profiles = races_db[fallback_parent]["profiles"]
                else:
                    skipped_races.append({"defName": dn, "mod": mod_name, "reason": "no_body_textures_resolved"})
                    continue

            races_db[dn] = {
                "defName": dn,
                "label": r["label"],
                "packageId": pkg_id,
                "modName": mod_name,
                "customDrawSize": r["customDrawSize"],
                "adultBodyTypes": list(bt_profiles.keys()),
                "profiles": bt_profiles,
            }
            if primary_race_for_mod is None:
                primary_race_for_mod = dn

        if primary_race_for_mod:
            mod_race_names = [r["defName"] for r in races if r["defName"] in races_db]
            for preferred in ("Alien_Epona", "Milira_Race", "Ratkin", "HAR_Silkiera", "Yuran_Race"):
                if preferred in mod_race_names:
                    primary_race_for_mod = preferred
                    break
            if pkg_id:
                pkg_to_race.setdefault(pkg_id, primary_race_for_mod)
            pending_cross_mod_apparel.append((app_recs, tex_roots, primary_race_for_mod))

    for app_recs, tex_roots, primary_race in pending_cross_mod_apparel:
        for adn, arec in sorted(app_recs.items()):
            owner_dn = "Alien_Destrier" if ("destrier" in adn.lower() and "Alien_Destrier" in races_db) else primary_race
            if adn not in apparel_owner:
                # A multi-race package can distribute a garment exclusively for a sibling.
                siblings = [r for r in races_db.values() if r["packageId"]==races_db[owner_dn]["packageId"]]
                if len(siblings)>1:
                    matches = [r["defName"] for r in siblings if any(
                        resolve_tex_dirs(tex_roots, arec["wgp"]+"_"+bt) for bt in r["adultBodyTypes"])]
                    if len(matches)==1: owner_dn=matches[0]
                apparel_owner[adn] = owner_dn
                is_skip, reason = classify_apparel_skip(arec, races_db[owner_dn], tex_roots)
                if is_skip:
                    skip_deform[adn] = reason

    out_dir = ROOT / "Common" / "CrossFitProfiles"
    out_dir.mkdir(parents=True, exist_ok=True)
    out_file = out_dir / "race_profiles.json"

    skip_list = sorted(skip_deform.keys())
    payload = {
        "schemaVersion": 2,
        "zeroTextureMode": True,
        "sampleCount": N_SAMPLES,
        "raceCount": len(races_db),
        "apparelOwnerCount": len(apparel_owner),
        "skipDeformCount": len(skip_list),
        "pkgToRace": pkg_to_race,
        "apparelOwner": apparel_owner,
        "skipDeform": skip_list,
        "races": races_db,
    }
    out_file.write_text(json.dumps(payload, ensure_ascii=False, separators=(",", ":")), encoding="utf8")

    qa_dir = ROOT / "QA" / "AllHAR"
    qa_dir.mkdir(parents=True, exist_ok=True)
    report = {
        "extracted_races": len(races_db),
        "mapped_apparel_defs": len(apparel_owner),
        "skip_deform_defs": len(skip_list),
        "torso_deform_defs": len(apparel_owner) - len(skip_list),
        "profile_json_bytes": out_file.stat().st_size,
        "races": [
            {
                "defName": r["defName"],
                "modName": r["modName"],
                "packageId": r["packageId"],
                "adultBodyTypes": r["adultBodyTypes"],
                "customDrawSize": r["customDrawSize"],
                "southTorsoSpan": [
                    r["profiles"][r["adultBodyTypes"][0]]["south"]["yTop"],
                    r["profiles"][r["adultBodyTypes"][0]]["south"]["yBot"],
                ],
            }
            for r in races_db.values()
        ],
        "skip_deform_reasons": skip_deform,
        "skipped": skipped_races,
    }
    (qa_dir / "extraction_report.json").write_text(json.dumps(report, indent=2, ensure_ascii=False), encoding="utf8")

    print(f"=== EXTRACTION COMPLETE (ZERO TEXTURES SAVED) ===")
    print(f"Races extracted : {len(races_db)}")
    print(f"Apparel mapped  : {len(apparel_owner)} ({len(apparel_owner) - len(skip_list)} torso deform, {len(skip_list)} skipDeform)")
    print(f"Profile DB size : {out_file.stat().st_size / 1024:.1f} KB ({out_file})")
    print(f"Skipped races   : {len(skipped_races)}")
    for r in races_db.values():
        bt0 = r["adultBodyTypes"][0]
        sp = r["profiles"][bt0]["south"]
        print(f"  [OK] {r['defName']:28s} | torso={sp['yTop']:.3f}..{sp['yBot']:.3f} | bts={str(r['adultBodyTypes']):30s} | draw={r['customDrawSize']}")


if __name__ == "__main__":
    main()
