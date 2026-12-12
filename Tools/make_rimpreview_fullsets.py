"""Build RimPreview 'rimworld-texture' scenes (<=64 textures, <=128 draws per scene)
for complete full-outfit cross-fitting between Nivarian (涅瓦莲) and MoeLotl (萌螈).

STRICT FULL-BODY-PARTS RULE:
Never omit any race body part (eyes, horns, tails, gills, head, hair, body).
Every single pawn is rendered with ALL native body parts + complete layered outfits.
"""
from __future__ import annotations

import hashlib
import json
import os
import shutil
import subprocess
import sys
import xml.etree.ElementTree as ET
from pathlib import Path
from PIL import Image, ImageDraw, ImageFont

ROOT = Path(__file__).resolve().parents[1]
QA_DIR = ROOT / "QA" / "RimPreview"
RIMPREVIEW = Path(r"D:\rimmod\rimdevtools\rimpreview\rimpreview.py")
NIV = Path(r"D:\Steam\steamapps\workshop\content\294100\3624805128")
MOE = Path(r"D:\Steam\steamapps\workshop\content\294100\3292351432")
GAME = Path(r"D:\Steam\steamapps\common\RimWorld")

NIV_TEX_ROOTS = [
    NIV / "Content/Textures",
    NIV / "Content/ApparelConvenience/Textures",
    NIV / "Content/Military/Textures",
    NIV / "Content/MentalHarness/Textures",
    NIV / "Content/Draconiture/Textures",
    NIV / "1.7/Core/Textures",
]
MOE_TEX_ROOTS = [MOE / "Textures"]
HACF_TEX_ROOT = ROOT / "1.7" / "Textures"


def parse_vec2(s: str) -> tuple[float, float]:
    parts = [float(v.strip()) for v in s.strip("() ").split(",")]
    return parts[0], parts[1]


def find_tex_base(roots: list[Path], rel: str) -> Path | None:
    for r in roots:
        if all((r / f"{rel}_{d}.png").is_file() for d in ("south", "east", "north")):
            return r / rel
    return None


def scan_headgear(mod_root: Path, roots: list[Path]) -> dict[str, Path]:
    found: dict[str, Path] = {}
    for xp in mod_root.rglob("*.xml"):
        if "Patches" in xp.parts or "Languages" in xp.parts:
            continue
        try:
            rt = ET.parse(xp).getroot()
        except Exception:
            continue
        for td in rt.findall(".//ThingDef"):
            dn = td.findtext("defName")
            app = td.find("apparel")
            if not dn or app is None:
                continue
            wgp = app.findtext("wornGraphicPath")
            if not wgp:
                continue
            layers = [li.text for li in app.findall("layers/li") if li.text]
            bpg = [li.text for li in app.findall("bodyPartGroups/li") if li.text]
            if (
                "Overhead" in layers
                or "FullHead" in bpg
                or "UpperHead" in bpg
                or any(k in dn.lower() for k in ("helmet", "hat", "crown", "headpiece", "hood", "cap", "veil", "glasses", "headband"))
            ):
                p = find_tex_base(roots, wgp)
                if p:
                    found[dn] = p
    return found


def parse_patch_paths() -> tuple[dict[str, str], dict[str, str]]:
    patch_xml = ROOT / "1.7" / "Patches" / "CrossFit_Nivarian_MoeLotl.xml"
    rt = ET.parse(patch_xml).getroot()
    niv_on_moe: dict[str, str] = {}
    moe_on_niv: dict[str, str] = {}
    for op in rt.findall(".//li"):
        xp = op.findtext("xpath") or ""
        if "individualPaths" not in xp:
            continue
        target = niv_on_moe if "Axolotl" in xp else moe_on_niv
        for li in op.findall("value/li"):
            dn = li.findtext("key")
            vp = li.findtext("value")
            if dn and vp:
                target[dn] = vp
    return niv_on_moe, moe_on_niv


NIV_SHELL_BASE = {
    "Nivarian_WeddingDressOuter": "Nivarian_WeddingDress",
    "Apparel_NivarianFrostCrystalArmor": "Apparel_NivarianFrostCrystalArmorLiner",
    "Apparel_NivarianIceCrownArmor": "Apparel_NivarianFrostCrystalArmorLiner",
    "Apparel_NivarianSilverThreadCoat": "Apparel_NivarianSilverThreadDress",
    "Apparel_NivarianSheerLightRobe": "Apparel_NivarianSheerNightCoat",
    "Apparel_NivarianPrintPlate": "Apparel_NivarianResearchSuit",
    "Apparel_NivarianWhiteMantleOutfit": "Apparel_NivarianDailyCoat",
}

