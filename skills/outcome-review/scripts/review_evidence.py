"""Read local review attachments. Rendering never modifies the original evidence."""
from base64 import b64encode
import csv
from decimal import Decimal
import hashlib
from html import escape
import io
import json
import os
from pathlib import Path
import struct
from urllib.parse import quote


def field(obj, key):
    value = obj[key]
    if not isinstance(value, str) or not value.strip():
        raise ValueError(f"{key} 需要非空文本")
    return escape(value)


def check_keys(obj, allowed, where):
    if not isinstance(obj, dict):
        raise ValueError(f"{where} 需要对象")
    unknown = obj.keys() - set(allowed.split())
    if unknown:
        raise ValueError(f"{where} 不支持字段 {', '.join(sorted(unknown))}")


class Media:
    def __init__(self, root, output_dir):
        self.root, self.output_dir = root, output_dir
        self.files = set()

    def add(self, name, extensions):
        path = Path(name)
        if path.anchor or path == Path(".") or ".." in path.parts:
            raise ValueError(f"附件路径须相对于媒体目录: {path}")
        path = (self.root / path).resolve(strict=True)
        if not path.is_relative_to(self.root) or not path.is_file() or path.suffix.lower() not in extensions:
            raise ValueError(f"无效的附件位置或类型: {name}")
        self.files.add(path)
        return path

    def url(self, path):
        return quote(Path(os.path.relpath(path, self.output_dir)).as_posix())


def screenshot(media, name, annotated=False):
    file = media.add(name, {".png"} if annotated else {".png", ".jpg", ".jpeg", ".bmp"})
    with file.open("rb") as stream:
        header = stream.read(24)
    if file.suffix.lower() == ".png":
        if len(header) == 24 and header[:16] == b"\x89PNG\r\n\x1a\n\x00\x00\x00\rIHDR":
            return file, list(struct.unpack(">II", header[16:]))
    elif header.startswith(b"BM" if file.suffix.lower() == ".bmp" else b"\xff\xd8"):
        return file, None
    raise ValueError(f"截图格式与扩展名不符: {file.name}")


def render_image(item, element_id, media):
    check_keys(item, "file label before annotated", element_id)
    after, size = screenshot(media, item["file"])
    title = field(item, "label") if "label" in item else escape(after.name)
    tools = layer = ""
    if "annotated" in item:
        marked, marked_size = screenshot(media, item["annotated"], annotated=True)
        spec = media.add(Path(item["annotated"]).with_suffix(".json"), {".json"})
        encoded = spec.read_bytes()
        plan = json.loads(encoded.decode("utf-8-sig"))
        digest = hashlib.sha256(after.read_bytes()).hexdigest()
        if (not isinstance(plan, dict) or str(plan.get("sourceSha256")).lower() != digest
                or plan.get("size") != marked_size or (size and size != marked_size)
                or not isinstance(plan.get("items"), list) or not plan["items"] or marked == after):
            raise ValueError(f"{spec.name} 的原图摘要/尺寸/标注项与截图不符")
        layer = f' data-annotated="{media.url(marked)}"'
        # A download link between local files can navigate away from the review in Chromium.
        download = "data:application/json;base64," + b64encode(encoded).decode("ascii")
        tools = ('<button type="button" data-toggle aria-pressed="true">隐藏标注</button>'
                 f'<a href="{media.url(marked)}" target="_blank" rel="noopener">标注图</a>'
                 f'<a href="{download}" download="{escape(spec.name)}">标注 JSON</a>')

    def panel(path, caption, attributes=""):
        url = media.url(path)
        return (f'<figure><figcaption>{caption}<a href="{url}" target="_blank" rel="noopener">原图</a></figcaption>'
                f'<button type="button" class="zoom" aria-label="放大{caption} · {title}">'
                f'<img alt="{caption} · {title}" src="{url}"{attributes}></button></figure>')

    before = panel(screenshot(media, item["before"])[0], "修改前") if "before" in item else ""
    current = panel(after, "修改后" if before else "实测", layer)
    return (f'<article class="images" id="{element_id}"><header><h3>{title}</h3>{tools}</header>'
            f'<div class="shots">{before}{current}</div></article>')


