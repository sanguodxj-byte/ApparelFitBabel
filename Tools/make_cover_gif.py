"""Generate animated Workshop cover GIF + static Preview.png for
Universal Apparel Cross-Fit (通用服装适配).

Models (5 races):
  1. 鼠鼠 (Ratkin)
  2. 萌螈 (Axolotl)
  3. 米莉拉 (Milira_Race)
  4. 绮罗 (Kiiro_Race)
  5. 美狐 (Alien_Miho)

Choreography:
  - 1 jump per second (1.0s beat).
  - Mid-jump spin rotates facing direction (south -> east -> north -> west)
    and rotates the 5 races' signature outfits across the 5 models.
  - Exact 1:1 MeshDeformer warp via Tools/preaudit_all42.py + race_profiles.json
    + tuning_overrides.json.
  - Visual style inspired by Bodyphysics (Body Soft Physics) Preview.png:
    solid #2B2F38 background, centered bold rounded title flanked by ✦ sparkles,
    light vertical gradient, thick black stroke, soft drop shadow.
"""
from __future__ import annotations

import json
import math
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path
from typing import Any

import numpy as np
from PIL import Image, ImageDraw, ImageFilter, ImageFont

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "Tools"))
import preaudit_all42 as pa  # noqa: E402

WORKSHOP = Path(r"D:\Steam\steamapps\workshop\content\294100")
OUT_ABOUT = ROOT / "About"
OUT_QA = ROOT / "QA" / "Cover"
OUT_QA.mkdir(parents=True, exist_ok=True)
OUT_ABOUT.mkdir(parents=True, exist_ok=True)

# 2x supersampled canvas -> downsampled cleanly to 640x360
W_FINAL, H_FINAL = 640, 360
SS = 2
W, H = W_FINAL * SS, H_FINAL * SS
BG_COLOR = (43, 47, 56, 255)  # #2B2F38 matching Bodyphysics Preview.png

# 5 iconic races in showcase order
RACES = ["Ratkin", "Axolotl", "Milira_Race", "Kiiro_Race", "Alien_Miho"]
DIRS = ["south", "east", "north", "west"]

# RimWorld CutoutComplex dual-color tinting (R channel -> colorA, G channel -> colorB)
def load_rgba(path: Path) -> Image.Image:
    return Image.open(path).convert("RGBA")


def tint_multiply(img: Image.Image, color: tuple[int, int, int]) -> Image.Image:
    arr = np.array(img.convert("RGBA"), dtype=np.float32)
    c = np.array(color, dtype=np.float32) / 255.0
    arr[:, :, :3] *= c[None, None, :]
    return Image.fromarray(np.clip(arr, 0, 255).astype(np.uint8), "RGBA")


def apply_cutout_complex(
    img: Image.Image,
    mask_path: Path | None,
    color_a: tuple[int, int, int],
    color_b: tuple[int, int, int] | None = None,
) -> Image.Image:
    arr = np.array(img.convert("RGBA"), dtype=np.float32)
    ca = np.array(color_a, dtype=np.float32) / 255.0
    cb = np.array(color_b if color_b else color_a, dtype=np.float32) / 255.0
    if mask_path and mask_path.is_file():
        m = Image.open(mask_path).convert("RGBA").resize(img.size, Image.BILINEAR)
        marr = np.array(m, dtype=np.float32) / 255.0
        r = marr[:, :, 0:1]
        g = marr[:, :, 1:2]
        # RimWorld CutoutComplex shader: lerp(1, colorA, mask.r), then lerp(_, colorB, mask.g)
        tint = (1.0 - r) + r * ca[None, None, :]
        tint = tint * (1.0 - g) + g * cb[None, None, :]
        arr[:, :, :3] *= tint
    else:
        arr[:, :, :3] *= ca[None, None, :]
    return Image.fromarray(np.clip(arr, 0, 255).astype(np.uint8), "RGBA")


def load_dir_tex(base_no_dir: Path, direction: str) -> tuple[Image.Image, bool]:
    """Load *_south/east/north/west.png. For west, falls back to mirrored east."""
    p = Path(f"{base_no_dir}_{direction}.png")
    if p.is_file():
        return load_rgba(p), False
    if direction == "west":
        pe = Path(f"{base_no_dir}_east.png")
        if pe.is_file():
            return load_rgba(pe).transpose(Image.FLIP_LEFT_RIGHT), True
    ps = Path(f"{base_no_dir}_south.png")
    if ps.is_file():
        return load_rgba(ps), False
    raise FileNotFoundError(f"Texture not found: {base_no_dir}_{direction}.png")


def load_mask_path(base_no_dir: Path, direction: str, flipped_from_east: bool) -> Path | None:
    d = "east" if flipped_from_east else direction
    for suf in (f"_{d}m.png", f"_{d}_m.png"):
        p = Path(f"{base_no_dir}{suf}")
        if p.is_file():
            return p
    return None


# Signature colorful outfit per race (distinct silhouettes & palettes!)
RK_TEX = WORKSHOP / "1578693166" / "1.6" / "Released" / "Contents" / "Textures"
AX_TEX = WORKSHOP / "3292351432" / "Textures"
MI_TEX = WORKSHOP / "3256974620" / "Content" / "Textures"
KI_TEX = WORKSHOP / "2988200143" / "Textures"
MH_TEX = WORKSHOP / "2816826107" / "Cont" / "Textures"