NIV_HEADGEAR_PAIR = {
    "Apparel_NivarianChefUniform": "Apparel_NivarianChefHat",
    "Apparel_NivarianDragonPlateSuit": "Apparel_NivarianDragonPlateHelmet",
    "Apparel_NivarianDraconicPlate": "Apparel_NivarianDragonPlateHelmet",
    "Apparel_NivarianFrostCrystalArmor": "Apparel_NivarianFrostCrystalHelmet",
    "Apparel_NivarianFrostPrayer": "Apparel_NivarianIceflowerHeadpiece",
    "Apparel_NivarianResearchSuit": "Apparel_NivarianIntellectualGlasses",
    "Apparel_NivarianMedicUniform": "Apparel_NivarianNurseCap",
    "Apparel_NivarianPenguinSuit": "Apparel_NivarianPenguinHood",
    "Apparel_NivarianFloralDress": "Apparel_NivarianRoseHeadpiece",
    "Nivarian_WeddingDress": "Apparel_NivarianSheerHeadVeil",
    "Nivarian_WeddingDressOuter": "Apparel_NivarianSheerHeadVeil",
    "Apparel_NivarianSnowKingSuit": "Apparel_NivarianSnowKingHeadpiece",
    "Apparel_NivarianTeacherUniform": "Apparel_NivarianTeacherSunglasses",
    "Apparel_NivarianUltraHeavyArmor": "Apparel_NivarianUltraHeavyHelmet",
    "Apparel_NivarianVacsuit": "Apparel_NivarianVacsuitHelmet",
    "Apparel_NivarianRebelOutfit": "Apparel_NivarianWorldBetrayerHeadband",
}

MOE_SHELL_BASE = {
    "Axolotl_BaihuaRobe": "Axolotl_SplendidDress",
    "Axolotl_ClearFeatherCloak": "Axolotl_CloudRobe",
    "Axolotl_FragrantSleeves": "Axolotl_SilkCheongsam",
    "Axolotl_FurShawl": "Axolotl_CasualWear",
    "Axolotl_InkGatheringRobe": "Axolotl_InkBlackLotlQiGarment",
    "Axolotl_LightCloudRobe": "Axolotl_CloudRobe",
    "Axolotl_SplendidCape": "Axolotl_SplendidDress",
    "Axolotl_StonecladCloak": "Axolotl_CragLotlQiGarment",
    "Axolotl_SumptuousWindbreaker": "Axolotl_MoeLotlSuit",
    "Axolotl_SunlitRobe": "Axolotl_FlameLotlQiGarment",
    "Axolotl_TidalWaveRobe": "Axolotl_FrostyLotlQiGarment",
    "Axolotl_WhiteSnowRobe": "Axolotl_BlossomLotlQiGarment",
}

MOE_HEADGEAR_PAIR = {
    "Axolotl_AfterglowMarriageRobe": "Axolotl_PhoenixCrown",
    "Axolotl_BaihuaRobe": "Axolotl_HundredFlowersHeaddress",
    "Axolotl_CelestialWhaleArmour": "Axolotl_CelestialWhaleCrown",
    "Axolotl_FlameVermilionBirdArmour": "Axolotl_FlameVermilionBirdCrown",
    "Axolotl_RegalPlumRobe": "Axolotl_RegalPlumHeaddress",
    "Axolotl_ScholarGarb": "Axolotl_BlackGauzeCap",
    "Axolotl_PandaPajamas": "Axolotl_PandaHeaddress",
    "Axolotl_PandaServantAttire": "Axolotl_PandaHeaddress",
    "Axolotl_InkGatheringRobe": "Axolotl_InkBlackConicalBambooHat",
    "Axolotl_InkBlackLotlQiGarment": "Axolotl_InkBlackMasks",
    "Axolotl_LightCloudRobe": "Axolotl_MoonHeaddress",
    "Axolotl_CloudRobe": "Axolotl_MoonHeaddress",
    "Axolotl_LuminousGarment": "Axolotl_Pheasant-PlumeCoronet",
    "Axolotl_CraneSongLotlQiGarment": "Axolotl_SilkRibbonTurban",
    "Axolotl_VerdantLotlQiGarment": "Axolotl_DragonFortuneHat",
    "Axolotl_FurShawl": "Axolotl_EmbroideredScarf",
    "Axolotl_CasualWear": "Axolotl_PlaidScarf",
    "Axolotl_SilkCheongsam": "Axolotl_RedSilkHairband",
    "Axolotl_SplendidDress": "Axolotl_RedSilkHairband",
    "Axolotl_MoeLotlSuit": "Axolotl_CabledScarf",
}


