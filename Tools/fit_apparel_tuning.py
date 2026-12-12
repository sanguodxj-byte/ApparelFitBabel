"""Offline static target-scoped apparel parameter optimizer for UniversalApparelCrossFit (Schema v3).

STRICT SCOPING POLICY:
- NEVER writes unscoped `apparel[def].default` overrides (which corrupt native wearers and untested race pairs).
- Writes ONLY target-scoped `apparel[def].byTargetRace[dstRace].bodyTypes[dstBt]` overrides when they
  genuinely improve anatomical torso coverage / alignment over the race-level baseline.
- Automatically skips all `skipDeform` non-torso items and skimpy/open-cutout garments where exposed skin is intentional.
- ZERO textures saved; NO runtime auto-sampling.
"""
from __future__ import annotations

import argparse
import json
import sys
from pathlib import Path
from typing import Any

from PIL import Image

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "Tools"))
import preaudit_all42 as pa
import audit_block as ab
import audit_all_apparel as aaa

# Intentional open-cutout / skimpy / open-lapel garments where bare chest or midriff skin is part of the art design
INTENTIONAL_CUTOUT_HINTS = (
    "lingerie", "bunny", "leotard", "bondage", "micro", "lewd", "erotic",
    "swim", "underwear", "revealing", "open", "cardigan", "bolero", "shrug",
    "apron", "vest", "corset", "bustier", "strap", "harness", "cape", "cloak",
    "shawl", "mantle",
)


def eval_dir(
    garment_im: Image.Image,
    body_im: Image.Image,
    src_sil: dict[str, Any],
    dst_sil: dict[str, Any],
    sx: float,
    sy: float,
    ox: float,
    oy: float,
    is_east: bool,
    native_body_im: Image.Image | None = None,
) -> tuple[float, dict[str, Any]]:
    t = {"scaleX": sx, "scaleY": sy, "offsetX": ox, "offsetY": oy, "strength": 1.0}
    warped = pa.warp_image_mesh(garment_im, src_sil, dst_sil, 144, t)
    m = pa.measure_fit(body_im, warped, dst_sil, is_east=is_east, native_body_im=native_body_im, raw_app_im=garment_im, src_sil=src_sil)
    clip = m["clip_pct"]
    cx = abs(m["cx_err"])
    wr = m["width_ratio"]
    target_min_wr = min(0.98, m.get("native_wr", 1.0) * 0.96)
    yt = abs(m["y_top_diff"])

    score = clip * 2.4 + cx * 95.0 + max(0.0, yt - 0.08) * 25.0
    if wr < target_min_wr:
        score += (target_min_wr - wr) * 55.0
    elif wr > 1.56:
        score += (wr - 1.56) * 38.0
    score += abs(sx - 1.0) * 5.5 + abs(sy - 1.0) * 6.5 + abs(ox) * 24.0 + abs(oy) * 26.0
    return score, m


