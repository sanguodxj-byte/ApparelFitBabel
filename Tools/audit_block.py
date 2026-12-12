"""Block-by-block visual audit & apparel outlier scanner for UniversalApparelCrossFit (Schema v3).

Usage:
  python Tools/audit_block.py --block 1 [--tag final]

Outputs (strictly under QA/AllHAR/Block<N>/, NEVER inside shipped mod folders):
  - Branches_<tag>.png        : Every (Race, BodyType) branch in the block wearing reference shirts (S | E)
  - ApparelOutliers_<tag>.png : Top torso apparel outliers from the block's mods worn on canonical target(s) (S | E)
  - block_report_<tag>.json   : Full quantitative metrics for all branches & all torso apparel items in the block
"""
from __future__ import annotations

import argparse
import json
import os
import re
import sys
import xml.etree.ElementTree as ET
from pathlib import Path
from typing import Any

from PIL import Image

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "Tools"))
import extract_all_har_profiles as ext
import preaudit_all42 as pa

BLOCKS: dict[int, list[str]] = {
    1: [
        "Human", "NivarianRace_Pawn", "Axolotl",
        "LQY_SnowLeopard_Race", "Ling_Race", "Cinderhorn_Race",
    ],
    2: ["Wolfein_Race", "Raven_Race", "Kiiro_Race"],
    3: [
        "Alien_Epona", "Alien_Destrier", "Alien_Unicorn",
        "Alien_Epona_Milira", "Alien_Unicorn_Milira",
        "Mugirl", "TailinRace",
    ],
    4: [
        "Milira_Race", "Milian_Race", "Milira_SP_Race1",
        "Alien_Miho", "Maru",
        "HAR_Silkiera", "HAR_Silkiera_b", "HAR_Silkiera_c",
        "HAR_Zoichor", "HAR_Outerm",
    ],
    5: [
        "Ratkin", "Ratkin_Su", "Rabbie", "Kurin_Race",
        "Yuran_Race", "Yuran_Race_Miko", "Yuran_Race_Miko_BlackSnake",
        "Dragonian_Race",
    ],
    6: [
        "SnowRabbit", "Mincho_ThingDef", "Korossa", "Vigil_race",
        "Alien_Cinder", "MNRace", "Alien_Moyo", "Alien_Koelime",
    ],
}


def build_pkg_dir_map() -> dict[str, Path]:
    m: dict[str, Path] = {}
    for base in (pa.WORKSHOP, pa.LOCAL_MODS, Path(r"D:\rimmod")):
        try:
            if not base.is_dir():
                continue
            entries = sorted(base.iterdir())
        except Exception:
            continue
        for p in entries:
            try:
                if not p.is_dir() or p.is_symlink():
                    continue
                ab = p / "About" / "About.xml"
                if ab.is_file():
                    pkg = (ET.parse(ab).getroot().findtext("packageId") or "").strip().lower()
                    if pkg and pkg not in m:
                        m[pkg] = p
            except Exception:
                pass
    return m


def resolve_branch_body_pngs(db: dict[str, Any], pkg_map: dict[str, Path], race_names: list[str]) -> dict[tuple[str, str], dict[str, Path]]:
    """Resolve (race, bodyType) -> {'south': Path, 'east': Path} for EVERY bodyType branch (including cross-mod sub-races)."""
    out: dict[tuple[str, str], dict[str, Path]] = {}
    races = db["races"]

    for dn in race_names:
        r = races.get(dn)
        if not r:
            continue
        if dn == "Human":
            for bt in r["adultBodyTypes"]:
                s = pa.VANILLA_TEX_ROOT / "things" / "pawn" / "humanlike" / "bodies" / f"naked_{bt.lower()}_south.png"
                e = pa.VANILLA_TEX_ROOT / "things" / "pawn" / "humanlike" / "bodies" / f"naked_{bt.lower()}_east.png"
                if s.is_file() and e.is_file():
                    out[(dn, bt)] = {"south": s, "east": e, "north": s.with_name(s.name.replace("_south","_north"))}
            continue

        mdir = pkg_map.get(r.get("packageId", "").lower())
        if not mdir:
            continue
        tex_roots = ext.collect_texture_roots(mdir) + [pa.VANILLA_TEX_ROOT]
        scanned, _, _, _ = ext.scan_mod_races_and_apparel(mdir)
        rec = next((x for x in scanned if x["defName"] == dn), None)

        for bt in r["adultBodyTypes"]:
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
                parent_race = None
                if "ling" in dl and "Kiiro_Race" in races:
                    parent_race = "Kiiro_Race"
                elif "milira" in dl and "Milira_Race" in races:
                    parent_race = "Milira_Race"
                elif "epona" in dl and "Alien_Epona" in races:
                    parent_race = "Alien_Epona"
                if parent_race:
                    pdir = pkg_map.get(races[parent_race]["packageId"].lower())
                    if pdir:
                        dmap = ext.find_fallback_body_dirs(ext.collect_texture_roots(pdir), bt)
            if dmap:
                out[(dn, bt)] = dmap
    return out