class RaceAssets:
    def __init__(self) -> None:
        self.bodytypes = ET.parse(GAME / "Data/Core/Defs/Misc/BodyTypeDefs/BodyTypes.xml")
        self.niv_rb = ET.parse(NIV / "1.7/Core/Defs/RaceDefs/NivarianRaceBase.xml")
        self.niv_head_rel = ET.parse(NIV / "1.7/Core/Defs/HeadTypeDefs/HeadTypeDefs.xml").find(
            ".//HeadTypeDef[defName='Nivarian_HeadType_Unisex']/graphicPath"
        ).text
        self.niv_hair_rel = ET.parse(NIV / "1.7/Core/Defs/HairDefs/NivarianHairDefs.xml").find(
            ".//HairDef[defName='NivarianHair_ShortA']/texPath"
        ).text
        self.niv_texroot = NIV / "Content/Textures"

        # Nivarian full body parts (NEVER omitted)
        self.niv_eyes_rel = "Nivarian/Race/Heads/Eyes/NivarianEyes"
        self.niv_horn_l_rel = "Nivarian/Race/Horns/F/NivarianHorn_L_Female"
        self.niv_horn_r_rel = "Nivarian/Race/Horns/F/NivarianHorn_R_Female"
        self.niv_tail_rel = "Nivarian/Race/Tails/NivarianTails"

        # MoeLotl full body parts (NEVER omitted)
        self.moe_texroot = MOE / "Textures"
        self.moe_head_rel = "Axolotl_bodies/heads/Axolotl_HeadType_1"
        self.moe_hair_rel = "Axolotl_bodies/hairs/base_hair1"
        self.moe_body_rel = "Axolotl_bodies/bodies/Naked_Thin"
        self.moe_tail_rel = "Axolotl_bodies/tails/BaseTails/Axolotl_Tail"
        self.moe_gill_l_rel = "Axolotl_bodies/gills/BaseGills/Axolotl_GillLeft"
        self.moe_gill_r_rel = "Axolotl_bodies/gills/BaseGills/Axolotl_GillRight"

    def head_offset(self, race: str, bt: str, direction: str) -> tuple[float, float]:
        hs = parse_vec2(self.bodytypes.find(f".//BodyTypeDef[defName='{bt}']/headOffset").text)
        x = hs[0] if direction == "east" else (-hs[0] if direction == "west" else 0.0)
        z = hs[1]
        if race == "Nivarian":
            dr = self.niv_rb.find(f".//headOffsetDirectional/{direction}/offset")
            if dr is not None:
                dx, dz = parse_vec2(dr.text)
                x += dx
                z += dz
        else:
            z -= 0.025
        return x, z

    def body_path(self, race: str, bt: str, d: str) -> Path:
        if race == "Nivarian":
            if bt == "Thin":
                b0 = self.niv_rb.find(".//graphicPaths/body/path").text
            else:
                b0 = self.niv_rb.find(f".//graphicPaths/body//BodyType[@For='{bt}']").text
            return self.niv_texroot / f"{b0}_{d}.png"
        return self.moe_texroot / f"{self.moe_body_rel}_{d}.png"

    def head_path(self, race: str, d: str) -> Path:
        if race == "Nivarian":
            return self.niv_texroot / f"{self.niv_head_rel}_{d}.png"
        return self.moe_texroot / f"{self.moe_head_rel}_{d}.png"

    def hair_path(self, race: str, d: str) -> Path:
        if race == "Nivarian":
            return self.niv_texroot / f"{self.niv_hair_rel}_{d}.png"
        return self.moe_texroot / f"{self.moe_hair_rel}_{d}.png"

    def race_addons(self, race: str, direction: str, hx: float, hz: float) -> list[dict]:
        """Return ALL mandatory body addons (eyes, horns, tails, gills) for the race & direction."""
        d = "east" if direction == "west" else direction
        flip_x = direction == "west"
        addons = []
        if race == "Nivarian":
            # 1. Tail (inFrontOfBody=false -> behind body on S/E/W, in front of back on North)
            tail_off = {
                "south": (0.0, 0.0),
                "north": (0.0, -0.10),
                "east": (0.0, 0.05),
                "west": (0.0, 0.05),
            }[direction]
            addons.append(dict(
                tag="niv_tail",
                path=self.niv_texroot / f"{self.niv_tail_rel}_{d}.png",
                dx=tail_off[0], dz=tail_off[1],
                size=1.5,
                y=0.052 if direction == "north" else -0.02,
                flip_x=flip_x,
                tint=[0.88, 0.90, 0.94, 1.0],
            ))
            # 2. Eyes (alignWithHead=true, inFrontOfBody=true, skip on north)
            if direction != "north":
                addons.append(dict(
                    tag="niv_eyes",
                    path=self.niv_texroot / f"{self.niv_eyes_rel}_{d}.png",
                    dx=hx, dz=hz,
                    size=1.5,
                    y=0.065,
                    flip_x=flip_x,
                    tint=[0.42, 0.68, 0.92, 1.0],
                ))
            # 3. Left & Right Horns (alignWithHead=true, inFrontOfBody=true)
            addons.append(dict(
                tag="niv_horn_l",
                path=self.niv_texroot / f"{self.niv_horn_l_rel}_{d}.png",
                dx=hx, dz=hz,
                size=1.5,
                y=0.075,
                flip_x=flip_x,
                tint=[0.90, 0.92, 0.96, 1.0],
            ))
            addons.append(dict(
                tag="niv_horn_r",
                path=self.niv_texroot / f"{self.niv_horn_r_rel}_{d}.png",
                dx=hx, dz=hz,
                size=1.5,
                y=0.076,
                flip_x=flip_x,
                tint=[0.90, 0.92, 0.96, 1.0],
            ))
        else:
            # MoeLotl: Tail + Left/Right Gills (eyes are native on Axolotl_HeadType_1)
            # HAR east tail offset (+0.25, -0.2) -> screen x = -0.25 behind east-facing body
            tail_off = {
                "south": (0.025, -0.20),
                "north": (-0.025, -0.20),
                "east": (-0.25, -0.20),
                "west": (0.25, -0.20),
            }[direction]
            addons.append(dict(
                tag="moe_tail",
                path=self.moe_texroot / f"{self.moe_tail_rel}_{d}.png",
                dx=tail_off[0], dz=tail_off[1],
                size=1.5,
                y=0.052 if direction == "north" else -0.02,
                flip_x=flip_x,
                tint=[0.98, 0.80, 0.85, 1.0],
            ))
            # Left & Right Gills (alignWithHead=true, inFrontOfBody=true, drawSize=1.0 -> 1.5*0.93=1.395 head scale)
            gill_l_off = {
                "south": (-0.20, 0.0),
                "north": (-0.20, 0.0),
                "east": (0.0, 0.0),
                "west": (0.0, 0.0),
            }[direction]
            gill_r_off = {
                "south": (0.20, 0.0),
                "north": (0.20, 0.0),
                "east": (0.0, 0.0),
                "west": (0.0, 0.0),
            }[direction]
            addons.append(dict(
                tag="moe_gill_l",
                path=self.moe_texroot / f"{self.moe_gill_l_rel}_{d}.png",
                dx=hx + gill_l_off[0], dz=hz + gill_l_off[1],
                size=1.395,
                y=0.075,
                flip_x=flip_x,
                tint=[0.96, 0.66, 0.74, 1.0],
            ))
            # Note: MoeGillR_east.png is empty; still include on south/north
            if direction in ("south", "north"):
                addons.append(dict(
                    tag="moe_gill_r",
                    path=self.moe_texroot / f"{self.moe_gill_r_rel}_{d}.png",
                    dx=hx + gill_r_off[0], dz=hz + gill_r_off[1],
                    size=1.395,
                    y=0.076,
                    flip_x=flip_x,
                    tint=[0.96, 0.66, 0.74, 1.0],
                ))
        return addons