OUTFITS: list[dict[str, Any]] = [
    {
        "owner": "Ratkin",
        "name": "RK_FrillOnepiece",
        "base": RK_TEX / "Apparel" / "RK_FrillOnepiece_Thin",
        "color_a": (235, 118, 148),  # strawberry rose pink
        "color_b": (255, 245, 240),  # cream lace
        "use_tint": True,
    },
    {
        "owner": "Axolotl",
        "name": "AfterglowMarriageRobe",
        "base": AX_TEX / "Axolotl_Apparel" / "AfterglowMarriageRobe" / "AfterglowMarriageRobe_Thin",
        "color_a": (255, 255, 255),  # full-color crimson & gold robe
        "color_b": (255, 255, 255),
        "use_tint": False,
    },
    {
        "owner": "Milira_Race",
        "name": "DelicateDressA",
        "base": MI_TEX / "Milira" / "Apparel" / "Onskin" / "DelicateDressA" / "DelicateDressA_Female",
        "color_a": (126, 186, 250),  # celestial sky-blue
        "color_b": (252, 248, 235),  # angelic ivory-gold trim
        "use_tint": True,
    },
    {
        "owner": "Kiiro_Race",
        "name": "SailorSuit",
        "base": KI_TEX / "Kiiro" / "Apparel" / "OnSkin" / "SailorSuit" / "SailorSuit_Female",
        "color_a": (86, 204, 178),   # fresh mint-teal sailor accents
        "color_b": (245, 250, 255),
        "use_tint": False,           # SailorSuit already has crisp blue/white shading; check in QA
    },
    {
        "owner": "Alien_Miho",
        "name": "OnSkinOrnatedMiko",
        "base": MH_TEX / "Miho" / "Apparel" / "OnSkinOrnatedMiko" / "OnSkinOrnatedMiko_Female",
        "color_a": (236, 98, 108),   # shrine maiden crimson/gold
        "color_b": (255, 250, 244),
        "use_tint": False,
    },
]

# Skin tones (soft cute RimWorld anime palettes)
SKIN_LIGHT = (255, 232, 218)
SKIN_PINKISH = (255, 228, 224)
SKIN_MILIRA = (255, 238, 228)

# Race definitions (100% authentic native parts + HAR XML offsets)
# RimWorld coordinate convention in our 256x256 pawn canvas (1.0 world unit = 128 px):
#   +x = right on screen, +y_rim = UP on screen (so screen_dy = -y_rim * UNIT_PX)
UNIT_PX = 128.0
PAWN_CANVAS = 320  # generous square canvas so wings, halo, tails never clip
BODY_PX = 192      # 1.5 world units = 192 px (RimWorld MeshPool.humanlikeBodySet = 1.5x1.5)


