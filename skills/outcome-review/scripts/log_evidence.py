"""Capture a command's merged output or select numbered excerpts from a real log."""
import argparse
import codecs
import hashlib
import io
import json
import re
import subprocess
import sys
from datetime import datetime, timezone
from pathlib import Path


CONTEXT = 10


def now():
    return datetime.now(timezone.utc).isoformat(timespec="milliseconds")


def capture(directory, command):
    directory = Path(directory).resolve()
    directory.mkdir(mode=0o700, parents=True, exist_ok=False)
    digest = hashlib.sha256()
    started = now()
    cwd = str(Path.cwd())
    with (directory / "output.log").open("xb") as output:
        with subprocess.Popen(command, stdout=subprocess.PIPE, stderr=subprocess.STDOUT) as proc:
            for block in iter(lambda: proc.stdout.read(65536), b""):
                output.write(block)
                digest.update(block)
            code = proc.wait()
    meta = dict(command=command, cwd=cwd, started=started, finished=now(),
                exit_code=code, sha256=digest.hexdigest())
    metadata_path = directory / "run.json"
    with metadata_path.open("x", encoding="utf-8") as meta_file:
        json.dump(meta, meta_file, ensure_ascii=False, indent=2)
        meta_file.write("\n")
    print(metadata_path)
    return code


def required_text(mapping, key):
    value = mapping.get(key)
    if not isinstance(value, str) or not value.strip():
        raise ValueError(f"{key} must be a non-empty string")
    return value


def line_numbers(spec, key, required):
    value = spec.get(key, [])
    if not isinstance(value, list) or (required and not value):
        raise ValueError(f"{key} must contain source line numbers")
    if any(type(number) is not int or number < 1 for number in value):
        raise ValueError(f"{key} accepts positive integer line numbers")
    return set(value)


def sources(spec, base):
    if ("run" in spec) == ("source" in spec):
        raise ValueError("Select exactly one run or source")
    if "source" in spec:
        return base / required_text(spec, "source"), {"origin": required_text(spec, "origin")}, None

    manifest = base / required_text(spec, "run")
    with manifest.open(encoding="utf-8-sig") as stream:
        meta = json.load(stream)
    if not isinstance(meta, dict):
        raise ValueError("Invalid capture metadata")
    provenance = {key: required_text(meta, key) for key in ("cwd", "started", "finished")}
    command = meta.get("command")
    if not isinstance(command, list) or not command or not all(isinstance(arg, str) for arg in command):
        raise ValueError("Capture metadata needs the original command arguments")
    if type(meta.get("exit_code")) is not int:
        raise ValueError("Capture metadata needs the actual exit_code")
    digest = required_text(meta, "sha256")
    if not re.fullmatch(r"[0-9a-fA-F]{64}", digest):
        raise ValueError("Invalid capture SHA-256")
    provenance.update(command=command, exit_code=meta["exit_code"])
    return manifest.parent / "output.log", provenance, digest.lower()


class DigestReader(io.RawIOBase):
    """Hash the same bytes that the text decoder consumes, including any BOM."""

    def __init__(self, raw, digest):
        super().__init__()
        self.raw = raw
        self.digest = digest

    def readable(self):
        return True

    def readinto(self, buffer):
        count = self.raw.readinto(buffer)
        self.digest.update(memoryview(buffer)[:count])
        return count


def excerpt(spec, base_dir):
    label = required_text(spec, "label")
    focus = line_numbers(spec, "lines", required=True)
    redacted = line_numbers(spec, "redact_lines", required=False)
    path, provenance, expected_digest = sources(spec, Path(base_dir))
    if path.name.splitlines() != [path.name]:
        raise ValueError("The source filename must fit on one line")
    encoding = spec.get("encoding", "utf-8-sig")
    if not isinstance(encoding, str) or not encoding:
        raise ValueError("encoding must name a text encoding")
    codecs.lookup(encoding)
    windows = []
    for number in sorted(focus):
        start, end = max(1, number - CONTEXT), number + CONTEXT
        if windows and start <= windows[-1]["end"] + 1:
            windows[-1]["end"] = end
        else:
            windows.append({"start": start, "end": end, "lines": []})

    digest = hashlib.sha256()
    total, index = 0, 0
    with path.open("rb") as raw:
        buffer = io.BufferedReader(DigestReader(raw, digest))
        with io.TextIOWrapper(buffer, encoding=encoding, errors="strict", newline=None) as text:
            for total, line in enumerate(text, 1):
                if index < len(windows) and total > windows[index]["end"]:
                    index += 1
                if index < len(windows) and total >= windows[index]["start"]:
                    value = "[已遮挡]" if total in redacted else line.removesuffix("\n")
                    windows[index]["lines"].append({"number": total, "text": value, "focus": total in focus})

    if max(focus | redacted) > total:
        raise ValueError(f"Selected line exceeds {path.name} ({total} lines)")
    actual = digest.hexdigest()
    if expected_digest and expected_digest != actual:
        raise ValueError(f"Captured bytes no longer match SHA-256 for {path.name}")
    windows[-1]["end"] = min(windows[-1]["end"], total)
    return dict(label=label, source=path.name, sha256=actual, total_lines=total,
                provenance=provenance, windows=windows)


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    sub = parser.add_subparsers(dest="action", required=True)
    run = sub.add_parser("capture", help="Capture a new acceptance run")
    run.add_argument("directory", help="New private working directory")
    run.add_argument("command", nargs=argparse.REMAINDER, metavar="command")
    args = parser.parse_args(argv)
    command = args.command
    if command[:1] == ["--"]:
        command = command[1:]
    if not command:
        parser.error("Specify an executable and arguments after --")
    try:
        code = capture(args.directory, command)
    except OSError as exc:
        parser.exit(1, f"{exc}\n")
    return code if code >= 0 else 128 - code


if __name__ == "__main__":
    sys.exit(main())