def count_scene_budget(
    items: list[dict],
    assets: RaceAssets,
    niv_hg: dict[str, Path],
    moe_hg: dict[str, Path],
) -> tuple[int, int]:
    """Return (unique_texture_count, max_draws_per_frame)."""
    tex_paths = set()
    max_draws = 0
    for direction in ("south", "east", "north", "west"):
        d = "east" if direction == "west" else direction
        draws = 0
        for item in items:
            race, bt = item["race"], item["bt"]
            tex_paths.add(str(assets.body_path(race, bt, d)))
            tex_paths.add(str(assets.head_path(race, d)))
            tex_paths.add(str(assets.hair_path(race, d)))
            draws += 3
            for ad in assets.race_addons(race, direction, 0.0, 0.0):
                tex_paths.add(str(ad["path"]))
                draws += 1
            for rel_path in item["apparel_paths"]:
                tex_paths.add(str(HACF_TEX_ROOT / f"{rel_path}_{bt}_{d}.png"))
                draws += 1
            hg_dn = item.get("headgear")
            if hg_dn:
                hg_map = niv_hg if item["wear_source"] == "Nivarian" else moe_hg
                if hg_dn in hg_map:
                    tex_paths.add(f"{hg_map[hg_dn]}_{d}.png")
                    draws += 1
        max_draws = max(max_draws, draws)
    return len(tex_paths), max_draws


