"""潮宠 TidePet 原创角色包构建脚本（潮宠角色「涟漪 · 潮宠少女」）。

输入：art/raw/<pose>.png —— 绿幕底（#00FF00）的 Q 版角色立绘（原创设定：蓝长卷发渐变浅蓝、白色蕾丝女仆发箍、
两侧浅蓝蝴蝶结与深蓝镶白边鲸鳍状饰、白色宽领短袖、藏青百褶裙、蓝色鲸鱼尾）。
输出：characters/tidegirl/{character.json, clips.json, clips/*.png} 与 characters/active.txt。

步骤：绿幕抠像（含去绿边）→ 裁 bbox → 统一高度、底边居中贴到 200x260 透明帧 → 每段动画合成若干帧 → 横向帧条。
帧条契约见 TidePet README「角色包格式」。
"""
from __future__ import annotations

import json
import math
import os
import sys

from PIL import Image

HERE = os.path.dirname(os.path.abspath(__file__))
RAW = os.environ.get("TIDEPET_RAW") or os.path.join(HERE, "raw")
REPO = os.path.abspath(os.path.join(HERE, ".."))
CHAR_ROOT = os.path.join(REPO, "characters")
PACK_ID = "tidegirl"
PACK_DIR = os.path.join(CHAR_ROOT, PACK_ID)
CLIPS_DIR = os.path.join(PACK_DIR, "clips")

FRAME_W, FRAME_H = 200, 260
BODY_H = 232          # 角色在帧内的像素高度
BOTTOM_PAD = 8        # 脚下留白
ANCHOR_X = FRAME_W // 2


def key_green(img: Image.Image) -> Image.Image:
    """绿幕抠像：G 明显高于 R/B 视为背景；边缘做软过渡并把溢出的绿色压回。"""
    img = img.convert("RGBA")
    px = img.load()
    w, h = img.size
    for y in range(h):
        for x in range(w):
            r, g, b, _ = px[x, y]
            green_dom = g - max(r, b)
            if green_dom > 46 and g > 110:
                px[x, y] = (r, g, b, 0)
            elif green_dom > 16 and g > 90:
                # 软边：按绿色优势比例给半透明，并去掉绿色溢出
                a = int(max(0, min(255, 255 * (1.0 - (green_dom - 16) / 30.0))))
                ng = min(g, max(r, b))
                px[x, y] = (r, ng, b, a)
            else:
                # 轻微去绿溢（白衣服 / 蓝头发边缘会被绿幕染绿）
                if g > r and g > b:
                    ng = int(max(r, b) * 0.94)
                    if ng < g:
                        px[x, y] = (r, ng, b, 255)
    return img


def crop_bbox(img: Image.Image) -> Image.Image:
    alpha = img.getchannel("A")
    bbox = alpha.point(lambda v: 255 if v > 24 else 0).getbbox()
    if bbox is None:
        raise RuntimeError("empty frame after keying")
    x0, y0, x1, y1 = bbox
    pad = 2
    x0 = max(0, x0 - pad)
    y0 = max(0, y0 - pad)
    x1 = min(img.width, x1 + pad)
    y1 = min(img.height, y1 + pad)
    return img.crop((x0, y0, x1, y1))


def load_pose(name: str) -> Image.Image:
    img = Image.open(os.path.join(RAW, f"{name}.png"))
    cut = key_green(img)
    cut = crop_bbox(cut)
    scale = BODY_H / cut.height
    nw = max(1, int(round(cut.width * scale)))
    nh = BODY_H
    return cut.resize((nw, nh), Image.LANCZOS)


