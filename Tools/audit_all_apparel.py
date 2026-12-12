"""Full per-garment visual audit contact sheet generator for UniversalApparelCrossFit (Schema v3).

Generates numbered 24-cell (4x6) contact sheets covering EVERY torso-deformable apparel Def
(including Vanilla Core + all DLCs and all local HAR mods, excluding non-torso skipDeform items) under:
  QA/AllHAR/FullApparel/Block<N>/Page_<PP>.png

Also supports verifying a specific subset of tuned apparel Defs:
  python Tools/audit_all_apparel.py --block 1 --defs DefA,DefB --tag fix1
"""
from __future__ import annotations

import argparse
import json
import math
import sys
from pathlib import Path
from typing import Any

import numpy as np
from PIL import Image, ImageDraw, ImageFont

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "Tools"))
import preaudit_all42 as pa
import audit_block as ab


def resolve_all_block_apparel(
    db: dict[str, Any], pkg_map: dict[str, Path], race_names: list[str]
) -> list[dict[str, Any]]:
    """Resolve ALL torso-deformable apparel Defs owned by race_names (delegating to audit_block's XML+skipDeform resolver)."""
    return ab.resolve_apparel_defs_with_textures(db, pkg_map, race_names)


def classify_severity(m: dict[str, Any]) -> str:
    clip_max = max(m["clip_s"], m["clip_e"])
    min_wr_red = min(0.88, m.get("native_wr", 1.0) * 0.86)
    min_wr_yel = min(0.94, m.get("native_wr", 1.0) * 0.92)
    if clip_max > 8.0 or abs(m["cx_err"]) > 0.040 or m["width_ratio"] < min_wr_red or m["width_ratio"] > 1.75:
        return "red"
    if clip_max > 5.5 or abs(m["cx_err"]) > 0.025 or m["width_ratio"] < min_wr_yel or m["width_ratio"] > 1.62:
        return "yellow"
    return "green"