def chunk_by_budget(
    items: list[dict],
    assets: RaceAssets,
    niv_hg: dict[str, Path],
    moe_hg: dict[str, Path],
    max_textures: int = 62,
    max_draws: int = 124,
    max_items: int = 8,
) -> list[list[dict]]:
    chunks: list[list[dict]] = []
    cur: list[dict] = []
    for item in items:
        cand = cur + [item]
        ntex, ndraws = count_scene_budget(cand, assets, niv_hg, moe_hg)
        if cur and (len(cand) > max_items or ntex > max_textures or ndraws > max_draws):
            chunks.append(cur)
            cur = [item]
        else:
            cur = cand
    if cur:
        chunks.append(cur)
    return chunks


def build_scene(
    scene_path: Path,
    title: str,
    source_desc: str,
    items: list[dict],
    cols: int,
    cell_w: float,
    cell_h: float,
    ppc: int,
    assets: RaceAssets,
    niv_hg: dict[str, Path],
    moe_hg: dict[str, Path],
) -> tuple[int, int]:
    rows = (len(items) + cols - 1) // cols
    cam_w = int(round(cols * cell_w * ppc)) + 24
    cam_h = int(round(rows * cell_h * ppc)) + 24

    textures: dict[str, str] = {}
    path_to_key: dict[str, str] = {}

    def bind(fpath: Path) -> str:
        assert fpath.is_file(), f"Missing texture: {fpath}"
        rel = os.path.relpath(fpath, scene_path.parent).replace("\\", "/")
        if rel not in path_to_key:
            short_key = f"t{len(path_to_key):02d}"
            path_to_key[rel] = short_key
            textures[short_key] = rel
        return path_to_key[rel]

    frames = []
    max_draws = 0
    for i, direction in enumerate(("south", "east", "north", "west")):
        d = "east" if direction == "west" else direction
        flip_x = direction == "west"
        draws = []

        for idx, item in enumerate(items):
            r = idx // cols
            c = idx % cols
            px = (c - (cols - 1) / 2.0) * cell_w
            pz = ((rows - 1) / 2.0 - r) * cell_h - 0.04

            race = item["race"]
            bt = item["bt"]
            head_scale = 1.395 if race == "MoeLotl" else 1.5
            hx, hz = assets.head_offset(race, bt, direction)
            hair_tint = [0.95, 0.72, 0.78, 1.0] if race == "MoeLotl" else [0.56, 0.65, 0.75, 1.0]

            # 1. Body
            draws.append(dict(
                name=f"{item['label']} body",
                texture=bind(assets.body_path(race, bt, d)),
                centerXZ=[px, pz],
                sizeXZ=[1.5, 1.5],
                y=0.0,
                queue=2450,
                blend="alpha",
                flipX=flip_x,
                tintRGBA=[1, 1, 1, 1],
            ))

            # 2. Apparel layers
            for li_idx, rel_path in enumerate(item["apparel_paths"]):
                fpath = HACF_TEX_ROOT / f"{rel_path}_{bt}_{d}.png"
                draws.append(dict(
                    name=f"{item['label']} app{li_idx}",
                    texture=bind(fpath),
                    centerXZ=[px, pz],
                    sizeXZ=[1.5, 1.5],
                    y=0.02 + li_idx * 0.015,
                    queue=2450,
                    blend="alpha",
                    flipX=flip_x,
                    tintRGBA=[1, 1, 1, 1],
                ))

            # 3. Head
            draws.append(dict(
                name=f"{item['label']} head",
                texture=bind(assets.head_path(race, d)),
                centerXZ=[px + hx, pz + hz],
                sizeXZ=[head_scale, head_scale],
                y=0.06,
                queue=2450,
                blend="alpha",
                flipX=flip_x,
                tintRGBA=[1, 1, 1, 1],
            ))

            # 4. Hair
            draws.append(dict(
                name=f"{item['label']} hair",
                texture=bind(assets.hair_path(race, d)),
                centerXZ=[px + hx, pz + hz],
                sizeXZ=[head_scale, head_scale],
                y=0.07,
                queue=2450,
                blend="alpha",
                flipX=flip_x,
                tintRGBA=hair_tint,
            ))

            # 5. ALL Mandatory Race Body Addons (eyes, horns, tails, gills — NEVER omitted!)
            for ad in assets.race_addons(race, direction, hx, hz):
                draws.append(dict(
                    name=f"{item['label']} {ad['tag']}",
                    texture=bind(ad["path"]),
                    centerXZ=[px + ad["dx"], pz + ad["dz"]],
                    sizeXZ=[ad["size"], ad["size"]],
                    y=ad["y"],
                    queue=2450,
                    blend="alpha",
                    flipX=ad["flip_x"],
                    tintRGBA=ad["tint"],
                ))

            # 6. Matching Headgear
            hg_dn = item.get("headgear")
            if hg_dn:
                hg_map = niv_hg if item["wear_source"] == "Nivarian" else moe_hg
                if hg_dn in hg_map:
                    hg_base = hg_map[hg_dn]
                    draws.append(dict(
                        name=f"{item['label']} headgear",
                        texture=bind(Path(f"{hg_base}_{d}.png")),
                        centerXZ=[px + hx, pz + hz],
                        sizeXZ=[head_scale, head_scale],
                        y=0.085,
                        queue=2450,
                        blend="alpha",
                        flipX=flip_x,
                        tintRGBA=[1, 1, 1, 1],
                    ))

        max_draws = max(max_draws, len(draws))
        frames.append(dict(tick=i * 36, draws=draws))

    assert len(textures) <= 64, f"Too many textures in {scene_path.name}: {len(textures)}"
    assert max_draws <= 128, f"Too many draws in {scene_path.name}: {max_draws}"
    scene = dict(
        schemaVersion=1,
        provider="rimworld-texture",
        title=title,
        fps=1,
        scene=dict(
            camera=dict(width=cam_w, height=cam_h, pixelsPerCell=ppc),
            source=source_desc,
            textures=textures,
            frames=frames,
            backgroundRGBA=[0.16, 0.19, 0.22, 1.0],
        ),
    )
    scene_path.parent.mkdir(parents=True, exist_ok=True)
    scene_path.write_text(json.dumps(scene, indent=2, ensure_ascii=False), encoding="utf8")
    return len(textures), max_draws