def place(pose: Image.Image, *, dy: float = 0, rot: float = 0, sx: float = 1.0, sy: float = 1.0,
          flip: bool = False, scale: float = 1.0) -> Image.Image:
    """把姿态图按 底边中心 做缩放/旋转/位移，落到透明帧里。"""
    img = pose
    if flip:
        img = img.transpose(Image.FLIP_LEFT_RIGHT)
    if scale != 1.0 or sx != 1.0 or sy != 1.0:
        f = scale
        nw = max(1, int(round(img.width * f * sx)))
        nh = max(1, int(round(img.height * f * sy)))
        img = img.resize((nw, nh), Image.LANCZOS)
    if abs(rot) > 0.01:
        # 以底边中心为轴旋转：先把锚点挪到画面中心旋转再挪回
        span = int(math.hypot(img.width, img.height)) + 8
        temp = Image.new("RGBA", (span, span), (0, 0, 0, 0))
        ox = (span - img.width) // 2
        oy = (span - img.height) // 2
        temp.alpha_composite(img, (ox, oy))
        anchor = (span // 2, span // 2)
        temp = temp.rotate(-rot, resample=Image.BICUBIC, center=anchor)
        # 旋转后仍以底边中心对齐：把它当作新图，底边取旋转中心下方 (img.height/2)
        half = img.height // 2
        crop_box = (0, span // 2 - half, span, span // 2 + half)
        img = temp.crop(crop_box)

    frame = Image.new("RGBA", (FRAME_W, FRAME_H), (0, 0, 0, 0))
    x = int(round(ANCHOR_X - img.width / 2))
    y = int(round(FRAME_H - BOTTOM_PAD - img.height - dy))
    frame.alpha_composite(img, (x, y))
    return frame


def strip(frames: list[Image.Image]) -> Image.Image:
    out = Image.new("RGBA", (FRAME_W * len(frames), FRAME_H), (0, 0, 0, 0))
    for i, f in enumerate(frames):
        out.alpha_composite(f, (i * FRAME_W, 0))
    return out


def main() -> int:
    os.makedirs(CLIPS_DIR, exist_ok=True)
    poses = {
        "stand": load_pose("stand"),
        "cheer": load_pose("cheer"),
        "fall": load_pose("fall"),
        "dizzy": load_pose("dizzy"),
        "drink": load_pose("drink"),
        "good": load_pose("good"),
        "bad": load_pose("bad"),
        "call": load_pose("call"),
        "outro": load_pose("outro"),
        "drag": load_pose("drag"),
    }

    clips: dict[str, dict] = {}

    def add(clip_id: str, category: str, frames: list[Image.Image], durations: list[int], *,
            loop: bool, hold_last: bool, ratio: float = 1.0, **extra) -> None:
        assert len(frames) == len(durations)
        strip(frames).save(os.path.join(CLIPS_DIR, f"{clip_id}.png"), optimize=True)
        entry = {
            "file": f"clips/{clip_id}.png",
            "frameWidth": FRAME_W,
            "frameHeight": FRAME_H,
            "cols": len(frames),
            "frameCount": len(frames),
            "durationsMs": durations,
            "loop": loop,
            "holdLast": hold_last,
            "heightRatioToStanding": ratio,
            "category": category,
        }
        entry.update(extra)
        clips[clip_id] = entry

    p = poses
    # 爬行：站立姿态 4 帧小步起伏
    add("crawl", "crawl", [
        place(p["stand"]),
        place(p["stand"], dy=4, rot=2.5),
        place(p["stand"], dy=7, rot=0),
        place(p["stand"], dy=3, rot=-2.5),
    ], [130, 130, 130, 130], loop=True, hold_last=False)

    # 出场：由小到大弹出 + 欢呼两帧
    add("intro", "intro", [
        place(p["stand"], scale=0.45),
        place(p["stand"], scale=0.70),
        place(p["stand"], scale=0.92),
        place(p["cheer"], scale=1.05, dy=8),
        place(p["cheer"], scale=1.08, dy=18, rot=3),
        place(p["stand"], dy=4),
    ], [90, 90, 90, 110, 130, 120], loop=False, hold_last=True, ratio=1.08)

    # 退场：打哈欠慢慢沉下去（帧内下移 + 轻微压扁）
    add("outro", "outro", [
        place(p["outro"]),
        place(p["outro"], dy=-2, sy=0.97),
        place(p["outro"], dy=-5, sy=0.93),
        place(p["outro"], dy=-8, sy=0.88, sx=1.05),
        place(p["outro"], dy=-10, sy=0.86, sx=1.06),
    ], [150, 150, 160, 180, 260], loop=False, hold_last=True)

    # 被拎起：左右晃
    add("drag", "drag", [
        place(p["drag"], rot=-5, dy=4),
        place(p["drag"], rot=5, dy=1),
    ], [150, 150], loop=True, hold_last=False, ratio=1.06)

    # 下坠：单帧慌张
    add("fall", "fall", [place(p["fall"])], [120], loop=True, hold_last=False, ratio=1.06)

    # 眩晕：左右摇晃
    add("dizzy", "dizzy", [
        place(p["dizzy"], rot=-7, sx=0.99),
        place(p["dizzy"], rot=7, sx=0.99),
    ], [160, 160], loop=True, hold_last=False)

    # 招呼：挥手
    add("call", "call", [
        place(p["call"], rot=-5),
        place(p["call"], rot=0, dy=4),
        place(p["call"], rot=5),
        place(p["call"], rot=0, dy=2),
    ], [170, 170, 170, 170], loop=True, hold_last=False)

    # 喝饮料 3 档（一档比一档雀跃）
    add("toast_1", "toast", [
        place(p["drink"]),
        place(p["drink"], dy=3),
    ], [220, 220], loop=False, hold_last=True, tier=1)
    add("toast_2", "toast", [
        place(p["drink"]),
        place(p["drink"], dy=6, rot=3),
        place(p["drink"], dy=2),
    ], [180, 180, 180], loop=False, hold_last=True, tier=2)
    add("toast_3", "toast", [
        place(p["drink"], dy=3),
        place(p["cheer"], dy=6, scale=0.97),
        place(p["drink"]),
        place(p["cheer"], dy=10, scale=1.0),
    ], [150, 170, 150, 200], loop=False, hold_last=True, tier=3)

    # 结果 good / bad × 3 档
    for tier in (1, 2, 3):
        amp = 4 * tier
        add(f"result_{tier}_good", "result", [
            place(p["good"], dy=amp),
            place(p["good"], dy=0, rot=0 if tier == 1 else 3),
            place(p["good"], dy=amp * 0.7, scale=1.0 + 0.01 * tier),
        ], [170, 190, 210], loop=False, hold_last=True, tier=tier, mood="good")
        add(f"result_{tier}_bad", "result", [
            place(p["bad"], rot=-3 * tier * 0.5),
            place(p["bad"], rot=3 * tier * 0.5, dy=2),
            place(p["bad"], rot=0, dy=4, sy=0.97),
        ], [170, 190, 210], loop=False, hold_last=True, tier=tier, mood="bad")

    # 跳舞：jump × 2
    add("dance_jump_1", "music", [
        place(p["cheer"], dy=2, sy=0.96, sx=1.04),
        place(p["cheer"], dy=10),
        place(p["cheer"], dy=22, scale=1.03),
        place(p["cheer"], dy=8),
    ], [125, 125, 125, 125], loop=True, hold_last=False, beatsPerCycle=1, accentFrameIndex=2, ratio=1.08)

    add("dance_jump_2", "music", [
        place(p["cheer"], dy=2, rot=-5),
        place(p["cheer"], dy=12, rot=0),
        place(p["cheer"], dy=22, rot=5, scale=1.03),
        place(p["cheer"], dy=10, rot=2),
    ], [125, 125, 125, 125], loop=True, hold_last=False, beatsPerCycle=1, accentFrameIndex=2, ratio=1.08)

    # 跳舞：shake × 2
    add("dance_shake_1", "music", [
        place(p["stand"], rot=-6, dy=2),
        place(p["stand"], rot=0, dy=0),
        place(p["stand"], rot=6, dy=2),
        place(p["stand"], rot=0, dy=0),
    ], [125, 125, 125, 125], loop=True, hold_last=False, beatsPerCycle=2, accentFrameIndex=0)

    add("dance_shake_2", "music", [
        place(p["cheer"], rot=-5, dy=4),
        place(p["cheer"], rot=0, dy=8),
        place(p["cheer"], rot=5, dy=4),
        place(p["cheer"], rot=0, dy=8),
    ], [125, 125, 125, 125], loop=True, hold_last=False, beatsPerCycle=2, accentFrameIndex=0, ratio=1.08)

    # 重整字段顺序与键名（与 sample_pack/clips.json 的 camelCase 保持一致）
    manifest = {
        "schemaVersion": 1,
        "id": PACK_ID,
        "displayName": "涟漪 · 潮宠少女",
        "author": "TidePet 原创角色组",
        "version": "1.0.0",
        "standingHeightPx": 160,
        "anchor": "bottom-center",
    }
    with open(os.path.join(PACK_DIR, "character.json"), "w", encoding="utf-8") as f:
        json.dump(manifest, f, ensure_ascii=False, indent=2)
        f.write("\n")

    # 把驼峰/下划线两种别名都规整：底座字段名以 sample_pack/clips.json 为准（camelCase）
    rename = {
        "file": "file",
        "frameWidth": "frameWidth",
        "frameHeight": "frameHeight",
        "cols": "cols",
        "frameCount": "frameCount",
        "durationsMs": "durationsMs",
        "loop": "loop",
        "holdLast": "holdLast",
        "heightRatioToStanding": "heightRatioToStanding",
        "category": "category",
        "tier": "tier",
        "mood": "mood",
        "beatsPerCycle": "beatsPerCycle",
        "accentFrameIndex": "accentFrameIndex",
    }
    alias = {
        "beats_per_cycle": "beatsPerCycle",
        "accent_frame_index": "accentFrameIndex",
    }
    cleaned: dict[str, dict] = {}
    for cid, entry in clips.items():
        fixed = {}
        for k, v in entry.items():
            k2 = alias.get(k, k)
            if k2 in rename:
                fixed[rename[k2]] = v
        cleaned[cid] = fixed

    with open(os.path.join(PACK_DIR, "clips.json"), "w", encoding="utf-8") as f:
        json.dump({"schemaVersion": 1, "clips": cleaned}, f, ensure_ascii=False, indent=2)
        f.write("\n")

    with open(os.path.join(CHAR_ROOT, "active.txt"), "w", encoding="utf-8") as f:
        f.write(PACK_ID + "\n")

    total = sum(os.path.getsize(os.path.join(CLIPS_DIR, f)) for f in os.listdir(CLIPS_DIR))
    print(f"pack={PACK_ID} clips={len(cleaned)} frames={sum(c['frameCount'] for c in cleaned.values())} "
          f"bytes={total}")
    for cid, c in cleaned.items():
        print(f"  {cid}: {c['frameCount']}f {c['frameWidth']}x{c['frameHeight']} cat={c['category']}")
    return 0


if __name__ == "__main__":
    sys.exit(main())