def resolve_apparel_defs_with_textures(
    db: dict[str, Any], pkg_map: dict[str, Path], race_names: list[str], *, all_variants: bool = False
) -> list[dict[str, Any]]:
    """Find all torso-deformable apparel Defs owned by race_names along with their actual south/east worn PNGs."""
    races = db["races"]
    owners = db["apparelOwner"]
    skip_set = set(db.get("skipDeform", []))
    target_set = set(race_names)
    items: list[dict[str, Any]] = []

    scanned_pkgs: set[str] = set()
    for dn in race_names:
        r = races.get(dn)
        if not r:
            continue
        pkg = r.get("packageId", "").lower()
        if pkg in scanned_pkgs:
            continue
        scanned_pkgs.add(pkg)

        if dn == "Human":
            tex_roots = [ext.VANILLA_ROOT / d / "textures" for d in ext.VANILLA_DLCS if (ext.VANILLA_ROOT / d / "textures").is_dir()]
            xml_files = []
            for d in ext.VANILLA_DLCS:
                defs_dir = pa.GAME / "Data" / d / "Defs"
                if defs_dir.is_dir():
                    xml_files.extend(sorted(defs_dir.rglob("*.xml")))
            app_recs = ext.scan_xml_apparel_records(xml_files)
        else:
            mdir = pkg_map.get(pkg)
            if not mdir:
                continue
            tex_roots = ext.collect_texture_roots(mdir) + [pa.VANILLA_TEX_ROOT]
            _, app_recs, _, _ = ext.scan_mod_races_and_apparel(mdir)

        for adn, arec in sorted(app_recs.items()):
            if adn in skip_set:
                continue
            owner_race = owners.get(adn)
            if owner_race not in target_set:
                continue
            wgp = arec["wgp"]
            o_bts = races[owner_race]["adultBodyTypes"]
            bt_order = [b for b in ("Female", "Thin", "Male", "Hulk", "Fat") if b in o_bts] or list(o_bts)
            if all_variants:
                variants = {bt: paths for bt in o_bts
                            if (paths := ext.resolve_tex_dirs(tex_roots, f"{wgp}_{bt}"))}
                shared = None if variants else ext.resolve_tex_dirs(tex_roots,wgp)
                if shared:
                    # A single unsuffixed sprite has one authored body across all targets.
                    variants = {bt_order[0]: shared}
                if variants:
                    items.append({"defName": adn, "srcRace": owner_race, "variants": variants,
                                  "shared": bool(shared),
                                  "layers": arec["layers"], "path": wgp})
                continue
            dmap = None
            used_bt = None
            for bt in bt_order:
                for rel in (f"{wgp}_{bt}", wgp):
                    dmap = ext.resolve_tex_dirs(tex_roots, rel)
                    if dmap:
                        used_bt = bt
                        break
                if dmap:
                    break
            if dmap and used_bt:
                items.append({
                    "defName": adn,
                    "srcRace": owner_race,
                    "srcBt": used_bt,
                    "layers": arec["layers"],
                    "south": dmap["south"],
                    "east": dmap["east"],
                })
    items.sort(key=lambda x: (x["srcRace"], x["defName"]))
    return items


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--block", type=int, required=True, choices=sorted(BLOCKS.keys()))
    ap.add_argument("--tag", default="final")
    args = ap.parse_args()

    block_races = BLOCKS[args.block]
    out_dir = ROOT / "QA" / "AllHAR" / f"Block{args.block}"
    out_dir.mkdir(parents=True, exist_ok=True)

    db = json.loads(pa.PROFILE_JSON.read_text(encoding="utf8"))
    tuning_db = json.loads(pa.TUNING_JSON.read_text(encoding="utf8")) if pa.TUNING_JSON.is_file() else {}
    races = db["races"]
    pkg_map = build_pkg_dir_map()

    ref_races = list(dict.fromkeys(["Human", "NivarianRace_Pawn", "Axolotl", "Ratkin"] + block_races))
    branch_bodies = resolve_branch_body_pngs(db, pkg_map, ref_races)

    human_shirt_s = Image.open(pa.VANILLA_TEX_ROOT / "things" / "pawn" / "humanlike" / "apparel" / "shirtbasic" / "shirtbasic_female_south.png").convert("RGBA")
    human_shirt_e = Image.open(pa.VANILLA_TEX_ROOT / "things" / "pawn" / "humanlike" / "apparel" / "shirtbasic" / "shirtbasic_female_east.png").convert("RGBA")
    human_sil_f = races["Human"]["profiles"]["Female"]

    # --- PASS A: Every (Race, BodyType) branch in this Block wearing Human BasicShirt ---
    branch_cells = []
    branch_metrics = {}
    for dn in block_races:
        r = races.get(dn)
        if not r:
            continue
        for bt in r["adultBodyTypes"]:
            if (dn, bt) not in branch_bodies:
                continue
            dst_sil = r["profiles"][bt]
            bs = Image.open(branch_bodies[(dn, bt)]["south"]).convert("RGBA").resize((192, 192), Image.Resampling.LANCZOS)
            be = Image.open(branch_bodies[(dn, bt)]["east"]).convert("RGBA").resize((192, 192), Image.Resampling.LANCZOS)

            if dn == "Human" and bt == "Female":
                ws = human_shirt_s.resize((192, 192), Image.Resampling.LANCZOS)
                we = human_shirt_e.resize((192, 192), Image.Resampling.LANCZOS)
            else:
                ts = pa.resolve_tuning(tuning_db, "Apparel_BasicShirt", "Human", "Female", dn, bt, "south")
                te = pa.resolve_tuning(tuning_db, "Apparel_BasicShirt", "Human", "Female", dn, bt, "east")
                ws = pa.warp_image_mesh(human_shirt_s, human_sil_f["south"], dst_sil["south"], 192, ts)
                we = pa.warp_image_mesh(human_shirt_e, human_sil_f["east"], dst_sil["east"], 192, te)

            ms = pa.measure_fit(bs, ws, dst_sil["south"], is_east=False, native_body_im=Image.open(branch_bodies[("Human", "Female")]["south"]).convert("RGBA"), raw_app_im=human_shirt_s, src_sil=human_sil_f["south"])
            me = pa.measure_fit(be, we, dst_sil["east"], is_east=True, native_body_im=Image.open(branch_bodies[("Human", "Female")]["east"]).convert("RGBA"), raw_app_im=human_shirt_e, src_sil=human_sil_f["east"])
            m = {
                "clip_pct": round(max(ms["clip_pct"], me["clip_pct"]), 2),
                "clip_s": ms["clip_pct"],
                "clip_e": me["clip_pct"],
                "cx_err": ms["cx_err"] if abs(ms["cx_err"]) >= abs(me["cx_err"]) else me["cx_err"],
                "width_ratio": ms["width_ratio"],
                "width_ratio_e": me["width_ratio"],
                "y_top_diff": ms["y_top_diff"],
            }
            branch_metrics[f"{dn}/{bt}"] = m
            cs = bs.copy(); cs.alpha_composite(ws)
            ce = be.copy(); ce.alpha_composite(we)
            branch_cells.append((f"{dn} / {bt}", cs, ce, m))

    pa.make_contact_sheet(
        branch_cells,
        out_dir / f"Branches_{args.tag}.png",
        f"Block {args.block} ({args.tag}): All {len(branch_cells)} (Race / BodyType) Branches Wearing Human BasicShirt (S | E)",
        cols=3,
    )

    # --- PASS B: All torso apparel owned by this Block worn on cross-race targets ---
    app_items = resolve_apparel_defs_with_textures(db, pkg_map, block_races)
    targets = {
        pair: tuple(Image.open(branch_bodies[pair][d]).convert("RGBA").resize(
            (192, 192), Image.Resampling.LANCZOS) for d in ("south", "east"))
        for pair in {pa.fit_engine.reference_target(sr) for sr in block_races}
    }

    app_results = []
    for it in app_items:
        adn = it["defName"]
        sr, sbt = it["srcRace"], it["srcBt"]
        src_sil = races[sr]["profiles"][sbt]
        dr, dbt = pa.fit_engine.reference_target(sr)
        bs, be = targets[(dr, dbt)]
        dst_sil = races[dr]["profiles"][dbt]

        as_im = Image.open(it["south"]).convert("RGBA")
        ae_im = Image.open(it["east"]).convert("RGBA")
        src_bs = Image.open(branch_bodies[(sr, sbt)]["south"]).convert("RGBA") if (sr, sbt) in branch_bodies else None
        src_be = Image.open(branch_bodies[(sr, sbt)]["east"]).convert("RGBA") if (sr, sbt) in branch_bodies else None
        ts = pa.resolve_tuning(tuning_db, adn, sr, sbt, dr, dbt, "south")
        te = pa.resolve_tuning(tuning_db, adn, sr, sbt, dr, dbt, "east")
        ws = pa.warp_image_mesh(as_im, src_sil["south"], dst_sil["south"], 192, ts)
        we = pa.warp_image_mesh(ae_im, src_sil["east"], dst_sil["east"], 192, te)
        ms = pa.measure_fit(bs, ws, dst_sil["south"], is_east=False, native_body_im=src_bs, raw_app_im=as_im, src_sil=src_sil["south"])
        me = pa.measure_fit(be, we, dst_sil["east"], is_east=True, native_body_im=src_be, raw_app_im=ae_im, src_sil=src_sil["east"])

        m = {
            "defName": adn,
            "src": f"{sr}/{sbt}",
            "dst": f"{dr}/{dbt}",
            "clip_pct": round(max(ms["clip_pct"], me["clip_pct"]), 2),
            "clip_s": ms["clip_pct"],
            "clip_e": me["clip_pct"],
            "native_wr": ms["native_wr"],
            "cx_err": ms["cx_err"] if abs(ms["cx_err"]) >= abs(me["cx_err"]) else me["cx_err"],
            "width_ratio": ms["width_ratio"],
            "width_ratio_e": me["width_ratio"],
            "y_top_diff": ms["y_top_diff"],
        }
        app_results.append((m, bs, be, ws, we))

    def severity(rec):
        m = rec[0]
        pen = m["clip_pct"] + abs(m["cx_err"]) * 120.0
        if m["width_ratio"] < 0.92:
            pen += (0.92 - m["width_ratio"]) * 45.0
        elif m["width_ratio"] > 1.65:
            pen += (m["width_ratio"] - 1.65) * 20.0
        return pen

    torso_sorted = sorted(
        [r for r in app_results if r[0]["width_ratio"] > 0.05 or r[0]["width_ratio_e"] > 0.05],
        key=severity,
        reverse=True,
    )
    top_n = torso_sorted[:18]
    outlier_cells = []
    for m, bs, be, ws, we in top_n:
        cs = bs.copy(); cs.alpha_composite(ws)
        ce = be.copy(); ce.alpha_composite(we)
        outlier_cells.append((f"{m['defName'][:22]} ({m['src'].split('/')[0][:6]}->{m['dst'].split('/')[0][:5]})", cs, ce, m))

    if outlier_cells:
        pa.make_contact_sheet(
            outlier_cells,
            out_dir / f"ApparelOutliers_{args.tag}.png",
            f"Block {args.block} ({args.tag}): Top {len(outlier_cells)} Torso Apparel Outliers (of {len(torso_sorted)} torso)",
            cols=3,
        )

    rep = {
        "block": args.block,
        "tag": args.tag,
        "races": block_races,
        "branch_count": len(branch_cells),
        "torso_apparel_scanned": len(torso_sorted),
        "branch_metrics": branch_metrics,
        "top_torso_outliers": [r[0] for r in top_n],
    }
    (out_dir / f"block_report_{args.tag}.json").write_text(json.dumps(rep, indent=2, ensure_ascii=False), encoding="utf8")

    print(f"=== BLOCK {args.block} ({args.tag}) AUDIT COMPLETE ===")
    print(f"Branches audited: {len(branch_cells)}")
    for k, m in branch_metrics.items():
        print(f"  [BR] {k:30s} | clipS={m['clip_s']:5.1f}% clipE={m['clip_e']:5.1f}% wrS={m['width_ratio']:.2f} wrE={m['width_ratio_e']:.2f} cx={m['cx_err']:+.3f}")
    print(f"\nTorso apparel scanned: {len(torso_sorted)}")
    print("Top 12 Torso Outliers:")
    for m, *_ in top_n[:12]:
        print(f"  [AP] {m['defName']:34s} ({m['src']:22s}->{m['dst']:12s}) | clipS={m['clip_s']:5.1f}% clipE={m['clip_e']:5.1f}% wrS={m['width_ratio']:.2f} wrE={m['width_ratio_e']:.2f} cx={m['cx_err']:+.3f}")


if __name__ == "__main__":
    main()