def compute_subject_hash() -> str:
    h = hashlib.sha256()
    for p in sorted((ROOT / "1.7").rglob("*")):
        if p.is_file():
            h.update(p.relative_to(ROOT).as_posix().encode() + b"\0" + p.read_bytes())
    return h.hexdigest()


def render_rimpreview(scene_path: Path, out_dir: Path, subject: str) -> None:
    if out_dir.exists():
        shutil.rmtree(out_dir)
    cmd = [
        sys.executable, "-B", str(RIMPREVIEW),
        "render", str(scene_path),
        "--subject", subject,
        "--out", str(out_dir),
        "--tick", "0", "--tick", "36", "--tick", "72", "--tick", "108",
    ]
    res = subprocess.run(cmd, capture_output=True, text=True)
    if res.returncode != 0:
        raise RuntimeError(f"RimPreview failed for {scene_path.name}:\n{res.stderr}\n{res.stdout}")
    print(f"[OK] RimPreview {out_dir.name}", flush=True)


def save_jpg_copy(png_path: Path, max_w: int = 1900) -> Path:
    img = Image.open(png_path).convert("RGB")
    if img.width > max_w:
        scale = max_w / img.width
        img = img.resize((max_w, int(round(img.height * scale))), Image.Resampling.LANCZOS)
    jpg = png_path.with_suffix(".jpg")
    img.save(jpg, "JPEG", quality=88)
    return jpg