def make_race_configs() -> dict[str, dict[str, Any]]:
    return {
        "Ratkin": {
            "body_type": "Thin",
            "body_scale": 0.94,
            "head_scale": 0.94,
            # BodyType Thin headOffset = (0.08, 0.34), Ratkin headOffset = (0.0, -0.09) -> (0.08, 0.25)
            "head_offset": {"south": (0.0, 0.25), "north": (0.0, 0.25), "east": (0.08, 0.25), "west": (-0.08, 0.25)},
            "skin": SKIN_LIGHT,
            "hair_color": (168, 114, 78),   # warm chestnut ratkin hair
            "body": RK_TEX / "Things" / "Ratkin" / "Body" / "Thin" / "Naked_Thin",
            "head": RK_TEX / "Things" / "Ratkin" / "Head" / "RK_Texture_Head1",
            "hair": RK_TEX / "Hair" / "LongA",
            "hair_bg": None,
            "addons": [
                {
                    "name": "tail",
                    "base": RK_TEX / "Things" / "Ratkin" / "BodyAddon" / "RK_Texture_Tail",
                    "color": (235, 185, 178),
                    "scale": 0.95,
                    "align_head": False,
                    "layer": {"south": "behind_body", "east": "behind_body", "west": "behind_body", "north": "top_north"},
                    "offset": {"south": (0.0, -0.06), "north": (0.0, -0.22), "east": (-0.25, -0.10), "west": (0.25, -0.10)},
                },
                {
                    "name": "ear_l",
                    "base": RK_TEX / "Things" / "Ratkin" / "BodyAddon" / "RK_Texture_EarLeft",
                    "color": (168, 114, 78),
                    "scale": 0.94,
                    "align_head": True,
                    "layer": {"south": "front_hair", "east": "front_hair", "west": "front_hair", "north": "front_hair"},
                    "offset": {"south": (-0.02, 0.02), "north": (0.02, 0.02), "east": (0.02, 0.02), "west": (-0.02, 0.02)},
                },
                {
                    "name": "ear_r",
                    "base": RK_TEX / "Things" / "Ratkin" / "BodyAddon" / "RK_Texture_EarRight",
                    "color": (168, 114, 78),
                    "scale": 0.94,
                    "align_head": True,
                    "layer": {"south": "front_hair", "east": "front_hair", "west": "front_hair", "north": "front_hair"},
                    "offset": {"south": (0.02, 0.02), "north": (-0.02, 0.02), "east": (0.02, 0.02), "west": (-0.02, 0.02)},
                },
            ],
        },
        "Axolotl": {
            "body_type": "Thin",
            "body_scale": 1.0,
            "head_scale": 0.93,
            # Thin (0.08, 0.34) + Axolotl (0.0, -0.025) -> (0.08, 0.315)
            "head_offset": {"south": (0.0, 0.315), "north": (0.0, 0.315), "east": (0.08, 0.315), "west": (-0.08, 0.315)},
            "skin": SKIN_PINKISH,
            "hair_color": (255, 198, 214),  # sakura pink axolotl hair
            "body": AX_TEX / "Axolotl_bodies" / "bodies" / "Naked_Thin",
            "head": AX_TEX / "Axolotl_bodies" / "heads" / "Axolotl_HeadType_1",
            "hair": AX_TEX / "Axolotl_bodies" / "hairs" / "base_hair10",
            "hair_bg": None,
            "addons": [
                {
                    "name": "tail",
                    "base": AX_TEX / "Axolotl_bodies" / "tails" / "BaseTails" / "Axolotl_Tail",
                    "color": (255, 168, 192),
                    "scale": 1.0,
                    "align_head": False,
                    "layer": {"south": "behind_body", "east": "behind_body", "west": "behind_body", "north": "in_front_body"},
                    "offset": {"south": (0.025, -0.16), "north": (-0.025, -0.16), "east": (-0.22, -0.16), "west": (0.22, -0.16)},
                },
                {
                    "name": "gill_l",
                    "base": AX_TEX / "Axolotl_bodies" / "gills" / "BaseGills" / "Axolotl_GillLeft",
                    "color": (255, 148, 178),
                    "scale": 0.95,
                    "align_head": True,
                    "layer": {"south": "front_hair", "east": "front_hair", "west": "front_hair", "north": "front_hair"},
                    "offset": {"south": (-0.18, 0.0), "north": (-0.18, 0.0), "east": (0.0, 0.0), "west": (0.0, 0.0)},
                },
                {
                    "name": "gill_r",
                    "base": AX_TEX / "Axolotl_bodies" / "gills" / "BaseGills" / "Axolotl_GillRight",
                    "color": (255, 148, 178),
                    "scale": 0.95,
                    "align_head": True,
                    "layer": {"south": "front_hair", "east": "front_hair", "west": "front_hair", "north": "front_hair"},
                    "offset": {"south": (0.18, 0.0), "north": (0.18, 0.0), "east": (0.0, 0.0), "west": (0.0, 0.0)},
                },
            ],
        },
        "Milira_Race": {
            "body_type": "Female",
            "body_scale": 1.0,
            "head_scale": 1.0,
            # Female (0.09, 0.34) + Milira (-0.07, 0.063) -> (0.02, 0.40) (let's tune visually)
            "head_offset": {"south": (0.0, 0.36), "north": (0.0, 0.36), "east": (0.02, 0.36), "west": (-0.02, 0.36)},
            "skin": SKIN_MILIRA,
            "hair_color": (252, 240, 210),  # angelic champagne-blonde hair
            "body": MI_TEX / "Milira" / "Pawn" / "Body" / "Naked_Female",
            "head": MI_TEX / "Milira" / "Pawn" / "Head" / "MiliraHead0",
            "hair": MI_TEX / "Milira" / "Pawn" / "Hair" / "HairMain" / "MiliraHair1",
            "hair_bg": MI_TEX / "Milira" / "Pawn" / "Hair" / "HairBackGround" / "MiliraHairBG1",
            "addons": [
                {
                    "name": "wing_l_bg",
                    "base": MI_TEX / "Milira" / "Pawn" / "BodyAddon" / "LeftWing" / "LeftWingBehind",
                    "color": (255, 252, 246),
                    "scale": 1.0,
                    "align_head": False,
                    "layer": {"south": "behind_body", "east": "behind_body", "west": "behind_body", "north": "in_front_body"},
                    "offset": {"south": (0.0, 0.0), "north": (0.0, 0.0), "east": (0.0, 0.0), "west": (0.0, 0.0)},
                },
                {
                    "name": "wing_r_bg",
                    "base": MI_TEX / "Milira" / "Pawn" / "BodyAddon" / "RightWing" / "RightWingBehind",
                    "color": (255, 252, 246),
                    "scale": 1.0,
                    "align_head": False,
                    "layer": {"south": "behind_body", "east": "behind_body", "west": "behind_body", "north": "in_front_body"},
                    "offset": {"south": (0.0, 0.0), "north": (0.0, 0.0), "east": (0.0, 0.0), "west": (0.0, 0.0)},
                },
                {
                    "name": "wing_l_fg",
                    "base": MI_TEX / "Milira" / "Pawn" / "BodyAddon" / "LeftWing" / "LeftWingFront",
                    "color": (255, 252, 246),
                    "scale": 1.0,
                    "align_head": False,
                    "layer": {"south": "behind_body", "east": "behind_body", "west": "behind_body", "north": "in_front_body"},
                    "offset": {"south": (0.0, 0.0), "north": (0.0, 0.0), "east": (0.0, 0.0), "west": (0.0, 0.0)},
                },
                {
                    "name": "wing_r_fg",
                    "base": MI_TEX / "Milira" / "Pawn" / "BodyAddon" / "RightWing" / "RightWingFront",
                    "color": (255, 252, 246),
                    "scale": 1.0,
                    "align_head": False,
                    "layer": {"south": "behind_body", "east": "behind_body", "west": "behind_body", "north": "in_front_body"},
                    "offset": {"south": (0.0, 0.0), "north": (0.0, 0.0), "east": (0.0, 0.0), "west": (0.0, 0.0)},
                },
                {
                    "name": "halo",
                    "base": MI_TEX / "Milira" / "Pawn" / "BodyAddon" / "HaloAdult" / "MiliraHalo10",
                    "color": (255, 224, 130),
                    "scale": 1.0,
                    "align_head": True,
                    "layer": {"south": "front_hair", "east": "front_hair", "west": "front_hair", "north": "front_hair"},
                    "offset": {"south": (0.0, -0.04), "north": (0.0, -0.04), "east": (0.0, -0.04), "west": (0.0, -0.04)},
                },
            ],
        },
        "Kiiro_Race": {
            "body_type": "Female",
            "body_scale": 1.0,
            "head_scale": 1.0,
            # Female (0.09, 0.34) + Kiiro (-0.09, -0.03) -> (0.0, 0.31)
            "head_offset": {"south": (0.0, 0.31), "north": (0.0, 0.31), "east": (0.0, 0.31), "west": (0.0, 0.31)},
            "skin": SKIN_LIGHT,
            "hair_color": (212, 200, 232),  # soft lavender-silver kiiro hair
            "body": KI_TEX / "Kiiro" / "Body" / "Naked_Female",
            "head": KI_TEX / "Kiiro" / "Head" / "KiiroHeadN1",
            "hair": KI_TEX / "Kiiro" / "Hair" / "NewHair" / "KiiroHair1",
            "hair_bg": KI_TEX / "Kiiro" / "Hair" / "NewHairBackGround" / "KiiroHairBG1",
            "addons": [
                {
                    "name": "tail",
                    "base": KI_TEX / "Kiiro" / "Addon" / "Tail" / "Tail",
                    "color": (212, 200, 232),
                    "scale": 1.0,
                    "align_head": False,
                    "layer": {"south": "behind_body", "east": "behind_body", "west": "behind_body", "north": "top_north"},
                    "offset": {"south": (0.0, 0.0), "north": (0.0, 0.0), "east": (0.0, 0.0), "west": (0.0, 0.0)},
                },
                {
                    "name": "ear_l",
                    "base": KI_TEX / "Kiiro" / "Addon" / "Ear" / "LeftEar",
                    "color": (212, 200, 232),
                    "scale": 1.0,
                    "align_head": True,
                    "layer": {"south": "front_hair", "east": "front_hair", "west": "front_hair", "north": "front_hair"},
                    "offset": {"south": (0.0, 0.0), "north": (0.0, 0.0), "east": (0.0, 0.0), "west": (0.0, 0.0)},
                },
                {
                    "name": "ear_r",
                    "base": KI_TEX / "Kiiro" / "Addon" / "Ear" / "RightEar",
                    "color": (212, 200, 232),
                    "scale": 1.0,
                    "align_head": True,
                    "layer": {"south": "front_hair", "east": "front_hair", "west": "front_hair", "north": "front_hair"},
                    "offset": {"south": (0.0, 0.0), "north": (0.0, 0.0), "east": (0.0, 0.0), "west": (0.0, 0.0)},
                },
            ],
        },
        "Alien_Miho": {
            "body_type": "Female",
            "body_scale": 1.0,
            "head_scale": 0.78,
            # Female (0.09, 0.34) + headOffsetDir: south(0,-0.05), north(0,-0.09), east(-0.06,-0.08)
            "head_offset": {"south": (0.0, 0.29), "north": (0.0, 0.25), "east": (0.03, 0.26), "west": (-0.03, 0.26)},
            "skin": SKIN_LIGHT,
            "hair_color": (244, 168, 102),  # warm golden-fox amber hair
            "body": MH_TEX / "Miho" / "ApparelVanilla" / "Naked_Female",
            "head": MH_TEX / "Miho" / "Head" / "Head1",
            "hair": MH_TEX / "Miho" / "Addon" / "Hair" / "Hair10",
            "hair_bg": MH_TEX / "Miho" / "Addon" / "HairBack" / "HairBack10",
            "addons": [
                {
                    "name": "tail",
                    "base": MH_TEX / "Miho" / "Addon" / "TailMoving" / "TailMoving",
                    "color": (244, 168, 102),
                    "scale": 0.94,
                    "align_head": False,
                    "layer": {"south": "behind_body", "east": "behind_body", "west": "behind_body", "north": "top_north"},
                    "offset": {"south": (0.0, -0.05), "north": (0.0, -0.22), "east": (0.03, -0.04), "west": (-0.03, -0.04)},
                },
                {
                    "name": "ear_l",
                    "base": MH_TEX / "Miho" / "Addon" / "EarLeft" / "Ear1",
                    "color": (244, 168, 102),
                    "scale": 0.84,
                    "align_head": True,
                    "layer": {"south": "front_hair", "east": "front_hair", "west": "front_hair", "north": "front_hair"},
                    "offset": {"south": (0.0, 0.0), "north": (0.0, 0.0), "east": (0.0, 0.0), "west": (0.0, 0.0)},
                },
                {
                    "name": "ear_r",
                    "base": MH_TEX / "Miho" / "Addon" / "EarRight" / "Ear1",
                    "color": (244, 168, 102),
                    "scale": 0.84,
                    "align_head": True,
                    "layer": {"south": "front_hair", "east": "front_hair", "west": "front_hair", "north": "front_hair"},
                    "offset": {"south": (0.0, 0.0), "north": (0.0, 0.0), "east": (0.0, 0.0), "west": (0.0, 0.0)},
                },
            ],
        },
    }


