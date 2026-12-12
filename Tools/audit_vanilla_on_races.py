"""Visual & quantitative audit of Vanilla/DLC apparel worn on non-human races.

Uses the compiled solver with explicit catalog stiffness estimates and renders 1 contact sheet per garment under
QA/VanillaAudit/ (NEVER inside shipped mod folders).

Usage:
  python Tools/audit_vanilla_on_races.py --apparel Apparel_BasicShirt Apparel_CollarShirt --tag before
"""
from __future__ import annotations

import argparse
import json
import math
import sys
from pathlib import Path
from typing import Any

import numpy as np
from PIL import Image, ImageDraw

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "Tools"))
import preaudit_all42 as pa
import extract_all_har_profiles as ext
import audit_block as ab

VANILLA_BASE = Path(r"D:\rimmod\rimdevtools\RimWorld_Vanilla_Textures_1.6")
OUT_DIR = ROOT / "QA" / "VanillaAudit"
OUT_DIR.mkdir(parents=True, exist_ok=True)

import fit_engine
from fit_apparel_tuning import coverage

# 30 distinct non-human adult (race, bodyType) silhouettes covering all 41 non-human races
DISTINCT_RACES: list[tuple[str, str]] = [
    ("Ratkin", "Thin"),
    ("Rabbie", "Thin"),
    ("HAR_Silkiera", "Female"),
    ("Kurin_Race", "Female"),
    ("Mincho_ThingDef", "Mincho_Body_Large_Mintchoco_Slime"),
    ("Alien_Miho", "Female"),
    ("Maru", "Female"),
    ("Yuran_Race", "Thin"),
    ("Dragonian_Race", "Thin"),
    ("Kiiro_Race", "Female"),
    ("Alien_Moyo", "Female"),
    ("Milira_Race", "Female"),
    ("Axolotl", "Thin"),
    ("Alien_Cinder", "Female"),
    ("Korossa", "Female"),
    ("Vigil_race", "Female"),
    ("Wolfein_Race", "Female"),
    ("Alien_Destrier", "Hulk"),
    ("Alien_Epona", "Female"),
    ("Mugirl", "Female"),
    ("TailinRace", "Female"),
    ("Alien_Koelime", "Thin"),
    ("NivarianRace_Pawn", "Female"),
    ("SnowRabbit", "Female"),
    ("HAR_Outerm", "Female"),
    ("MNRace", "Thin"),
    ("Raven_Race", "Male"),
    ("Raven_Race", "Female"),
    ("Cinderhorn_Race", "Cinderhorn_Body"),
    ("LQY_SnowLeopard_Race", "Female"),
]

