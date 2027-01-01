#!/usr/bin/env python3
"""Join recorded UI shots in the listed order and write chapter start times."""

import argparse
import json
from fractions import Fraction
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile

from PIL import Image, ImageDraw, ImageFont


FPS = 25


def run(args, **kwargs):
    result = subprocess.run(args, capture_output=True, **kwargs)
    if result.returncode:
        raise ValueError(result.stderr.decode("utf-8", errors="replace").strip())
    return result.stdout


def probe(path):
    return json.loads(run(["ffprobe", "-v", "error", "-show_streams", "-of", "json", str(path)]))["streams"]


def video_stream(streams):
    return next(s for s in streams if s["codec_type"] == "video" and not s.get("disposition", {}).get("attached_pic"))


def dimensions(stream):
    width, height = stream["width"], stream["height"]
    aspect = stream.get("sample_aspect_ratio")
    if aspect and aspect != "N/A":
        sar = Fraction(aspect.replace(":", "/"))
        if sar > 1:
            width = round(width * sar)
        elif 0 < sar < 1:
            height = round(height / sar)
    rotation = next((side["rotation"] for side in stream.get("side_data_list", []) if "rotation" in side), 0)
    return (height, width) if abs(rotation) % 180 == 90 else (width, height)


def read_shots(manifest):
    rows = json.loads(manifest.read_text(encoding="utf-8-sig"))
    if not isinstance(rows, list) or not rows:
        raise ValueError("镜头清单须为非空数组")
    for index, shot in enumerate(rows, 1):
        if not isinstance(shot, dict) or not all(isinstance(shot.get(k), str) and shot[k].strip()
                                                for k in ("file", "role", "label")):
            raise ValueError(f"第 {index} 个镜头需要 file/role/label")
        if not isinstance(shot.get("highlight", False), bool):
            raise ValueError(f"第 {index} 个镜头的 highlight 需要 true 或 false")
        shot["path"] = (manifest.parent / shot["file"]).resolve(strict=True)
        streams = probe(shot["path"])
        try:
            shot["size"] = dimensions(video_stream(streams))
        except StopIteration as error:
            raise ValueError(f"第 {index} 个镜头缺少视频流") from error
        shot["audio"] = any(s["codec_type"] == "audio" for s in streams)
    return rows


def load_font(user_font, size, text):
    fonts = [user_font] if user_font else [
        "msyh.ttc", "/System/Library/Fonts/PingFang.ttc", "NotoSansCJK-Regular.ttc",
        "/usr/share/fonts/opentype/noto/NotoSansCJK-Regular.ttc", "DejaVuSans.ttf",
    ]
    chars = {c for c in text if not c.isspace() and c.isprintable()}
    for name in fonts:
        try:
            font = ImageFont.truetype(str(name), size)
        except OSError:
            continue
        missing = bytes(font.getmask("\U0010ffff"))
        if all(bytes(font.getmask(char)) != missing for char in chars):
            return font
    raise ValueError("找不到覆盖字幕文字的字体, 请用 --font 指定字体文件")


def wrap(text, font, width):
    lines = []
    for paragraph in text.splitlines():
        line = ""
        for char in paragraph:
            if line and font.getlength(line + char) > width:
                lines.append(line)
                line = ""
            line += char
        lines.append(line)
    return lines


def even(value):
    return value + value % 2


def publish(staged, destination):
    # Exclusive creation also protects a result published by another run.
    out = destination.open("xb")
    try:
        with out, staged.open("rb") as src:
            shutil.copyfileobj(src, out)
    except BaseException:
        destination.unlink()
        raise