def optimize_one(
    garment_im: Image.Image,
    body_im: Image.Image,
    src_sil: dict[str, Any],
    dst_sil: dict[str, Any],
    base_tuning: dict[str, float] | None,
    is_east: bool,
    native_body_im: Image.Image | None = None,
) -> tuple[dict[str, float] | None, dict[str, Any], float]:
    b144 = body_im.resize((144, 144), Image.Resampling.LANCZOS)
    nb144 = native_body_im.resize((144, 144), Image.Resampling.LANCZOS) if native_body_im is not None else None
    b_sx = (base_tuning or {}).get("scaleX", 1.0)
    b_sy = (base_tuning or {}).get("scaleY", 1.0)
    b_ox = (base_tuning or {}).get("offsetX", 0.0)
    b_oy = (base_tuning or {}).get("offsetY", 0.0)

    base_sc, base_m = eval_dir(garment_im, b144, src_sil, dst_sil, b_sx, b_sy, b_ox, b_oy, is_east, nb144)
    best_sc, best_m = base_sc, base_m
    best_p = (b_sx, b_sy, b_ox, b_oy)

    sx_grid = (0.86, 0.94, 1.0, 1.08, 1.16, 1.26, 1.38, 1.48)
    sy_grid = (0.94, 1.0, 1.06, 1.12)
    ox_grid = (-0.10, -0.07, -0.04, -0.02, 0.0, 0.02, 0.04, 0.07, 0.10) if is_east else (-0.02, 0.0, 0.02)
    oy_grid = (-0.025, 0.0, 0.025)

    for sx in sx_grid:
        for ox in ox_grid:
            sc, m = eval_dir(garment_im, b144, src_sil, dst_sil, sx, b_sy, ox, b_oy, is_east, nb144)
            if sc < best_sc:
                best_sc, best_m, best_p = sc, m, (sx, b_sy, ox, b_oy)

    bsx, bsy, box, boy = best_p
    for sy in sy_grid:
        for oy in oy_grid:
            sc, m = eval_dir(garment_im, b144, src_sil, dst_sil, bsx, sy, box, oy, is_east, nb144)
            if sc < best_sc:
                best_sc, best_m, best_p = sc, m, (bsx, sy, box, oy)

    bsx, bsy, box, boy = best_p
    for dsx in (-0.04, 0.0, 0.04):
        for dox in (-0.015, 0.0, 0.015):
            nsx = max(0.82, min(1.52, round(bsx + dsx, 3)))
            nox = max(-0.115, min(0.115, round(box + dox, 3)))
            sc, m = eval_dir(garment_im, b144, src_sil, dst_sil, nsx, bsy, nox, boy, is_east, nb144)
            if sc < best_sc:
                best_sc, best_m, best_p = sc, m, (nsx, bsy, nox, boy)

    improvement = base_sc - best_sc
    if improvement < 3.0:
        return None, base_m, 0.0

    sx, sy, ox, oy = best_p
    out: dict[str, float] = {}
    if abs(sx - 1.0) >= 0.02:
        out["scaleX"] = round(sx, 3)
    if abs(sy - 1.0) >= 0.02:
        out["scaleY"] = round(sy, 3)
    if abs(ox) >= 0.004:
        out["offsetX"] = round(ox, 3)
    if abs(oy) >= 0.004:
        out["offsetY"] = round(oy, 3)
    return (out or None), best_m, improvement


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--block", type=int, required=True, choices=sorted(ab.BLOCKS.keys()))
    ap.add_argument("--defs", default="", help="Comma-separated defNames to optimize")
    ap.add_argument("--auto-flagged", action="store_true", help="Optimize flagged closed-torso garments from manifest.json")
    ap.add_argument("--tag", default="fix1")
    args = ap.parse_args()

    block_races = ab.BLOCKS[args.block]
    db = json.loads(pa.PROFILE_JSON.read_text(encoding="utf8"))
    skip_set = set(db.get("skipDeform", []))
    tuning_db = json.loads(pa.TUNING_JSON.read_text(encoding="utf8")) if pa.TUNING_JSON.is_file() else {
        "schemaVersion": 3,
        "hierarchy": "apparel[def].byTargetRace[dstRace].bodyTypes[dstBt] > apparel[def].byTargetRace[dstRace].default > apparel[def].default > races[dstRace].bodyTypes[dstBt] > races[dstRace].default",
        "races": {},
        "apparel": {},
    }
    races = db["races"]
    pkg_map = ab.build_pkg_dir_map()

    if args.auto_flagged:
        mf_path = ROOT / "QA" / "AllHAR" / "FullApparel" / f"Block{args.block}" / "manifest.json"
        mf = json.loads(mf_path.read_text(encoding="utf8"))
        target_defs = []
        for x in mf:
            adn = x["defName"]
            if adn in skip_set:
                continue
            low = adn.lower()
            if any(k in low for k in INTENTIONAL_CUTOUT_HINTS):
                continue
            if x["clip_s"] > 50.0 and x["width_ratio"] < 0.70:
                continue
            if (
                x["clip_s"] > 6.5
                or x["clip_e"] > 7.5
                or abs(x["cx_err"]) > 0.032
                or x["width_ratio"] < 0.92
                or x["width_ratio"] > 1.70
            ):
                target_defs.append(adn)
    else:
        target_defs = [d.strip() for d in args.defs.split(",") if d.strip() and d.strip() not in skip_set]

    ref_races = list(dict.fromkeys(["Human", "Axolotl"] + block_races))
    branch_bodies = ab.resolve_branch_body_pngs(db, pkg_map, ref_races)
    t_human_s = Image.open(branch_bodies[("Human", "Female")]["south"]).convert("RGBA")
    t_human_e = Image.open(branch_bodies[("Human", "Female")]["east"]).convert("RGBA")
    t_axo_s = Image.open(branch_bodies[("Axolotl", "Thin")]["south"]).convert("RGBA")
    t_axo_e = Image.open(branch_bodies[("Axolotl", "Thin")]["east"]).convert("RGBA")

    all_items = {x["defName"]: x for x in aaa.resolve_all_block_apparel(db, pkg_map, block_races)}
    app_sec = tuning_db.setdefault("apparel", {})

    updated = 0
    for adn in target_defs:
        it = all_items.get(adn)
        if not it:
            print(f"[SKIP] {adn} not found in block {args.block}")
            continue
        sr, sbt = it["srcRace"], it["srcBt"]
        src_sil = races[sr]["profiles"][sbt]
        if sr == "Human":
            dr, dbt = "Axolotl", "Thin"
            bs, be = t_axo_s, t_axo_e
        else:
            dr, dbt = "Human", "Female"
            bs, be = t_human_s, t_human_e
        dst_sil = races[dr]["profiles"][dbt]

        # Evaluate starting from current race-level baseline (ignoring any previous apparel override for this pair)
        race_only_db = {"races": tuning_db.get("races", {}), "apparel": {}}
        base_ts = pa.resolve_tuning(race_only_db, adn, sr, sbt, dr, dbt, "south")
        base_te = pa.resolve_tuning(race_only_db, adn, sr, sbt, dr, dbt, "east")

        as_im = Image.open(it["south"]).convert("RGBA")
        ae_im = Image.open(it["east"]).convert("RGBA")
        src_bs = Image.open(branch_bodies[(sr, sbt)]["south"]).convert("RGBA") if (sr, sbt) in branch_bodies else None
        src_be = Image.open(branch_bodies[(sr, sbt)]["east"]).convert("RGBA") if (sr, sbt) in branch_bodies else None

        ps, ms, imp_s = optimize_one(as_im, bs, src_sil["south"], dst_sil["south"], base_ts, is_east=False, native_body_im=src_bs)
        pe, me, imp_e = optimize_one(ae_im, be, src_sil["east"], dst_sil["east"], base_te, is_east=True, native_body_im=src_be)

        if ps is not None or pe is not None:
            # Merge with race baseline when constructing explicit byTargetRace[dr].bodyTypes[dbt] override
            eff_s = dict(base_ts or {})
            if ps:
                eff_s.update(ps)
            node: dict[str, Any] = {k: round(float(v), 3) for k, v in eff_s.items() if not (k in ("scaleX", "scaleY", "strength") and abs(v - 1.0) < 0.015) and not (k in ("offsetX", "offsetY") and abs(v) < 0.003)}
            if pe is not None:
                eff_e = dict(base_te or {})
                eff_e.update(pe)
                clean_e = {k: round(float(v), 3) for k, v in eff_e.items() if not (k in ("scaleX", "scaleY", "strength") and abs(v - 1.0) < 0.015) and not (k in ("offsetX", "offsetY") and abs(v) < 0.003)}
                if clean_e:
                    node["east"] = clean_e
            elif base_te:
                clean_e = {k: round(float(v), 3) for k, v in base_te.items() if not (k in ("scaleX", "scaleY", "strength") and abs(v - 1.0) < 0.015) and not (k in ("offsetX", "offsetY") and abs(v) < 0.003)}
                if clean_e and clean_e != {k: v for k, v in node.items() if k != "east"}:
                    node["east"] = clean_e

            if node:
                anode = app_sec.setdefault(adn, {})
                anode.pop("default", None)  # Never retain unscoped apparel.default
                tr_map = anode.setdefault("byTargetRace", {})
                r_node = tr_map.setdefault(dr, {})
                bt_map = r_node.setdefault("bodyTypes", {})
                bt_map[dbt] = node
                updated += 1
                print(f"[OK] {adn:38s} ({dr}/{dbt}) -> cS={ms['clip_pct']:4.1f}% cE={me['clip_pct']:4.1f}% wr={ms['width_ratio']:.2f}/{me['width_ratio']:.2f} | {node}")
                continue

        print(f"[NOOP] {adn:38s} clean under race baseline (cS={ms['clip_pct']:4.1f}% cE={me['clip_pct']:4.1f}%)")

    pa.TUNING_JSON.write_text(json.dumps(tuning_db, indent=2, ensure_ascii=False) + "\n", encoding="utf8")
    print(f"\nUpdated {updated} target-scoped (byTargetRace) apparel overrides in {pa.TUNING_JSON}")


if __name__ == "__main__":
    main()
