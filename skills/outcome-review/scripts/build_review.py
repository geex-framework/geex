"""Build a portable, read-only acceptance review from real media and log sources."""
import argparse
import csv
from html import escape
import json
import math
from pathlib import Path
import re
import sys
from tempfile import NamedTemporaryFile
from urllib.parse import urlsplit
from zipfile import ZIP_DEFLATED, ZipFile

from log_evidence import excerpt
from review_evidence import Media, check_keys, field, render_data, render_image


def load_json(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def render_live_access(access):
    if access is None:
        return '<p class="meta">此录像未记录交互验证入口.</p>'
    check_keys(access, "url note unavailable", "live_access")
    if "unavailable" in access:
        if "url" in access:
            raise ValueError("live_access 的 url 与 unavailable 只能填写一项")
        return f'<p>交互验证受阻: {field(access, "unavailable")}</p>'

    url = access.get("url")
    if not isinstance(url, str) or any(c.isspace() or ord(c) < 32 or c == "\\" for c in url):
        raise ValueError("live_access.url 需要填写完整且已编码的访问地址")
    parts = urlsplit(url)
    web_entry = parts.scheme in {"http", "https"} and parts.hostname and parts.port != 0
    local_page = (parts.scheme == "file" and parts.port is None and url.lower().startswith("file://")
                  and parts.path.startswith("/") and parts.path.lower().endswith((".html", ".htm")))
    if not (web_entry or local_page) or parts.username is not None:
        raise ValueError("live_access.url 需要不含凭据的 HTTP(S) 地址或本地 HTML 文件地址")
    note = f' <span>{field(access, "note")}</span>' if "note" in access else ""
    return (f'<p><a href="{escape(url)}" target="_blank" rel="noopener noreferrer">'
            f'进入录屏环境</a>{note}</p>')


def flag(obj, key):
    value = obj.get(key, False)
    if not isinstance(value, bool):
        raise ValueError(f"{key} 需要 true 或 false")
    return value


def timestamp(value):
    return type(value) in (int, float) and math.isfinite(value) and value >= 0


def confirmed_waits(video, chapters):
    waits = video.get("waits", [])
    if not isinstance(waits, list):
        raise ValueError("waits 需要按时间排列的数组")
    if waits and flag(video, "realtime"):
        raise ValueError("实时取证录像须保留完整时序")
    ranges = []
    for wait in waits:
        if not isinstance(wait, dict) or not flag(wait, "confirmed"):
            raise ValueError("仅可跳过录制者已核实且 confirmed 为 true 的等待区间")
        check_keys(wait, "start end confirmed", "waits")
        start, end = wait["start"], wait["end"]
        if not timestamp(start) or not timestamp(end) or end <= start or (ranges and start < ranges[-1][1]):
            raise ValueError("等待区间须非负/递增且互不重叠")
        if any(start <= chapter["seconds"] < end for chapter in chapters):
            raise ValueError("等待区间不能覆盖章节起点")
        ranges.append((start, end))
    return escape(json.dumps(ranges))


def render_video(video, element_id, manifest_dir, media, live_access):
    check_keys(video, "file title label viewport live_access chapters chapters_file waits realtime", element_id)
    path = media.add(video["file"], {".mp4", ".webm"})
    url = media.url(path)
    if "chapters_file" in video and "chapters" in video:
        raise ValueError("请选择章节文件或内嵌章节")
    chapters = (load_json(manifest_dir / video["chapters_file"]) if "chapters_file" in video
                else video.get("chapters", []))
    if not isinstance(chapters, list) or any(not isinstance(c, dict) for c in chapters):
        raise ValueError("章节需要按时间排列的对象数组")
    buttons = []
    previous = -1
    for item in chapters:
        check_keys(item, "seconds role label highlight", f"{element_id} 章节")
        pos = item["seconds"]
        if not timestamp(pos) or pos <= previous:
            raise ValueError("章节秒数须非负且递增")
        previous = pos
        mins, secs = divmod(int(pos), 60)
        role = escape(item.get("role", ""))
        mark = ' data-highlight="true"' if flag(item, "highlight") else ""
        buttons.append(f'<li><button type="button" data-player="{element_id}" data-at="{pos}"{mark}>'
                       f'<time>{mins}:{secs:02d}</time><span>{field(item, "label")}</span>'
                       f'<small>{role}</small></button></li>')
    chapter_list = '<ol class="chapters">' + "".join(buttons) + "</ol>" if buttons else ""
    label = escape(video.get("title") or video.get("label") or path.name)
    waits = confirmed_waits(video, chapters)
    realtime = "true" if flag(video, "realtime") else "false"
    return (f'<div class="media" id="{element_id}" data-file="{url}" data-label="{label}" '
            f'data-waits="{waits}" data-realtime="{realtime}">'
            f'<p><button type="button" data-player="{element_id}" data-at="0">播放录像</button> '
            f'<a href="{url}">{escape(path.name)}</a></p>'
            f'{render_live_access(live_access)}{chapter_list}</div>')


def player_fragment():
    assets = Path(__file__).resolve().parent.parent / "assets"
    vendor = assets / "vendor" / "media-chrome-4.17.0"
    license_text = (vendor / "LICENSE").read_text(encoding="utf-8")
    library = (vendor / "index.js").read_text(encoding="utf-8")
    # DevTools cannot resolve the release source map from a single offline HTML.
    library = library.removesuffix("//# sourceMappingURL=index.js.map\n")
    library = re.sub(r"</script", r"<\\/script", library, flags=re.I)
    component = (assets / "player.html").read_text(encoding="utf-8")
    return (f'<script>/*! Media Chrome 4.17.0\n{license_text}*/\n{library}\n</script>\n'
            + component)



def render_log(log, element_id):
    provenance = log["provenance"]
    if "command" in provenance:
        args = escape(json.dumps(provenance["command"], ensure_ascii=False))
        meta = (f'<dt>命令参数</dt><dd><code>{args}</code></dd>'
                f'<dt>工作目录</dt><dd>{escape(provenance["cwd"])}</dd>'
                f'<dt>运行时间</dt><dd>{escape(provenance["started"])} — {escape(provenance["finished"])}</dd>'
                f'<dt>退出码</dt><dd>{int(provenance["exit_code"])}</dd>')
    else:
        meta = f'<dt>来源</dt><dd>{escape(provenance["origin"])}</dd>'
    windows = log["windows"]
    links = []
    sections = []
    last_line = 0
    for window in windows:
        if window["start"] > last_line + 1:
            sections.append(f'<p class="gap">省略第 {last_line+1}–{window["start"]-1} 行</p>')
        last_line = window["end"]
        rows = []
        for line in window["lines"]:
            num = line["number"]
            anchor = f'{element_id}-L{num}'
            css, marker = (" focus", "▶") if line["focus"] else ("", "")
            if line["focus"]:
                links.append(f'<a href="#{anchor}">L{num}</a>')
            rows.append(f'<div class="line{css}" id="{anchor}"><span class="num" aria-label="第 {num} 行">'
                        f'{num}</span><span class="marker" aria-hidden="true">{marker}</span>'
                        f'<code>{escape(line["text"])}</code></div>')
        sections.append('<div class="codeblock" tabindex="0" aria-label="只读日志摘录"><div>'
                        + "".join(rows) + '</div></div>')
    if last_line < log["total_lines"]:
        sections.append(f'<p class="gap">省略第 {last_line+1}–{log["total_lines"]} 行</p>')
    return (f'<article class="log" id="{element_id}"><h3>{escape(log["label"])}</h3><p>{escape(log["source"])}'
            f' · 原始输出 {log["total_lines"]} 行</p><details><summary>取证信息</summary><dl>{meta}'
            f'<dt>原始字节 SHA-256</dt><dd><code>{escape(log["sha256"])}</code></dd></dl></details>'
            '<div class="anchors"><span>重点行</span>'+" ".join(links)+'</div>'
            + "".join(sections) + '</article>')


def build(manifest, output, archive, media_root=None):
    manifest = manifest.resolve(strict=True)
    output = output.resolve()
    public_dir = output.parent
    if media_root is not None and archive:
        raise ValueError("本机引用模式不打包. 如需 ZIP, 请按交付目录组织媒体")
    media_root = public_dir if media_root is None else media_root.resolve(strict=True)
    if media_root != public_dir and not media_root.is_dir():
        raise ValueError("--media-root 应指向已有媒体目录")
    if output.suffix.lower() != ".html" or (archive and archive.suffix.lower() != ".zip"):
        raise ValueError("请使用 .html 审阅入口和 .zip 压缩包")
    data = load_json(manifest)
    check_keys(data, "title candidate environment time live_access branches limitations", "清单")
    title = field(data, "title")
    branches = data["branches"]
    if not isinstance(branches, list) or not branches:
        raise ValueError("请至少提供一个审阅分支")
    nav, pages = [], []
    media = Media(media_root, public_dir)
    inputs = {manifest}
    for i, branch in enumerate(branches, 1):
        key = f"branch-{i}"
        check_keys(branch, "title status expected observed videos images data logs", f"分支 {i}")
        name, status = field(branch, "title"), field(branch, "status")
        parts, kinds, links = [], [], []

        def items(kind, label, prefix):
            specs = branch.get(kind, [])
            if not isinstance(specs, list) or any(not isinstance(spec, dict) for spec in specs):
                raise ValueError(f"分支 {i} 的 {kind} 需要对象数组")
            if specs:
                kinds.append(label)
                links.append(f'<a href="#{prefix}-{i}-1">{label} {len(specs)}</a>')
            return enumerate(specs, 1)

        for n, video in items("videos", "录像", "video"):
            if "chapters_file" in video:
                inputs.add((manifest.parent / video["chapters_file"]).resolve())
            access = video.get("live_access", data.get("live_access"))
            parts.append(render_video(video, f"video-{i}-{n}", manifest.parent, media, access))
        for n, item in items("images", "截图", "image"):
            parts.append(render_image(item, f"image-{i}-{n}", media))
        for n, item in items("data", "数据", "data"):
            parts.append(render_data(item, f"data-{i}-{n}", manifest.parent, inputs))
        for n, spec in items("logs", "日志", "log"):
            check_keys(spec, "label source run origin lines redact_lines encoding", f"log-{i}-{n}")
            for k in ("source", "run"):
                if k in spec:
                    inputs.add((manifest.parent / spec[k]).resolve())
            parts.append(render_log(excerpt(spec, manifest.parent), f"log-{i}-{n}"))
        if not parts and status not in {"阻塞", "未执行"}:
            raise ValueError(f"分支 {i} 的结论缺少录像/截图/结构化数据或真实日志")
        nav.append(f'<a href="#{key}" data-nav="{key}" data-status="{status}"><span>{name}</span>'
                   f'<small>{status}</small><span class="kinds">{" / ".join(kinds)}</span></a>')
        jumps = '<div class="jumps">' + "".join(links) + '</div>' if len(links) > 1 else ""
        pages.append(f'<section class="branch" id="{key}" data-status="{status}"><header><h2>{name}</h2>'
                     f'<span class="status">{status}</span></header><dl><dt>预期</dt>'
                     f'<dd>{field(branch, "expected")}</dd><dt>实测</dt>'
                     f'<dd>{field(branch, "observed")}</dd></dl>'+jumps+"".join(parts)+"</section>")
    template = (Path(__file__).resolve().parent.parent / "assets" / "reader.html").read_text(encoding="utf-8")
    meta = " · ".join(field(data, k) for k in ("candidate", "environment", "time") if k in data)
    limits = "".join(f'<li>{escape(item)}</li>' for item in data.get("limitations", []))
    replacements = {"TITLE":title, "META":meta, "NAV":"".join(nav), "PAGES":"".join(pages),
                    "PLAYER":player_fragment() if any(b.get("videos") for b in branches) else "",
                    "LIMITS":'<aside><h2>验收范围与限制</h2><ul>'+limits+'</ul></aside>' if limits else ""}
    # Substitute the template once so even a template marker in a log stays literal.
    html = re.sub(r"@@([A-Z]+)@@", lambda m: replacements[m[1]], template)
    if output in inputs or (archive and archive.resolve() in inputs):
        raise ValueError("输出路径与证据输入冲突")
    public_dir.mkdir(parents=True, exist_ok=True)
    with NamedTemporaryFile(dir=public_dir, delete=False) as temp:
        html_path = Path(temp.name)
    try:
        html_path.write_bytes(html.encode("utf-8"))
        html_path.replace(output)
    finally:
        html_path.unlink(missing_ok=True)
    if archive:
        archive.parent.mkdir(parents=True, exist_ok=True)
        with NamedTemporaryFile(dir=archive.parent, delete=False) as temp:
            zip_path = Path(temp.name)
        try:
            with ZipFile(zip_path, "w", ZIP_DEFLATED) as package:
                package.writestr(output.name, html.encode("utf-8"))
                for item in sorted(media.files):
                    package.write(item, arcname=item.relative_to(public_dir).as_posix())
            zip_path.replace(archive)
        finally:
            zip_path.unlink(missing_ok=True)


def main():
    if sys.argv[1:] == ["--player-fragment"]:
        sys.stdout.buffer.write(player_fragment().encode("utf-8"))
        return
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("manifest", type=Path)
    cli.add_argument("output", type=Path)
    cli.add_argument("--zip", type=Path, dest="archive")
    cli.add_argument("--media-root", type=Path, help="仅本机复用已有录像, 录像和截图相对此目录, 不复制或打包")
    args = cli.parse_args()
    try:
        build(args.manifest, args.output, args.archive, args.media_root)
    except (OSError, ValueError, LookupError, TypeError, ArithmeticError, csv.Error) as err:
        cli.exit(1, f"无法生成审阅页: {err}\n")
    print(args.output)


if __name__ == "__main__":
    main()
