"""Generate high-res visual comparison sheets (Raw Unfitted vs Mesh-Fitted) for Nivarian <-> MoeLotl.
Splits Female and Hulk into separate sheets so every sheet stays compact and crisp for visual audit.
"""
from __future__ import annotations
import json
from pathlib import Path
from PIL import Image, ImageDraw

ROOT = Path(__file__).resolve().parents[1]
PROFILE = ROOT / "Profiles" / "nivarian_moelotl_pilot.json"
OUT_DIR = ROOT / "QA" / "Previews"
OUT_DIR.mkdir(parents=True, exist_ok=True)

CELL = 256
DIRS = ("south", "east", "north", "west")


def load_tex(p: Path, flip: bool = False) -> Image.Image:
    im = Image.open(p).convert("RGBA").resize((CELL, CELL), Image.Resampling.LANCZOS)
    if flip:
        im = im.transpose(Image.Transpose.FLIP_LEFT_RIGHT)
    return im


def compose_pawn(race_cfg: dict, body_name: str, direction: str, apparel_path: Path) -> Image.Image:
    flip = direction == "west"
    d = "east" if flip else direction
    mod_root = Path(race_cfg["modRoot"])
    canvas = Image.new("RGBA", (CELL, CELL), (42, 48, 56, 255))

    body_p = mod_root / race_cfg["bodyTemplate"].format(body=body_name, direction=d)
    body = load_tex(body_p, flip=flip)
    canvas.alpha_composite(body)

    app = load_tex(apparel_path, flip=flip)
    canvas.alpha_composite(app)

    prev = race_cfg["preview"]
    head_rel = prev.get("headTemplate")
    if head_rel:
        head_p = mod_root / head_rel.format(direction=d)
        if head_p.is_file():
            hs = float(prev.get("headScale", 1.0))
            head = load_tex(head_p, flip=flip)
            if abs(hs - 1.0) > 1e-3:
                nw = int(round(CELL * hs))
                head_s = head.resize((nw, nw), Image.Resampling.LANCZOS)
                tmp = Image.new("RGBA", (CELL, CELL), (0, 0, 0, 0))
                pad = (CELL - nw) // 2
                tmp.alpha_composite(head_s, (pad, pad))
                head = tmp
            hx, hz = prev.get("headOffset", [0.0, 0.34])
            if d == "east":
                ex, ez = prev.get("headOffsetEast", [0.0, 0.0])
                hx = (hx + ex) * (-1 if flip else 1)
                hz += ez
            dx_px = int(round(hx / 1.5 * CELL))
            dy_px = int(round(-hz / 1.5 * CELL))
            shifted = Image.new("RGBA", (CELL, CELL), (0, 0, 0, 0))
            shifted.paste(head, (dx_px, dy_px))
            canvas.alpha_composite(shifted)
    return canvas


def build_sheet(title: str, rows_spec: list[tuple[str, dict, str, Path, Path]], out_path: Path):
    title_h = 34
    col_header_h = 30
    header_h = title_h + col_header_h
    label_w = 210
    col_w = CELL
    gap = 12
    total_w = label_w + len(DIRS) * (2 * col_w + gap)
    total_h = header_h + len(rows_spec) * CELL
    sheet = Image.new("RGBA", (total_w, total_h), (28, 32, 38, 255))
    draw = ImageDraw.Draw(sheet)

    draw.text((12, 10), title, fill=(235, 240, 245, 255))
    for di, d in enumerate(DIRS):
        x0 = label_w + di * (2 * col_w + gap)
        draw.text((x0 + 70, title_h + 8), f"{d.upper()} - RAW", fill=(230, 150, 140, 255))
        draw.text((x0 + col_w + 60, title_h + 8), f"{d.upper()} - FITTED", fill=(135, 230, 165, 255))

    for ri, (label, race_cfg, body_name, raw_base, fit_base) in enumerate(rows_spec):
        y0 = header_h + ri * CELL
        draw.text((12, y0 + CELL // 2 - 12), label, fill=(220, 225, 230, 255))
        for di, d in enumerate(DIRS):
            d_file = "east" if d == "west" else d
            raw_p = Path(f"{raw_base}_{d_file}.png")
            fit_p = Path(f"{fit_base}_{d_file}.png")
            x0 = label_w + di * (2 * col_w + gap)
            im_raw = compose_pawn(race_cfg, body_name, d, raw_p)
            im_fit = compose_pawn(race_cfg, body_name, d, fit_p)
            sheet.alpha_composite(im_raw, (x0, y0))
            sheet.alpha_composite(im_fit, (x0 + col_w, y0))
            draw.rectangle([x0, y0, x0 + col_w - 1, y0 + CELL - 1], outline=(80, 60, 60, 255))
            draw.rectangle([x0 + col_w, y0, x0 + 2 * col_w - 1, y0 + CELL - 1], outline=(60, 100, 75, 255))

    sheet.save(out_path)
    print(f"[PREVIEW] Saved {out_path} ({sheet.size[0]}x{sheet.size[1]})")


def main():
    cfg = json.loads(PROFILE.read_text("utf8"))
    races = cfg["races"]
    tex_out_root = ROOT / "1.7" / "Textures"

    rows_n2m, rows_m2n_thin, rows_m2n_female, rows_m2n_hulk = [], [], [], []

    for tr in cfg["pilotTransfers"]:
        src_race = races[tr["sourceRace"]]
        tar_race = races[tr["targetRace"]]
        src_body = tr.get("sourceBody", src_race["defaultSourceBody"])
        raw_base = Path(src_race["modRoot"]) / tr["sourceTextureRoot"] / f"{tr['wornGraphicPath']}_{src_body}"

        for tb in tr["targetBodies"]:
            fit_base = tex_out_root / tar_race["prefix"] / f"{tr['wornGraphicPath']}_{tb}"
            label = f"{tr['defName'].replace('Apparel_Nivarian','Niv:').replace('Axolotl_','Moe:')}\n-> {tr['targetRace']} ({tb})"
            if tr["targetRace"] == "MoeLotl":
                rows_n2m.append((label, tar_race, tb, raw_base, fit_base))
            elif tb == "Thin":
                rows_m2n_thin.append((label, tar_race, tb, raw_base, fit_base))
            elif tb == "Female":
                rows_m2n_female.append((label, tar_race, tb, raw_base, fit_base))
            elif tb == "Hulk":
                rows_m2n_hulk.append((label, tar_race, tb, raw_base, fit_base))

    build_sheet("Nivarian Apparel -> MoeLotl (Thin) | RAW vs MESH-FITTED", rows_n2m, OUT_DIR / "sheet1_niv_to_moe.png")
    build_sheet("MoeLotl Apparel -> Nivarian (Thin) | RAW vs MESH-FITTED", rows_m2n_thin, OUT_DIR / "sheet2_moe_to_niv_thin.png")
    build_sheet("MoeLotl Apparel -> Nivarian (Female) | RAW vs MESH-FITTED", rows_m2n_female, OUT_DIR / "sheet3a_moe_to_niv_female.png")
    build_sheet("MoeLotl Apparel -> Nivarian (Hulk) | RAW vs MESH-FITTED", rows_m2n_hulk, OUT_DIR / "sheet3b_moe_to_niv_hulk.png")


if __name__ == "__main__":
    main()
