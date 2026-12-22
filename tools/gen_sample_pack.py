#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""生成底座自带的示例角色包帧条（原创抽象团子，纯程序化绘制）。

用途：
  - 示例包 characters/sample_pack 的 clips/*.png 由本脚本产出，便于随时重新生成与核对；
  - 说明「clips.json 描述什么、PNG 就该是什么样」，供美术侧（美术侧）对齐帧条规格。

约束：
  - 不依赖任何现成美术素材或游戏 / 动漫 IP 元素，图形全部由几何绘制得到；
  - 只读 clips.json 的规格（frameWidth / frameHeight / frameCount / cols / category），
    按 category 决定动作形态，不改变 clips.json 内容。

用法：
    python tools/gen_sample_pack.py                          # 默认处理 characters/sample_pack
    python tools/gen_sample_pack.py --out characters/sample_pack
    python tools/gen_sample_pack.py <包目录>

依赖：Pillow（仅此脚本需要，运行期成品不依赖任何第三方库）。
"""

import json
import math
import os
import sys

from PIL import Image, ImageDraw

DEFAULT_PACK_DIR = "characters/sample_pack"

BODY = (255, 122, 162, 255)
DARK = (200, 66, 108, 255)
HILIGHT = (255, 196, 214, 215)
EYE = (40, 36, 46, 255)
WHITE = (255, 255, 255, 240)
BLUSH = (255, 148, 176, 155)


def draw_frame(width, height, sx, sy, eye_dy, smile, tilt):
    """画一帧团子：底边中心为锚点，sx/sy 是相对身体的横向 / 纵向缩放。"""
    image = Image.new("RGBA", (width, height), (0, 0, 0, 0))
    ctx = ImageDraw.Draw(image)

    cx = width / 2.0
    bottom = height - 6.0
    body_h = height * 0.68 * sy
    body_w = width * 0.62 * sx
    top = bottom - body_h

    ctx.ellipse([cx - body_w / 2, top, cx + body_w / 2, bottom], fill=BODY, outline=DARK, width=3)
    ctx.line([(cx + tilt * 8, top - 2), (cx + 7 + tilt * 11, top - int(height * 0.075))], fill=DARK, width=3)
    ctx.ellipse([cx - body_w * 0.32, top + body_h * 0.11, cx - body_w * 0.08, top + body_h * 0.29], fill=HILIGHT)

    eye_y = top + body_h * 0.36 + eye_dy
    eye_dx = body_w * 0.21
    radius = body_w * 0.072
    for sign in (-1, 1):
        ex = cx + sign * eye_dx
        ctx.ellipse([ex - radius, eye_y - radius, ex + radius, eye_y + radius], fill=EYE)
        ctx.ellipse([ex - radius * 0.38, eye_y - radius * 0.62, ex + radius * 0.12, eye_y - radius * 0.08], fill=WHITE)

    blush_y = eye_y + body_h * 0.16
    for sign in (-1, 1):
        bx = cx + sign * (eye_dx * 1.35)
        ctx.ellipse([bx - body_w * 0.09, blush_y - body_h * 0.045, bx + body_w * 0.09, blush_y + body_h * 0.045], fill=BLUSH)

    mouth_y = eye_y + body_h * 0.22
    if smile:
        ctx.arc([cx - body_w * 0.13, mouth_y - body_h * 0.05, cx + body_w * 0.13, mouth_y + body_h * 0.07],
                start=15, end=165, fill=DARK, width=3)
    else:
        ctx.line([(cx - body_w * 0.10, mouth_y), (cx + body_w * 0.10, mouth_y)], fill=DARK, width=3)

    return image


def boil(count, amp, eye, smile=True):
    """爬行 / 摇摆：整体沿正弦轻微挤压。"""
    return [(1.0 + amp * math.sin(i / count * math.tau),
             1.0 - amp * math.sin(i / count * math.tau),
             eye * math.sin(i / count * math.tau),
             smile,
             math.sin(i / count * math.tau)) for i in range(count)]


def bounce(count, smile=True):
    """跳跃 / 弹跳：起跳拉长、落地压扁。"""
    phase = [abs(math.sin(i / count * math.pi)) for i in range(count)]
    return [(1.0 + 0.06 * (1 - p), 1.0 + 0.10 * p, -2.0 * p, smile, 0.0) for p in phase]


def frame_params(clip_id, count):
    if clip_id.startswith(("crawl", "dance_shake")):
        return boil(count, 0.09, 5.0)
    if clip_id.startswith("dance_jump"):
        return bounce(count)
    if clip_id in ("intro", "outro"):
        return bounce(count)
    if clip_id.startswith("toast"):
        return bounce(count)
    if clip_id.endswith("_good"):
        return bounce(count)
    if clip_id.endswith("_bad"):
        return [(1.0, 1.0, 0.0, False, 0.0)] * count
    if clip_id == "fall":
        stretch = [(0.94, 1.06, 0.0, False, 0.0), (1.06, 0.92, 0.0, False, 0.0)]
        return [stretch[i % 2] for i in range(count)]
    if clip_id == "dizzy":
        return [(1.0 + 0.10 * (i % 2), 1.0 - 0.12 * (i % 2), 0.0, False, 0.0) for i in range(count)]
    if clip_id == "drag":
        return boil(count, 0.06, 2.0, smile=False)
    return bounce(count)


def resolve_pack_dir(argv):
    """支持 --out <目录> 与位置参数两种写法。"""
    if "--out" in argv:
        index = argv.index("--out")
        if index + 1 < len(argv):
            return argv[index + 1]
    positional = [item for item in argv if not item.startswith("-") and item not in ("--out",)]
    return positional[0] if positional else DEFAULT_PACK_DIR


def main():
    pack_dir = resolve_pack_dir(sys.argv[1:])
    clips_path = os.path.join(pack_dir, "clips.json")
    if not os.path.exists(clips_path):
        raise SystemExit(f"找不到 {clips_path}")

    with open(clips_path, encoding="utf-8") as handle:
        clips = json.load(handle)["clips"]

    made = 0
    for clip_id, spec in clips.items():
        width = int(spec["frameWidth"])
        height = int(spec["frameHeight"])
        frames = int(spec["frameCount"])
        cols = int(spec.get("cols", frames))
        strip = Image.new("RGBA", (width * cols, height), (0, 0, 0, 0))
        params = frame_params(clip_id, frames)
        for index in range(frames):
            strip.alpha_composite(draw_frame(width, height, *params[index]), (index * width, 0))
        strip.save(os.path.join(pack_dir, spec["file"]))
        made += 1

    print(f"已生成 {made} 条帧条 -> {os.path.join(pack_dir, 'clips')}")


if __name__ == "__main__":
    main()