def compose(manifest, output, chapters, font_path):
    if output.suffix.lower() != ".mp4" or chapters.suffix.lower() != ".json":
        raise ValueError("成片使用 .mp4, 章节使用 .json")
    if output.exists() or chapters.exists():
        raise ValueError("请指定新的成片及章节路径")
    shots = read_shots(manifest)
    width = even(max(480, *(s["size"][0] for s in shots)))
    height = even(max(s["size"][1] for s in shots))
    size = min(38, max(18, width // 48))
    font = load_font(font_path, size, "".join(s["role"] + s["label"] for s in shots))
    inset = max(12, size)
    line_height = sum(font.getmetrics()) + 4
    for shot in shots:
        shot["captions"] = [(line, "#93DBE8") for line in wrap(shot["role"], font, width - 2 * inset)]
        shot["captions"] += [(line, "white") for line in wrap(shot["label"], font, width - 2 * inset)]
    band = even(2 * inset + line_height * max(len(s["captions"]) for s in shots))
    use_audio = any(s["audio"] for s in shots)
    ffmpeg = ["ffmpeg", "-hide_banner", "-loglevel", "error", "-nostdin", "-y"]
    output.parent.mkdir(parents=True, exist_ok=True)
    chapters.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="outcome-video-", dir=output.parent) as tmp:
        area = Path(tmp)
        offsets = []
        frames = 0
        for i, shot in enumerate(shots):
            canvas = Image.new("RGB", (width, band), "#102033")
            draw = ImageDraw.Draw(canvas)
            for j, (line, color) in enumerate(shot["captions"]):
                draw.text((inset, inset + line_height * j), line, font=font, fill=color, anchor="lt")
            canvas.save(area / "caption.png")
            part = area / f"v{i}.mp4"
            sw, sh = shot["size"]
            graph = (f"[0:V:0]fps={FPS},scale={sw}:{sh},setsar=1,pad={width}:{height + band}:(ow-iw)/2:0[base];"
                     f"[base][1:v]overlay=0:{height}:repeatlast=1,format=yuv420p[v]")
            run(ffmpeg + ["-i", str(shot["path"]), "-i", "caption.png", "-filter_complex", graph,
                          "-map", "[v]", "-an", "-c:v", "libx264", "-preset", "veryfast", "-crf", "17",
                          "-video_track_timescale", str(FPS * 1000), part.name], cwd=area)
            nframes = int(video_stream(probe(part))["nb_frames"])
            if nframes < 1:
                raise ValueError(f"镜头没有可播放帧: {shot['file']}")
            offsets.append({"seconds": frames / FPS, "role": shot["role"], "label": shot["label"]})
            if shot.get("highlight"):
                offsets[-1]["highlight"] = True
            frames += nframes
            if use_audio:
                audio = ["-i", str(shot["path"]), "-map", "0:a:0", "-af", "apad"] if shot["audio"] else [
                    "-f", "lavfi", "-i", "anullsrc=r=48000:cl=stereo"]
                run(ffmpeg + audio + ["-vn", "-t", str(nframes / FPS), "-ar", "48000", "-ac", "2",
                                      "-c:a", "pcm_s16le", f"a{i}.wav"], cwd=area)
        inputs = []
        for prefix, ext in ([("v", "mp4"), ("a", "wav")] if use_audio else [("v", "mp4")]):
            concat = area / f"{prefix}.txt"
            concat.write_text("".join(f"file '{prefix}{i}.{ext}'\n" for i in range(len(shots))), encoding="ascii")
            inputs += ["-f", "concat", "-safe", "1", "-i", concat.name]
        result = area / "combined.mp4"
        audio_map = ["-map", "1:a:0", "-c:a", "aac"] if use_audio else []
        run(ffmpeg + inputs + ["-map", "0:v:0", "-c:v", "copy"] + audio_map
            + ["-movflags", "+faststart", result.name], cwd=area)
        streams = probe(result)
        video = video_stream(streams)
        if (int(video["nb_frames"]) != frames or abs(float(video["duration"]) - frames/FPS) > 0.01
                or any(s["codec_type"] == "audio" for s in streams) != use_audio):
            raise ValueError("成片帧数/时长/音轨核验失败")
        staged_chapters = area / "chapters.json"
        staged_chapters.write_text(json.dumps(offsets, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
        publish(staged_chapters, chapters)
        try:
            publish(result, output)
        except BaseException:
            chapters.unlink()
            raise
    print(f"{output}: {len(shots)} shots, {frames} frames, {frames/FPS:.2f}s")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("shots", type=Path, help="Ordered JSON list of file/role/label objects")
    parser.add_argument("output", type=Path, help="New MP4 file")
    parser.add_argument("--chapters", type=Path, required=True, help="New chapter JSON file")
    parser.add_argument("--font", type=Path, help="TrueType/OpenType caption font")
    args = parser.parse_args()
    try:
        compose(args.shots.resolve(), args.output.resolve(), args.chapters.resolve(), args.font)
    except (OSError, ValueError) as error:
        sys.exit(str(error))