def paste_centered(
    canvas: Image.Image,
    sprite: Image.Image,
    cx: float,
    cy: float,
    size_px: int,
) -> None:
    if sprite.size != (size_px, size_px):
        sprite = sprite.resize((size_px, size_px), Image.LANCZOS)
    x0 = int(round(cx - size_px / 2.0))
    y0 = int(round(cy - size_px / 2.0))
    canvas.alpha_composite(sprite, (x0, y0))


def build_outfit_texture(
    outfit: dict[str, Any],
    target_race: str,
    direction: str,
    db: dict[str, Any],
    overrides: dict[str, Any],
) -> Image.Image:
    """Return BODY_PX x BODY_PX apparel sprite fitted to target_race via exact MeshDeformer warp."""
    owner = outfit["owner"]
    canonical_dir = "east" if direction == "west" else direction
    src_img, flipped = load_dir_tex(outfit["base"], canonical_dir)

    if outfit["use_tint"]:
        mp = load_mask_path(outfit["base"], canonical_dir, flipped)
        src_img = apply_cutout_complex(src_img, mp, outfit["color_a"], outfit["color_b"])

    if owner == target_race:
        fitted = src_img.resize((BODY_PX, BODY_PX), Image.LANCZOS)
    else:
        src_bt = db["races"][owner]["adultBodyTypes"][0]
        dst_bt = db["races"][target_race]["adultBodyTypes"][0]
        s_profs = db["races"][owner]["profiles"]
        d_profs = db["races"][target_race]["profiles"]
        s_bt_prof = s_profs.get(src_bt) or next(iter(s_profs.values()))
        d_bt_prof = d_profs.get(dst_bt) or next(iter(d_profs.values()))
        s_sil = s_bt_prof.get(canonical_dir) or s_bt_prof.get("south")
        d_sil = d_bt_prof.get(canonical_dir) or d_bt_prof.get("south")

        tuning = pa.resolve_tuning(overrides, outfit["name"], owner, src_bt, target_race, dst_bt, canonical_dir)
        fitted = pa.warp_image_mesh(src_img, s_sil, d_sil, out_size=BODY_PX, tuning=tuning or None)

    if direction == "west":
        fitted = fitted.transpose(Image.FLIP_LEFT_RIGHT)
    return fitted


