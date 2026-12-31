"""Report still-frame candidates for review. Never trim media or change a manifest."""
import argparse
import json
import math
from pathlib import Path
import subprocess


def run(*args):
    return subprocess.run(args, check=True, stdout=subprocess.PIPE, encoding="utf-8").stdout


def detect(path, chapters=()):
    duration = float(run("ffprobe", "-v", "error", "-show_entries", "format=duration",
                         "-of", "default=nw=1:nk=1", str(path)))
    if not math.isfinite(duration) or duration <= 0:
        raise ValueError("无法读取录像时长")
    marks = sorted(float(c["seconds"]) for c in chapters)
    graph = ("fps=4,scale=640:-2:flags=area,format=gray,"
             "freezedetect=n=-72dB:d=5,metadata=mode=print:file=-")
    output = run("ffmpeg", "-v", "error", "-nostdin", "-i", str(path),
                 "-map", "0:v:0", "-an", "-vf", graph, "-f", "null", "-")
    candidates = []
    start = None
    # A freeze that continues to EOF has no freeze_end metadata.
    for line in [*output.splitlines(), f"lavfi.freezedetect.freeze_end={duration}"]:
        key, _, value = line.partition("=")
        if key == "lavfi.freezedetect.freeze_start":
            start = float(value)
        elif key == "lavfi.freezedetect.freeze_end" and start is not None:
            end = min(duration, float(value))
            bounds = [start, *(t for t in marks if start < t < end), end]
            for a, b in zip(bounds, bounds[1:]):
                if b - a >= 5:
                    candidates.append({"start": round(a + 1.5, 3), "end": round(b - 1, 3),
                                       "confirmed": False})
            start = None
    return {"file": path.name, "duration": duration, "candidates": candidates}


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("video", type=Path)
    parser.add_argument("--chapters", type=Path, help="按章节切分候选, 保留各章首尾")
    args = parser.parse_args()
    try:
        data = json.loads(args.chapters.read_text(encoding="utf-8-sig")) if args.chapters else []
        print(json.dumps(detect(args.video.resolve(strict=True), data), indent=2))
    except (OSError, ValueError, KeyError, TypeError, subprocess.CalledProcessError) as exc:
        parser.exit(1, f"无法分析录像 {exc}\n")