def unique_object(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise ValueError(f"JSON 键重复: {key}")
        result[key] = value
    return result


def leaves(obj, path=""):
    if isinstance(obj, list) and obj:
        for index, value in enumerate(obj):
            yield from leaves(value, f"{path}[{index}]")
    elif isinstance(obj, dict) and obj:
        for key, value in obj.items():
            child = key.replace("~", "~0").replace("/", "~1").replace("[", "~2")
            yield from leaves(value, path + "/" + child)
    else:
        yield path or "(根)", obj


def read_data(path, key):
    raw = path.read_bytes()
    text = raw.decode("utf-8-sig")
    if path.suffix.lower() == ".csv":
        reader = csv.reader(io.StringIO(text, newline=""), strict=True)
        headers = next(reader, [])
        if not headers or not all(headers) or len(set(headers)) != len(headers):
            raise ValueError(f"{path.name} 需要唯一且非空的列名")
        if key and key not in headers:
            raise ValueError(f"{path.name} 缺少行标识列 {key}")
        rows = []
        for row in reader:
            if len(row) != len(headers):
                raise ValueError(f"{path.name} 第 {reader.line_num} 行列数不匹配")
            rows.append(dict(zip(headers, row)))
        value = rows
    elif path.suffix.lower() == ".json":
        value = json.loads(text, object_pairs_hook=unique_object, parse_float=Decimal, parse_int=Decimal,
                           parse_constant=Decimal)
    else:
        raise ValueError("结构化证据仅支持 UTF-8 JSON 或 CSV")
    if key is not None:
        if not isinstance(value, list):
            raise ValueError("key 仅适用于表格或对象数组")
        indexed = {}
        for row in value:
            if not isinstance(row, dict) or not isinstance(row.get(key), (str, Decimal)) or str(row[key]) == "":
                raise ValueError(f"{path.name} 缺少有效的行标识 {key}")
            index = str(row[key])
            if index in indexed:
                raise ValueError(f"{path.name} 的 {key} 重复: {index}")
            indexed[index] = row
        value = indexed
    if path.suffix.lower() == ".csv":
        value = {"列名":headers, "数据":value}
    return value, hashlib.sha256(raw).hexdigest()


def cell(value):
    if isinstance(value, Decimal):
        if not value.is_finite():
            raise ValueError("JSON 数值须为有限数")
        return str(value)
    return escape(json.dumps(value, ensure_ascii=False))


def render_data(item, element_id, base, inputs):
    check_keys(item, "label origin source before key", element_id)
    title, origin = field(item, "label"), field(item, "origin")
    info = []
    if "key" in item:
        field(item, "key")

    def load(which, role):
        field(item, which)
        path = (base / item[which]).resolve(strict=True)
        inputs.add(path)
        obj, digest = read_data(path, item.get("key"))
        info.append(f'<dt>{role}</dt><dd>{escape(path.name)} · SHA-256 <code>{digest}</code></dd>')
        return dict(leaves(obj))

    compare = "before" in item
    prior = load("before", "基线") if compare else {}
    current = load("source", "实测")
    columns = "<th>基线</th><th>实测</th><th>差值</th>" if compare else "<th>实测</th>"
    rows = []
    changed = 0
    missing = '<span class="muted">缺失</span>'
    for name in dict.fromkeys([*prior, *current]):
        actual = cell(current[name]) if name in current else missing
        previous = cell(prior[name]) if name in prior else missing
        numeric = isinstance(prior.get(name), Decimal) and isinstance(current.get(name), Decimal)
        different = compare and (prior[name] != current[name] if numeric else actual != previous)
        changed += int(different)
        delta = str(current[name] - prior[name]) if numeric else ""
        cells = f"<td>{previous}</td><td>{actual}</td><td>{delta}</td>" if compare else f"<td>{actual}</td>"
        css = ' class="changed"' if different else ""
        rows.append(f'<tr{css}><th scope="row">{escape(name)}</th>{cells}</tr>')
    summary = f'{len(rows)} 项' + (f' / {changed} 项差异' if compare else '')
    toggle = '<button type="button" data-diff aria-pressed="false">仅看差异</button>' if changed else ''
    return (f'<article class="structured" id="{element_id}"><header><h3>{title}</h3>'
            f'<span>{summary}</span>{toggle}</header><details><summary>取证信息</summary>'
            f'<dl><dt>来源</dt><dd>{origin}</dd>{"".join(info)}</dl></details>'
            f'<div class="table-scroll"><table><thead><tr><th>字段</th>{columns}</tr></thead>'
            f'<tbody>{"".join(rows)}</tbody></table></div></article>')