def render_pawn(
    race_name: str,
    cfg: dict[str, Any],
    outfit: dict[str, Any],
    direction: str,
    db: dict[str, Any],
    overrides: dict[str, Any],
) -> Image.Image:
    """Composite a complete full-body-parts pawn on a PAWN_CANVAS x PAWN_CANVAS transparent canvas."""
    canvas = Image.new("RGBA", (PAWN_CANVAS, PAWN_CANVAS), (0, 0, 0, 0))
    bcx = PAWN_CANVAS / 2.0
    bcy = PAWN_CANVAS * 0.58  # anchor torso slightly below center so halo/ears/head have room above

    bscale = cfg["body_scale"]
    hscale = cfg["head_scale"]
    body_sz = int(round(BODY_PX * bscale))
    head_sz = int(round(BODY_PX * hscale))

    hox, hoy = cfg["head_offset"][direction]
    hcx = bcx + hox * UNIT_PX
    hcy = bcy - hoy * UNIT_PX

    def draw_addons(layer_key: str) -> None:
        for ad in cfg["addons"]:
            if ad["layer"][direction] != layer_key:
                continue
            img, _ = load_dir_tex(ad["base"], direction)
            if ad.get("color"):
                img = tint_multiply(img, ad["color"])
            sz = int(round(BODY_PX * ad["scale"]))
            ax, ay = ad["offset"][direction]
            anchor_x = hcx if ad["align_head"] else bcx
            anchor_y = hcy if ad["align_head"] else bcy
            paste_centered(canvas, img, anchor_x + ax * UNIT_PX, anchor_y - ay * UNIT_PX, sz)

    # 1. Behind-body addons (wings, tails in south/east/west)
    draw_addons("behind_body")

    # 2. Hair background (behind body/head)
    if cfg.get("hair_bg") is not None:
        hbg, _ = load_dir_tex(cfg["hair_bg"], direction)
        hbg = tint_multiply(hbg, cfg["hair_color"])
        paste_centered(canvas, hbg, hcx, hcy, head_sz)

    # 3. Body
    body_img, _ = load_dir_tex(cfg["body"], direction)
    body_img = tint_multiply(body_img, cfg["skin"])
    paste_centered(canvas, body_img, bcx, bcy, body_sz)

    # 4. Cross-fitted Apparel (exact MeshDeformer warp)
    app_img = build_outfit_texture(outfit, race_name, direction, db, overrides)
    paste_centered(canvas, app_img, bcx, bcy, body_sz)

    # 5. In-front-of-body addons (tails/wings when facing north!)
    draw_addons("in_front_body")

    # 6. Head
    head_img, _ = load_dir_tex(cfg["head"], direction)
    head_img = tint_multiply(head_img, cfg["skin"])
    paste_centered(canvas, head_img, hcx, hcy, head_sz)

    # 7. Hair (front)
    if cfg.get("hair") is not None:
        hair_img, _ = load_dir_tex(cfg["hair"], direction)
        hair_img = tint_multiply(hair_img, cfg["hair_color"])
        paste_centered(canvas, hair_img, hcx, hcy, head_sz)

    # 8. Front-hair addons (ears, gills, halo)
    draw_addons("front_hair")

    # 9. North-facing tails drawn over back hair/dress so bushy tails stay visible
    draw_addons("top_north")

    return canvas


def draw_sparkle(draw: ImageDraw.ImageDraw, cx: float, cy: float, r: float, fill: tuple[int, int, int, int]) -> None:
    """Draw a clean 4-point star sparkle ✦ matching Bodyphysics title style."""
    inner = r * 0.28
    pts = [
        (cx, cy - r),
        (cx + inner, cy - inner),
        (cx + r, cy),
        (cx + inner, cy + inner),
        (cx, cy + r),
        (cx - inner, cy + inner),
        (cx - r, cy),
        (cx - inner, cy - inner),
    ]
    draw.polygon(pts, fill=fill)