def render_page(
    cells: list[tuple[int, str, Image.Image, Image.Image, dict[str, Any]]],
    out_path: Path,
    title: str,
    cols: int = 4,
) -> None:
    sz = 144
    cell_w = sz * 2 + 12
    cell_h = sz + 42
    pad = 8
    header_h = 34
    rows = max(1, math.ceil(len(cells) / cols))
    W = cols * cell_w + (cols + 1) * pad
    H = header_h + rows * cell_h + (rows + 1) * pad

    canvas = Image.new("RGB", (W, H), (22, 24, 28))
    draw = ImageDraw.Draw(canvas)
    try:
        font_h = ImageFont.truetype("arial.ttf", 16)
        font_l = ImageFont.truetype("arial.ttf", 11)
    except Exception:
        font_h = ImageFont.load_default()
        font_l = ImageFont.load_default()

    draw.text((pad, 8), title, fill=(235, 240, 250), font=font_h)

    for i, (idx, label, cs, ce, m) in enumerate(cells):
        r, c = divmod(i, cols)
        x0 = pad + c * (cell_w + pad)
        y0 = header_h + pad + r * (cell_h + pad)
        sev = classify_severity(m)
        if sev == "red":
            bcol = (220, 75, 75)
        elif sev == "yellow":
            bcol = (225, 175, 55)
        else:
            bcol = (70, 145, 95)

        draw.rectangle([x0, y0, x0 + cell_w - 1, y0 + cell_h - 1], fill=(38, 41, 48), outline=bcol, width=2)
        bg = Image.new("RGBA", (sz, sz), (55, 60, 68, 255))
        s_img = Image.alpha_composite(bg, cs.resize((sz, sz), Image.Resampling.LANCZOS)).convert("RGB")
        e_img = Image.alpha_composite(bg, ce.resize((sz, sz), Image.Resampling.LANCZOS)).convert("RGB")
        canvas.paste(s_img, (x0 + 4, y0 + 4))
        canvas.paste(e_img, (x0 + 8 + sz, y0 + 4))

        line1 = f"#{idx:03d} {label[:34]}"
        line2 = f"cS:{m['clip_s']:.1f}% cE:{m['clip_e']:.1f}% wr:{m['width_ratio']:.2f}/{m['width_ratio_e']:.2f} cx:{m['cx_err']:+.3f}"
        if m.get("has_override"):
            line2 += " [T]"
        draw.text((x0 + 5, y0 + sz + 7), line1, fill=(240, 242, 248), font=font_l)
        draw.text((x0 + 5, y0 + sz + 22), line2, fill=(185, 200, 215), font=font_l)

    out_path.parent.mkdir(parents=True, exist_ok=True)
    canvas.save(out_path, optimize=True)


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--block", type=int, required=True, choices=sorted(ab.BLOCKS.keys()))
    ap.add_argument("--per-page", type=int, default=24)
    ap.add_argument("--defs", default="", help="Comma-separated defNames to render only a verification sheet")
    ap.add_argument("--tag", default="", help="Optional suffix for verification sheet")
    args = ap.parse_args()

    block_races = ab.BLOCKS[args.block]
    out_dir = ROOT / "QA" / "AllHAR" / "FullApparel" / f"Block{args.block}"
    out_dir.mkdir(parents=True, exist_ok=True)

    if not args.defs:
        # Clean stale Page_*.png from previous runs with different page counts
        for old_p in out_dir.glob("Page_*.png"):
            old_p.unlink(missing_ok=True)

    db = json.loads(pa.PROFILE_JSON.read_text(encoding="utf8"))
    tuning_db = json.loads(pa.TUNING_JSON.read_text(encoding="utf8")) if pa.TUNING_JSON.is_file() else {}
    races = db["races"]
    pkg_map = ab.build_pkg_dir_map()

    ref_races = list(dict.fromkeys(["Human", "Axolotl"] + block_races))
    branch_bodies = ab.resolve_branch_body_pngs(db, pkg_map, ref_races)

    t_human_s = Image.open(branch_bodies[("Human", "Female")]["south"]).convert("RGBA").resize((192, 192), Image.Resampling.LANCZOS)
    t_human_e = Image.open(branch_bodies[("Human", "Female")]["east"]).convert("RGBA").resize((192, 192), Image.Resampling.LANCZOS)
    t_axo_s = Image.open(branch_bodies[("Axolotl", "Thin")]["south"]).convert("RGBA").resize((192, 192), Image.Resampling.LANCZOS)
    t_axo_e = Image.open(branch_bodies[("Axolotl", "Thin")]["east"]).convert("RGBA").resize((192, 192), Image.Resampling.LANCZOS)

    all_items = resolve_all_block_apparel(db, pkg_map, block_races)
    filter_defs = {d.strip() for d in args.defs.split(",") if d.strip()} if args.defs else None
    if filter_defs is not None:
        all_items = [x for x in all_items if x["defName"] in filter_defs]

    rendered_cells = []
    manifest = []
    idx = 0
    app_tunings = tuning_db.get("apparel", {})
    for it in all_items:
        adn = it["defName"]
        sr, sbt = it["srcRace"], it["srcBt"]
        src_sil = races[sr]["profiles"][sbt]
        if sr == "Human":
            dr, dbt = "Axolotl", "Thin"
            bs, be = t_axo_s, t_axo_e
        else:
            dr, dbt = "Human", "Female"
            bs, be = t_human_s, t_human_e
        dst_sil = races[dr]["profiles"][dbt]

        as_im = Image.open(it["south"]).convert("RGBA")
        ae_im = Image.open(it["east"]).convert("RGBA")
        if np.array(as_im)[:, :, 3].max() < 20 and np.array(ae_im)[:, :, 3].max() < 20:
            continue

        idx += 1
        src_bs = Image.open(branch_bodies[(sr, sbt)]["south"]).convert("RGBA") if (sr, sbt) in branch_bodies else None
        src_be = Image.open(branch_bodies[(sr, sbt)]["east"]).convert("RGBA") if (sr, sbt) in branch_bodies else None
        ts = pa.resolve_tuning(tuning_db, adn, sr, sbt, dr, dbt, "south")
        te = pa.resolve_tuning(tuning_db, adn, sr, sbt, dr, dbt, "east")
        ws = pa.warp_image_mesh(as_im, src_sil["south"], dst_sil["south"], 192, ts)
        we = pa.warp_image_mesh(ae_im, src_sil["east"], dst_sil["east"], 192, te)
        ms = pa.measure_fit(bs, ws, dst_sil["south"], is_east=False, native_body_im=src_bs, raw_app_im=as_im, src_sil=src_sil["south"])
        me = pa.measure_fit(be, we, dst_sil["east"], is_east=True, native_body_im=src_be, raw_app_im=ae_im, src_sil=src_sil["east"])

        has_ov = bool(
            adn in app_tunings
            and dr in (app_tunings[adn].get("byTargetRace") or {})
        )
        m = {
            "idx": idx,
            "defName": adn,
            "src": f"{sr}/{sbt}",
            "dst": f"{dr}/{dbt}",
            "clip_s": ms["clip_pct"],
            "clip_e": me["clip_pct"],
            "native_wr": ms["native_wr"],
            "cx_err": ms["cx_err"] if abs(ms["cx_err"]) >= abs(me["cx_err"]) else me["cx_err"],
            "width_ratio": ms["width_ratio"],
            "width_ratio_e": me["width_ratio"],
            "y_top_diff": ms["y_top_diff"],
            "has_override": has_ov,
        }
        cs = bs.copy(); cs.alpha_composite(ws)
        ce = be.copy(); ce.alpha_composite(we)
        rendered_cells.append((idx, adn, cs, ce, m))
        manifest.append(m)

    if filter_defs is not None:
        tag = args.tag or "verify"
        out_p = out_dir / f"Verify_{tag}.png"
        render_page(rendered_cells, out_p, f"Block {args.block} Verify ({tag}): {len(rendered_cells)} Tuned Garments (S | E)", cols=4)
        print(f"Saved {out_p} ({len(rendered_cells)} garments)")
        for m in manifest:
            print(f"  #{m['idx']:03d} {m['defName']:36s} | cS={m['clip_s']:4.1f}% cE={m['clip_e']:4.1f}% wr={m['width_ratio']:.2f}/{m['width_ratio_e']:.2f} cx={m['cx_err']:+.3f}")
        return

    pages = math.ceil(len(rendered_cells) / args.per_page) if rendered_cells else 0
    for p in range(pages):
        chunk = rendered_cells[p * args.per_page : (p + 1) * args.per_page]
        out_p = out_dir / f"Page_{p+1:02d}.png"
        render_page(
            chunk,
            out_p,
            f"Block {args.block} Full Torso Apparel — Page {p+1}/{pages} (#{chunk[0][0]:03d}-#{chunk[-1][0]:03d} of {len(rendered_cells)}) [S | E]",
            cols=4,
        )

    (out_dir / "manifest.json").write_text(json.dumps(manifest, indent=2, ensure_ascii=False), encoding="utf8")
    red = [m for m in manifest if classify_severity(m) == "red"]
    yel = [m for m in manifest if classify_severity(m) == "yellow"]
    grn = len(manifest) - len(red) - len(yel)
    over_bloat = [m for m in manifest if m["width_ratio"] > 1.65]
    print(f"Block {args.block}: rendered {len(rendered_cells)} torso garments into {pages} pages (red={len(red)}, yellow={len(yel)}, green={grn}, wr>1.65={len(over_bloat)})")


if __name__ == "__main__":
    main()