def stitch_group_master(out_dirs: list[Path], group_title: str, dest_prefix: Path) -> None:
    frame_names = [
        ("South", "00000.png"),
        ("East", "00001.png"),
        ("North", "00002.png"),
        ("West", "00003.png"),
    ]
    try:
        font = ImageFont.truetype("C:/Windows/Fonts/msyh.ttc", 20)
    except Exception:
        font = ImageFont.load_default()

    dir_imgs: list[tuple[str, Image.Image]] = []
    for dlabel, fname in frame_names:
        strips = [Image.open(od / "frames" / fname).convert("RGB") for od in out_dirs]
        max_w = max(im.width for im in strips)
        header_h = 38
        total_h = header_h + sum(im.height for im in strips)
        canvas = Image.new("RGB", (max_w, total_h), (34, 41, 48))
        draw = ImageDraw.Draw(canvas)
        draw.text((14, 8), f"{group_title}  [{dlabel}]  (Full Body Parts · RimPreview)", fill=(235, 242, 248), font=font)
        y = header_h
        for im in strips:
            canvas.paste(im, (0, y))
            y += im.height
        dir_imgs.append((dlabel, canvas))

    south_png = Path(f"{dest_prefix}_South.png")
    dir_imgs[0][1].save(south_png)
    save_jpg_copy(south_png, max_w=1800)

    gif_frames = []
    for _, im in dir_imgs:
        w = min(im.width, 1200)
        h = int(round(im.height * (w / im.width)))
        gif_frames.append(im.resize((w, h), Image.Resampling.LANCZOS).convert("P", palette=Image.Palette.ADAPTIVE))
    gif_frames[0].save(Path(f"{dest_prefix}_4Dir.gif"), save_all=True, append_images=gif_frames[1:], duration=1000, loop=0)

    tw = min(dir_imgs[0][1].width, 1000)
    th = int(round(dir_imgs[0][1].height * (tw / dir_imgs[0][1].width)))
    contact = Image.new("RGB", (tw * 2 + 12, th * 2 + 12), (24, 29, 34))
    for i, (_, im) in enumerate(dir_imgs):
        r, c = divmod(i, 2)
        contact.paste(im.resize((tw, th), Image.Resampling.LANCZOS), (c * (tw + 12), r * (th + 12)))
    contact_png = Path(f"{dest_prefix}_Contact4Dir.png")
    contact.save(contact_png)
    save_jpg_copy(contact_png, max_w=1900)
    print(f"[OK] Stitched {dest_prefix.name}", flush=True)