def render_title_layer() -> Image.Image:
    """Render Bodyphysics-style centered title header with gradient, thick black stroke,
    soft drop shadow, and flanking ✦ sparkles on 2x supersampled canvas."""
    layer = Image.new("RGBA", (W, H), (0, 0, 0, 0))

    # Load bold Chinese + English fonts
    font_cn_path = Path(r"C:\Windows\Fonts\msyhbd.ttc")
    font_en_path = Path(r"C:\Windows\Fonts\segoeuib.ttf")
    if not font_en_path.is_file():
        font_en_path = Path(r"C:\Windows\Fonts\arialbd.ttf")

    title_cn = "通用服装适配"
    title_en = "UNIVERSAL APPAREL CROSS-FIT"

    f_cn = ImageFont.truetype(str(font_cn_path), 82)
    f_en = ImageFont.truetype(str(font_en_path), 34)

    # Measure text
    tmp_draw = ImageDraw.Draw(layer)
    bb_cn = tmp_draw.textbbox((0, 0), title_cn, font=f_cn)
    tw_cn, th_cn = bb_cn[2] - bb_cn[0], bb_cn[3] - bb_cn[1]
    bb_en = tmp_draw.textbbox((0, 0), title_en, font=f_en)
    tw_en, th_en = bb_en[2] - bb_en[0], bb_en[3] - bb_en[1]

    cx = W // 2
    y_cn = 40
    x_cn = cx - tw_cn // 2 - bb_cn[0]

    y_en = y_cn + th_cn + 24
    x_en = cx - tw_en // 2 - bb_en[0]

    sparkle_r = 30
    sparkle_cy = y_cn + th_cn * 0.54
    sparkle_lx = cx - tw_cn / 2.0 - 46
    sparkle_rx = cx + tw_cn / 2.0 + 46

    def draw_styled_block(
        text: str,
        font: ImageFont.FreeTypeFont,
        x: int,
        y: int,
        stroke_w: int,
        grad_top: tuple[int, int, int],
        grad_bot: tuple[int, int, int],
        with_sparkles: bool = False,
    ) -> Image.Image:
        # 1. Drop shadow mask
        sh = Image.new("RGBA", (W, H), (0, 0, 0, 0))
        sd = ImageDraw.Draw(sh)
        sd.text((x + 6, y + 8), text, font=font, fill=(10, 12, 18, 210), stroke_width=stroke_w, stroke_fill=(10, 12, 18, 210))
        if with_sparkles:
            draw_sparkle(sd, sparkle_lx + 6, sparkle_cy + 8, sparkle_r + stroke_w * 0.7, (10, 12, 18, 210))
            draw_sparkle(sd, sparkle_rx + 6, sparkle_cy + 8, sparkle_r + stroke_w * 0.7, (10, 12, 18, 210))
        sh = sh.filter(ImageFilter.GaussianBlur(radius=6))

        # 2. Thick solid black outline
        out = Image.new("RGBA", (W, H), (0, 0, 0, 0))
        od = ImageDraw.Draw(out)
        od.text((x, y), text, font=font, fill=(12, 14, 18, 255), stroke_width=stroke_w, stroke_fill=(12, 14, 18, 255))
        if with_sparkles:
            draw_sparkle(od, sparkle_lx, sparkle_cy, sparkle_r + stroke_w * 0.85, (12, 14, 18, 255))
            draw_sparkle(od, sparkle_rx, sparkle_cy, sparkle_r + stroke_w * 0.85, (12, 14, 18, 255))

        # 3. Foreground vertical gradient fill (light white -> soft ice blue-gray, matching Bodyphysics)
        mask = Image.new("L", (W, H), 0)
        md = ImageDraw.Draw(mask)
        md.text((x, y), text, font=font, fill=255)
        if with_sparkles:
            draw_sparkle(md, sparkle_lx, sparkle_cy, sparkle_r, 255)
            draw_sparkle(md, sparkle_rx, sparkle_cy, sparkle_r, 255)

        bb = mask.getbbox()
        grad = Image.new("RGBA", (W, H), (0, 0, 0, 0))
        if bb:
            y0, y1 = bb[1], max(bb[1] + 1, bb[3])
            g_arr = np.zeros((H, W, 4), dtype=np.uint8)
            ys = np.arange(H, dtype=np.float32)
            t = np.clip((ys - y0) / (y1 - y0), 0.0, 1.0)[:, None]
            gt = np.array(grad_top, dtype=np.float32)[None, :]
            gb = np.array(grad_bot, dtype=np.float32)[None, :]
            rgb = (gt * (1.0 - t) + gb * t).astype(np.uint8)
            g_arr[:, :, :3] = rgb[:, None, :]
            g_arr[:, :, 3] = np.array(mask, dtype=np.uint8)
            grad = Image.fromarray(g_arr, "RGBA")

        res = Image.new("RGBA", (W, H), (0, 0, 0, 0))
        res.alpha_composite(sh)
        res.alpha_composite(out)
        res.alpha_composite(grad)
        return res

    # Main Chinese title
    layer.alpha_composite(
        draw_styled_block(
            title_cn,
            f_cn,
            x_cn,
            y_cn,
            stroke_w=10,
            grad_top=(255, 255, 255),
            grad_bot=(186, 206, 232),
            with_sparkles=True,
        )
    )
    # English subtitle
    layer.alpha_composite(
        draw_styled_block(
            title_en,
            f_en,
            x_en,
            y_en,
            stroke_w=6,
            grad_top=(242, 248, 255),
            grad_bot=(166, 190, 222),
            with_sparkles=False,
        )
    )
    return layer