# Catalog of vanilla + DLC torso apparel: defName -> (dlc, tex_rel_stem, default_stiffness, label)
VANILLA_APPAREL: dict[str, tuple[str, str, float, str]] = {
    # Core everyday & armor
    "Apparel_BasicShirt": ("Core", "things/pawn/humanlike/apparel/shirtbasic/shirtbasic", 0.0, "T-shirt"),
    "Apparel_CollarShirt": ("Core", "things/pawn/humanlike/apparel/shirtbutton/shirtbutton", 0.0, "Button-down shirt"),
    "Apparel_Parka": ("Core", "things/pawn/humanlike/apparel/parka/parka", 0.0, "Parka"),
    "Apparel_Duster": ("Core", "things/pawn/humanlike/apparel/duster/duster", 0.0, "Duster"),
    "Apparel_Jacket": ("Core", "things/pawn/humanlike/apparel/jacket/jacket", 0.0, "Jacket"),
    "Apparel_TribalA": ("Core", "things/pawn/humanlike/apparel/tribala/tribala", 0.0, "Tribalwear"),
    "Apparel_FlakVest": ("Core", "things/pawn/humanlike/apparel/flakvest/flakvest", 0.0, "Flak vest"),
    "Apparel_FlakJacket": ("Core", "things/pawn/humanlike/apparel/flakjacket/flakjacket", 0.0, "Flak jacket"),
    "Apparel_PlateArmor": ("Core", "things/pawn/humanlike/apparel/platearmor/platearmor", 0.58, "Plate armor"),
    "Apparel_PowerArmor": ("Core", "things/pawn/humanlike/apparel/powerarmor/powerarmor", 0.58, "Marine armor"),
    "Apparel_PowerArmorRecon": ("Core", "things/pawn/humanlike/apparel/reconarmor/reconarmor", 0.58, "Recon armor"),
    "Apparel_Cape": ("Core", "things/pawn/humanlike/apparel/cape/cape", 0.0, "Cape"),
    "Apparel_Robe": ("Core", "things/pawn/humanlike/apparel/robe/robe", 0.0, "Robe"),
    # Royalty
    "Apparel_PsyfocusShirt": ("Royalty", "things/pawn/humanlike/apparel/eltexshirt/eltexshirt", 0.0, "Eltex shirt"),
    "Apparel_PsyfocusVest": ("Royalty", "things/pawn/humanlike/apparel/eltexvest/eltexvest", 0.0, "Eltex vest"),
    "Apparel_PsyfocusRobe": ("Royalty", "things/pawn/humanlike/apparel/eltexrobe/eltexrobe", 0.0, "Eltex robe"),
    "Apparel_ShirtRuffle": ("Royalty", "things/pawn/humanlike/apparel/shirtruffle/shirtruffle", 0.0, "Formal shirt"),
    "Apparel_Corset": ("Royalty", "things/pawn/humanlike/apparel/corsetroyal/corsetroyal", 0.0, "Corset"),
    "Apparel_VestRoyal": ("Royalty", "things/pawn/humanlike/apparel/vestroyal/vestroyal", 0.0, "Formal vest"),
    "Apparel_RobeRoyal": ("Royalty", "things/pawn/humanlike/apparel/royalrobe/royalrobe", 0.0, "Prestige robe"),
    "Apparel_ArmorCataphract": ("Royalty", "things/pawn/humanlike/apparel/cataphractarmor/cataphractarmor", 0.70, "Cataphract armor"),
    "Apparel_ArmorCataphractPrestige": ("Royalty", "things/pawn/humanlike/apparel/prestigecataphractarmor/prestigecataphractarmor", 0.70, "Prestige cataphract"),
    "Apparel_ArmorCataphractPhoenix": ("Royalty", "things/pawn/humanlike/apparel/phoenixarmor/phoenixarmor", 0.70, "Phoenix armor"),
    "Apparel_ArmorMarinePrestige": ("Royalty", "things/pawn/humanlike/apparel/prestigemarinearmor/prestigemarinearmor", 0.58, "Prestige marine"),
    "Apparel_ArmorMarineGrenadier": ("Royalty", "things/pawn/humanlike/apparel/grenadierarmor/grenadierarmor", 0.58, "Grenadier armor"),
    "Apparel_ArmorReconPrestige": ("Royalty", "things/pawn/humanlike/apparel/prestigereconarmor/prestigereconarmor", 0.58, "Prestige recon"),
    "Apparel_ArmorLocust": ("Royalty", "things/pawn/humanlike/apparel/locustarmor/locustarmor", 0.58, "Locust armor"),
    # Ideology / Biotech / Anomaly / Odyssey
    "Apparel_BodyStrap": ("Ideology", "things/pawn/humanlike/apparel/bodystrap/bodystrap", 0.0, "Body strap"),
    "Apparel_Burka": ("Ideology", "things/pawn/humanlike/apparel/burka/burka", 0.0, "Burka"),
    "Apparel_MechlordSuit": ("Biotech", "things/pawn/humanlike/apparel/mechlordsuit/mechlordsuit", 0.70, "Mechlord suit"),
    "Apparel_Bandolier": ("Biotech", "things/pawn/humanlike/apparel/heavybandolier/heavybandolier", 0.0, "Heavy bandolier"),
    "Apparel_Sash": ("Biotech", "things/pawn/humanlike/apparel/sash/sash", 0.0, "Sash"),
    "Apparel_LabCoat": ("Anomaly", "things/pawn/humanlike/apparel/labcoat/labcoat", 0.0, "Lab coat"),
    "Apparel_Vacsuit": ("Odyssey", "things/pawn/humanlike/apparel/vacsuit/vacsuit", 0.58, "Vacsuit"),
}


def resolve_vanilla_tex(dlc: str, rel_stem: str, bt: str, direction: str) -> Path | None:
    p = VANILLA_BASE / dlc / "textures" / f"{rel_stem}_{bt.lower()}_{direction}.png"
    if p.exists():
        return p
    # Fallback to Female if bt not present
    p2 = VANILLA_BASE / dlc / "textures" / f"{rel_stem}_female_{direction}.png"
    return p2 if p2.exists() else None