def main() -> None:
    only_showcase = "--showcase-only" in sys.argv
    QA_DIR.mkdir(parents=True, exist_ok=True)
    assets = RaceAssets()
    niv_hg = scan_headgear(NIV, NIV_TEX_ROOTS)
    moe_hg = scan_headgear(MOE, MOE_TEX_ROOTS)
    niv_on_moe_map, moe_on_niv_map = parse_patch_paths()
    subject = compute_subject_hash()

    # 1. Mutual Showcase (4 full sets: 2 Niv->Moe + 2 Moe->Niv, ALL body parts incl. eyes/horns/tails/gills, <=64 tex)
    sc_items = [
        dict(label="NivDragonPlate", race="MoeLotl", bt="Thin", wear_source="Nivarian",
             apparel_paths=[niv_on_moe_map["Apparel_NivarianDragonPlateSuit"]],
             headgear=NIV_HEADGEAR_PAIR.get("Apparel_NivarianDragonPlateSuit")),
        dict(label="NivMaid", race="MoeLotl", bt="Thin", wear_source="Nivarian",
             apparel_paths=[niv_on_moe_map["Apparel_NivarianMaidOutfit"]],
             headgear=None),
        dict(label="MoeMarriage(Thin)", race="Nivarian", bt="Thin", wear_source="MoeLotl",
             apparel_paths=[moe_on_niv_map["Axolotl_AfterglowMarriageRobe"]],
             headgear=MOE_HEADGEAR_PAIR.get("Axolotl_AfterglowMarriageRobe")),
        dict(label="MoeVermilion(Hulk)", race="Nivarian", bt="Hulk", wear_source="MoeLotl",
             apparel_paths=[moe_on_niv_map["Axolotl_FlameVermilionBirdArmour"]],
             headgear=MOE_HEADGEAR_PAIR.get("Axolotl_FlameVermilionBirdArmour")),
    ]
    s_comb = QA_DIR / "crossfit_mutual_showcase4_fullbody.json"
    ntex, ndraws = build_scene(
        s_comb,
        "Nivarian <-> MoeLotl Mutual Full-Body-Parts Showcase (Eyes/Horns/Tails/Gills + Full Sets)",
        "Full body parts mandatory: MoeLotl (body+tail+head+gills+hair) wearing Nivarian sets; Nivarian (body+tail+head+eyes+horns+hair) wearing MoeLotl sets.",
        sc_items, cols=2, cell_w=1.55, cell_h=1.65, ppc=168,
        assets=assets, niv_hg=niv_hg, moe_hg=moe_hg,
    )
    print(f"Showcase: {ntex} tex, {ndraws} draws/frame", flush=True)
    od_comb = QA_DIR / "Out_Mutual_Showcase_FullBody"
    render_rimpreview(s_comb, od_comb, subject)
    save_jpg_copy(od_comb / "contact.png", max_w=2000)

    if only_showcase:
        return

    # 2. Full 38 Nivarian -> MoeLotl (ALL body parts)
    niv_items = []
    for dn in sorted(niv_on_moe_map.keys()):
        layers = ([niv_on_moe_map[NIV_SHELL_BASE[dn]]] if dn in NIV_SHELL_BASE else []) + [niv_on_moe_map[dn]]
        niv_items.append(dict(
            label=dn, race="MoeLotl", bt="Thin", wear_source="Nivarian",
            apparel_paths=layers, headgear=NIV_HEADGEAR_PAIR.get(dn),
        ))
    niv_chunks = chunk_by_budget(niv_items, assets, niv_hg, moe_hg, max_textures=62, max_draws=120, max_items=8)
    niv_out_dirs = []
    for pi, chunk in enumerate(niv_chunks, 1):
        sc = QA_DIR / f"niv_on_moe_fb_p{pi}.json"
        ntex, ndraws = build_scene(
            sc,
            f"MoeLotl (Full Body Parts) wearing Nivarian sets P{pi}/{len(niv_chunks)}",
            "Full body parts mandatory (body+tail+head+gills+hair + full layered apparel + headgear).",
            chunk, cols=8, cell_w=1.42, cell_h=1.58, ppc=104,
            assets=assets, niv_hg=niv_hg, moe_hg=moe_hg,
        )
        print(f"  {sc.name}: {len(chunk)} sets, {ntex} tex, {ndraws} draws", flush=True)
        od = QA_DIR / f"Out_NivOnMoe_FB_P{pi}"
        render_rimpreview(sc, od, subject)
        niv_out_dirs.append(od)

    # 3. Full 40 MoeLotl -> Nivarian (Thin/Female/Hulk, ALL body parts)
    moe_dns = sorted(moe_on_niv_map.keys())
    moe_items = []
    for idx, dn in enumerate(moe_dns):
        bt = "Thin" if idx < 24 else ("Female" if idx < 32 else "Hulk")
        layers = ([moe_on_niv_map[MOE_SHELL_BASE[dn]]] if dn in MOE_SHELL_BASE else []) + [moe_on_niv_map[dn]]
        moe_items.append(dict(
            label=f"{dn}({bt})", race="Nivarian", bt=bt, wear_source="MoeLotl",
            apparel_paths=layers, headgear=MOE_HEADGEAR_PAIR.get(dn),
        ))
    moe_chunks = chunk_by_budget(moe_items, assets, niv_hg, moe_hg, max_textures=62, max_draws=120, max_items=8)
    moe_out_dirs = []
    for pi, chunk in enumerate(moe_chunks, 1):
        sc = QA_DIR / f"moe_on_niv_fb_p{pi}.json"
        ntex, ndraws = build_scene(
            sc,
            f"Nivarian (Full Body Parts) wearing MoeLotl sets P{pi}/{len(moe_chunks)}",
            "Full body parts mandatory (body+tail+head+eyes+horns+hair + full layered apparel + headgear).",
            chunk, cols=8, cell_w=1.42, cell_h=1.58, ppc=104,
            assets=assets, niv_hg=niv_hg, moe_hg=moe_hg,
        )
        print(f"  {sc.name}: {len(chunk)} sets, {ntex} tex, {ndraws} draws", flush=True)
        od = QA_DIR / f"Out_MoeOnNiv_FB_P{pi}"
        render_rimpreview(sc, od, subject)
        moe_out_dirs.append(od)

    stitch_group_master(niv_out_dirs, "萌螈(含尾/鳃)穿涅瓦莲 全量 38 套完整套装", QA_DIR / "Master_NivOnMoe_All38")
    stitch_group_master(moe_out_dirs, "涅瓦莲(含眼/角/尾)穿萌螈 全量 40 套完整套装", QA_DIR / "Master_MoeOnNiv_All40")
    print("ALL FULL-BODY-PARTS RIMPREVIEW SHEETS COMPLETE!", flush=True)


if __name__ == "__main__":
    main()