def compose_stage_frame(
    title_layer: Image.Image,
    pawn_sprites: list[Image.Image],
    jump_y_px: float = 0.0,
    sx: float = 1.0,
    sy: float = 1.0,
) -> Image.Image:
    """Compose one 2x supersampled frame and downsample cleanly to 640x360."""
    frame = Image.new("RGBA", (W, H), BG_COLOR)
    frame.alpha_composite(title_layer)

    # 5 model x-positions (generous margins left & right at 1280px wide)
    xs = [164, 402, 640, 878, 1116]
    ground_y = 652  # feet baseline at 2x

    # Draw subtle ground shadows first
    sh_layer = Image.new("RGBA", (W, H), (0, 0, 0, 0))
    sd = ImageDraw.Draw(sh_layer)
    height_frac = min(1.0, max(0.0, jump_y_px / 36.0))
    sh_rx = int(round(68 * (1.0 - 0.18 * height_frac)))
    sh_ry = int(round(17 * (1.0 - 0.18 * height_frac)))
    sh_alpha = int(round(120 * (1.0 - 0.30 * height_frac)))
    for x in xs:
        sd.ellipse([x - sh_rx, ground_y - sh_ry, x + sh_rx, ground_y + sh_ry], fill=(16, 19, 25, sh_alpha))
    sh_layer = sh_layer.filter(ImageFilter.GaussianBlur(radius=4))
    frame.alpha_composite(sh_layer)

    # Draw the 5 models with squash/stretch anchored at their feet!
    base_scale = 1.54  # heroic showcase scale on 1280x720 with generous jump clearance
    for x, spr in zip(xs, pawn_sprites):
        tw = max(4, int(round(spr.width * base_scale * sx)))
        th = max(4, int(round(spr.height * base_scale * sy)))
        scaled = spr.resize((tw, th), Image.LANCZOS)
        # Feet sit around ~0.82 of PAWN_CANVAS height
        foot_offset_from_top = th * 0.80
        px = int(round(x - tw / 2.0))
        py = int(round(ground_y - jump_y_px - foot_offset_from_top))
        frame.alpha_composite(scaled, (px, py))

    return frame.resize((W_FINAL, H_FINAL), Image.LANCZOS)