def compute_metrics(body_img: Image.Image, app_img: Image.Image, d_sil: dict[str, Any]) -> dict[str, float]:
    ba = np.asarray(body_img.convert("RGBA"))[:, :, 3] > 20
    aa = np.asarray(app_img.convert("RGBA"))[:, :, 3] > 20
    h, w = ba.shape
    y0 = max(0, int(round(d_sil["yTop"] * h)))
    y1 = min(h, int(round(d_sil["yBot"] * h)))
    # Core torso band (15%..85% of torso height)
    ty0 = y0 + int(round((y1 - y0) * 0.15))
    ty1 = y0 + int(round((y1 - y0) * 0.85))
    torso_b = ba[ty0:ty1, :]
    torso_a = aa[ty0:ty1, :]
    b_cnt = int(torso_b.sum())
    if b_cnt == 0:
        return {"cov": 0.0, "uncov": 0.0, "w_ratio": 1.0, "top_gap": 0.0}
    cov = float((torso_b & torso_a).sum()) / b_cnt
    # Width ratio (apparel bbox width vs body bbox width in torso band)
    # Use the extracted torso envelope for width. Connected tails / slime pools
    # often occupy the lower rows and are not part of the wearable torso.
    center = np.asarray(d_sil["cx"])
    half = np.asarray(d_sil["hw"])
    f = np.linspace(0,1,len(center))
    region = (f >= .15) & (f <= .85)
    bw = w * (max((center+half)[region]) - min((center-half)[region]))
    a_cols = np.where(torso_a.any(axis=0))[0]
    aw = (int(a_cols[-1] - a_cols[0]) + 1) if len(a_cols) else 0
    # Top gap (apparel yTop vs body yTop in normalized coords)
    a_rows = np.where(aa.any(axis=1))[0]
    top_gap = (float(a_rows[0]) / h - d_sil["yTop"]) if len(a_rows) else 0.5
    return {
        "cov": cov,
        "uncov": 1.0 - cov,
        "w_ratio": aw / max(1, bw),
        "top_gap": top_gap,
    }