def main() -> None:
    db = json.loads((ROOT / "Common" / "CrossFitProfiles" / "race_profiles.json").read_text(encoding="utf-8"))
    ov_path = ROOT / "Common" / "CrossFitProfiles" / "tuning_overrides.json"
    overrides = json.loads(ov_path.read_text(encoding="utf-8")) if ov_path.is_file() else {}
    cfgs = make_race_configs()

    print("Pre-rendering all 5 races x 5 outfits x 4 directions (100 sprites)...")
    cache: dict[tuple[int, int, int], Image.Image] = {}
    for ri, rname in enumerate(RACES):
        for oi, outfit in enumerate(OUTFITS):
            for di, dname in enumerate(DIRS):
                cache[(ri, oi, di)] = render_pawn(rname, cfgs[rname], outfit, dname, db, overrides)

    # 1. Build QA debug contact sheet: 5 rows (races) x 4 cols (S, E, N, W), each wearing a rotated outfit
    cell = 180
    sheet = Image.new("RGBA", (cell * 5, cell * 4), BG_COLOR)
    for di in range(4):
        for ri in range(5):
            oi = (ri + di) % 5
            spr = cache[(ri, oi, di)].resize((cell, cell), Image.LANCZOS)
            sheet.alpha_composite(spr, (ri * cell, di * cell))
    sheet_path = OUT_QA / "debug_contact.png"
    sheet.save(sheet_path)
    print(f"Saved contact sheet: {sheet_path}")

    # 2. Render title layer & static Preview.png (south facing, cross-fitted outfits shifted by +1 so cross-fit is immediately obvious!)
    title_layer = render_title_layer()
    preview_sprites = [cache[(ri, (ri + 1) % 5, 0)] for ri in range(5)]
    preview_img = compose_stage_frame(title_layer, preview_sprites, jump_y_px=0.0, sx=1.0, sy=1.0)
    preview_path = OUT_ABOUT / "Preview.png"
    preview_img.convert("RGB").save(preview_path, optimize=True)
    print(f"Saved static Preview.png: {preview_path} ({preview_path.stat().st_size} bytes)")

    # 3. Render animated GIF:
    #    1 jump per second!
    #    20 FPS -> exact 50ms per frame (GIF-native 10ms tick), 20 frames = exact 1.00s per jump!
    #    20 jumps = lcm(4 dirs, 5 outfits) -> 100% mathematically seamless infinite loop!
    fps = 20
    n_jumps = 20
    frames: list[Image.Image] = []

    for j in range(n_jumps):
        cur_dir = j % 4
        nxt_dir = (j + 1) % 4
        cur_shift = j % 5
        nxt_shift = (j + 1) % 5

        for fi in range(fps):
            t = fi / float(fps)  # 0.0 .. <1.0
            # Jump envelope (0.00..0.14 crouch, 0.14..0.70 airborne hop, 0.70..0.84 landing squash, 0.84..1.00 hold)
            if t < 0.14:
                u = t / 0.14
                s = math.sin(u * math.pi)
                jump_y = 0.0
                sx = 1.0 + 0.05 * s
                sy = 1.0 - 0.05 * s
                d_idx, o_shift = cur_dir, cur_shift
            elif t < 0.70:
                u = (t - 0.14) / 0.56  # 0..1 airborne
                # Cute bouncy hop peaking at u = 0.5 -> height = 34 px (at 2x, = 17px at 1x)
                jump_y = 34.0 * 4.0 * u * (1.0 - u)
                # Gentle mid-air turn squeeze around u = 0.5 (swap facing & outfit at apex!)
                spin_dist = abs(u - 0.5) / 0.16
                if spin_dist < 1.0:
                    spin_sx = 0.68 + 0.32 * (spin_dist ** 1.3)
                else:
                    spin_sx = 1.0
                stretch_sy = 1.0 + 0.04 * math.sin(u * math.pi)
                sx = spin_sx * (1.0 - 0.03 * math.sin(u * math.pi))
                sy = stretch_sy
                if u < 0.5:
                    d_idx, o_shift = cur_dir, cur_shift
                else:
                    d_idx, o_shift = nxt_dir, nxt_shift
            elif t < 0.84:
                u = (t - 0.70) / 0.14
                s = math.sin(u * math.pi)
                jump_y = 0.0
                sx = 1.0 + 0.06 * s
                sy = 1.0 - 0.06 * s
                d_idx, o_shift = nxt_dir, nxt_shift
            else:
                jump_y = 0.0
                sx, sy = 1.0, 1.0
                d_idx, o_shift = nxt_dir, nxt_shift

            sprites = [cache[(ri, (ri + o_shift) % 5, d_idx)] for ri in range(5)]
            fr = compose_stage_frame(title_layer, sprites, jump_y_px=jump_y, sx=sx, sy=sy)
            frames.append(fr.convert("RGB"))

    gif_path = OUT_ABOUT / "Cover_UniversalApparelCrossFit.gif"
    compact_gif_path = OUT_ABOUT / "Cover_Workshop_Under2MB.gif"
    ffmpeg = shutil.which("ffmpeg")
    if ffmpeg:
        print(f"Encoding HD GIF via ffmpeg ({len(frames)} frames @ {fps} fps)...")
        with tempfile.TemporaryDirectory() as td:
            tdp = Path(td)
            for idx, fr in enumerate(frames):
                fr.save(tdp / f"f_{idx:04d}.png")
            pal = tdp / "palette.png"
            subprocess.run(
                [
                    ffmpeg, "-y", "-framerate", str(fps), "-i", str(tdp / "f_%04d.png"),
                    "-vf", "palettegen=max_colors=256:stats_mode=diff",
                    str(pal),
                ],
                check=True,
                stdout=subprocess.DEVNULL,
                stderr=subprocess.DEVNULL,
            )
            subprocess.run(
                [
                    ffmpeg, "-y", "-framerate", str(fps), "-i", str(tdp / "f_%04d.png"),
                    "-i", str(pal),
                    "-lavfi", "paletteuse=dither=none:diff_mode=rectangle",
                    "-loop", "0",
                    str(gif_path),
                ],
                check=True,
                stdout=subprocess.DEVNULL,
                stderr=subprocess.DEVNULL,
            )

            # Compact Workshop GIF: full 20-jump seamless loop @ 10 fps (exact 100ms/frame), 400x225, 64 colors (< 2 MB)
            print("Encoding seamless compact Workshop GIF (20 jumps @ 10 fps, 400x225)...")
            pal_c = tdp / "palette_c.png"
            subprocess.run(
                [
                    ffmpeg, "-y", "-framerate", str(fps), "-i", str(tdp / "f_%04d.png"),
                    "-vf", "fps=10,scale=400:225:flags=lanczos,palettegen=max_colors=64:stats_mode=diff",
                    str(pal_c),
                ],
                check=True,
                stdout=subprocess.DEVNULL,
                stderr=subprocess.DEVNULL,
            )
            subprocess.run(
                [
                    ffmpeg, "-y", "-framerate", str(fps), "-i", str(tdp / "f_%04d.png"),
                    "-i", str(pal_c),
                    "-lavfi", "fps=10,scale=400:225:flags=lanczos[x];[x][1:v]paletteuse=dither=none:diff_mode=rectangle",
                    "-loop", "0",
                    str(compact_gif_path),
                ],
                check=True,
                stdout=subprocess.DEVNULL,
                stderr=subprocess.DEVNULL,
            )
    else:
        print("Quantizing and saving animated GIF via Pillow...")
        sample_strip = Image.new("RGB", (W_FINAL * 2, H_FINAL * 2))
        sample_strip.paste(frames[0], (0, 0))
        sample_strip.paste(frames[fps], (W_FINAL, 0))
        sample_strip.paste(frames[fps * 2], (0, H_FINAL))
        sample_strip.paste(frames[fps * 3], (W_FINAL, H_FINAL))
        pal_img = sample_strip.quantize(colors=256, method=Image.Quantize.MEDIANCUT)
        p_frames = [f.quantize(palette=pal_img, dither=Image.Dither.NONE) for f in frames]
        p_frames[0].save(
            gif_path,
            save_all=True,
            append_images=p_frames[1:],
            duration=int(round(1000 / fps)),
            loop=0,
            optimize=True,
        )
    print(f"Saved HD GIF: {gif_path} ({gif_path.stat().st_size / 1024:.1f} KB, {len(frames)} frames @ {fps} fps)")
    if compact_gif_path.is_file():
        print(f"Saved Compact GIF: {compact_gif_path} ({compact_gif_path.stat().st_size / 1024:.1f} KB)")

    # Save a 4-frame mid-jump / post-jump QA strip so we can visually inspect jump motion + Kiiro tail + rotation!
    qa_strip = Image.new("RGB", (W_FINAL * 2, H_FINAL * 2))
    qa_strip.paste(frames[0], (0, 0))                    # t=0.0s south grounded
    qa_strip.paste(frames[int(fps * 0.42)], (W_FINAL, 0))  # t=0.42s mid-jump apex
    qa_strip.paste(frames[fps], (0, H_FINAL))            # t=1.0s east grounded + rotated outfit
    qa_strip.paste(frames[fps * 2], (W_FINAL, H_FINAL))  # t=2.0s north grounded + rotated outfit
    qa_strip_path = OUT_QA / "debug_jump_strip.png"
    qa_strip.save(qa_strip_path)
    print(f"Saved jump QA strip: {qa_strip_path}")


if __name__ == "__main__":
    main()