def render_apparel_sheet(
    apparel_def: str,
    db: dict[str, Any],
    tuning_db: dict[str, Any],
    branch_bodies: dict[tuple[str, str], dict[str, Path]],
    tag: str,
) -> dict[str, Any]:
    dlc, rel_stem, def_stiff, label = VANILLA_APPAREL[apparel_def]
    races_db = db["races"]
    human_profs = races_db["Human"]["profiles"]

    cell_d = 192
    cell_w = cell_d * 2
    hdr_h = 26
    cols = 5
    rows = math.ceil(len(DISTINCT_RACES) / cols)
    title_h = 36
    pad = 6
    sheet_w = cols * (cell_w + pad) + pad
    sheet_h = title_h + rows * (cell_d + hdr_h + pad) + pad

    sheet = Image.new("RGBA", (sheet_w, sheet_h), (26, 30, 36, 255))
    draw = ImageDraw.Draw(sheet)
    draw.text(
        (12, 10),
        f"{apparel_def} ({label}) [{dlc}]  defaultStiff={def_stiff:.2f}  tag={tag}  (Left=South, Right=East)",
        fill=(240, 245, 250, 255),
    )

    report: list[dict[str, Any]] = []
    for idx, (dst_race, dst_bt) in enumerate(DISTINCT_RACES):
        r_cfg = races_db.get(dst_race)
        if not r_cfg or dst_bt not in r_cfg["profiles"]:
            continue
        dst_prof = r_cfg["profiles"][dst_bt]
        variants = [bt for bt in human_profs if all(
            (VANILLA_BASE/dlc/"textures"/f"{rel_stem}_{bt.lower()}_{d}.png").exists()
            for d in ("south","east","north"))]
        if not variants:
            raise ValueError(f"No complete source set for {apparel_def}")
        src_bt = None

        c_idx = idx % cols
        r_idx = idx // cols
        x0 = pad + c_idx * (cell_w + pad)
        y0 = title_h + pad + r_idx * (cell_d + hdr_h + pad)

        cell_metrics = {}
        for di, d_name in enumerate(("south", "east")):
            grid = fit_engine.solve(apparel=apparel_def, source="Human", target=dst_race, body=dst_bt,
                                    variants=variants, direction=d_name, stiffness=def_stiff, size=cell_d)
            src_bt = grid["bt"]
            src_prof = human_profs[src_bt]
            tex_p = resolve_vanilla_tex(dlc, rel_stem, src_bt, d_name)
            b_p = (branch_bodies.get((dst_race, dst_bt)) or {}).get(d_name)

            bg = Image.new("RGBA", (cell_d, cell_d), (46, 52, 62, 255))
            if b_p and b_p.exists():
                b_img = Image.open(b_p).convert("RGBA").resize((cell_d, cell_d), Image.Resampling.LANCZOS)
                bg.alpha_composite(b_img)
            else:
                b_img = Image.new("RGBA", (cell_d, cell_d), (0, 0, 0, 0))

            if tex_p and tex_p.exists() and d_name in src_prof and d_name in dst_prof:
                app_raw = Image.open(tex_p).convert("RGBA")
                app_w = fit_engine.sample(app_raw, grid)
                bg.alpha_composite(app_w)
                metrics = compute_metrics(b_img, app_w, dst_prof[d_name])
                metrics["raw_uncov"] = metrics["uncov"]
                metrics["uncov"], metrics["closed"] = coverage(app_raw, app_w, src_prof[d_name], dst_prof[d_name])
                metrics["cov"] = 1 - metrics["uncov"]
                cell_metrics[d_name] = metrics
            else:
                cell_metrics[d_name] = {"cov": 0.0, "uncov": 1.0, "w_ratio": 0.0, "top_gap": 0.0}

            sheet.alpha_composite(bg, (x0 + di * cell_d, y0 + hdr_h))

        ms = cell_metrics.get("south", {})
        me = cell_metrics.get("east", {})
        # Highlight suspicious header in amber/red
        bad = (
            ms.get("uncov", 0) > 0.045
            or me.get("uncov", 0) > 0.045
            or max(ms.get("closed",0),me.get("closed",0)) > 0.06
            or ms.get("w_ratio", 1) > (2.0 if grid["kind"] in ("coat","dress","cape") else 1.65)
            or ms.get("w_ratio", 1) < 0.78
            or abs(ms.get("top_gap", 0)) > 0.10
        )
        hdr_bg = (90, 48, 38, 255) if bad else (38, 44, 54, 255)
        draw.rectangle([x0, y0, x0 + cell_w - 1, y0 + hdr_h - 1], fill=hdr_bg)
        short_r = dst_race.replace("_Race", "").replace("Race_Pawn", "").replace("Alien_", "")
        lbl = (
            f"{idx+1:02d} {short_r}/{dst_bt[:3]}  "
            f"uS={ms.get('uncov',0)*100:.0f}% uE={me.get('uncov',0)*100:.0f}% "
            f"wS={ms.get('w_ratio',0):.2f} wE={me.get('w_ratio',0):.2f}"
        )
        draw.text((x0 + 4, y0 + 6), lbl, fill=(245, 245, 245, 255))
        report.append({
            "idx": idx + 1,
            "race": dst_race,
            "bt": dst_bt,
            "src_bt": src_bt,
            "south": ms,
            "east": me,
            "flagged": bool(bad),
        })

    out_png = OUT_DIR / f"{apparel_def}_{tag}.png"
    sheet.save(out_png)
    out_png.with_suffix(".json").write_text(json.dumps(report, indent=2, default=lambda o: o.item() if hasattr(o, "item") else str(o)), "utf8")
    flagged = [r for r in report if r["flagged"]]
    print(f"[SAVED] {out_png}  flagged={len(flagged)}/{len(report)}")
    for f in flagged[:10]:
        print(
            f"   #{f['idx']:02d} {f['race']}/{f['bt']}  "
            f"uS={f['south']['uncov']*100:.1f}% uE={f['east']['uncov']*100:.1f}% "
            f"wS={f['south']['w_ratio']:.2f} wE={f['east']['w_ratio']:.2f} gapS={f['south']['top_gap']:+.3f}"
        )
    return {"apparel": apparel_def, "png": str(out_png), "flagged": flagged, "all": report}


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--apparel", nargs="+", required=True)
    ap.add_argument("--tag", default="v0")
    args = ap.parse_args()

    db = json.loads(pa.PROFILE_JSON.read_text(encoding="utf-8"))
    tuning_db = json.loads(pa.TUNING_JSON.read_text(encoding="utf-8"))
    pkg_map = ab.build_pkg_dir_map()
    race_names = list(dict.fromkeys(r for r, _ in DISTINCT_RACES))
    branch_bodies = ab.resolve_branch_body_pngs(db, pkg_map, race_names)
    print(f"Resolved branch bodies: {sum(k in branch_bodies for k in DISTINCT_RACES)}/{len(DISTINCT_RACES)}")

    for dn in args.apparel:
        if dn not in VANILLA_APPAREL:
            print(f"[SKIP] Unknown apparel: {dn}")
            continue
        render_apparel_sheet(dn, db, tuning_db, branch_bodies, args.tag)


if __name__ == "__main__":
    main()
