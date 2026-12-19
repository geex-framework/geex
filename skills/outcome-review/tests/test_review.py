"""Run with py -3 -B -m unittest discover -s skills/outcome-review/tests."""
import base64
import hashlib
import json
from pathlib import Path
import sys
import tempfile
import unittest
from zipfile import ZipFile

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "scripts"))
from build_review import build


class ReviewTest(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.html = self.root / "index.html"
        self.cfg = self.root / "input.json"
        self.zip = self.root / "review.zip"
        self.image = "文件 #1.png"
        self.pixel = base64.b64decode("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=")
        (self.root / self.image).write_bytes(self.pixel)
        self.picture = {"file": self.image, "label": "<文案>"}
        (self.root / "out.log").write_text("\n".join(str(i) for i in range(1, 43)), encoding="utf-8")
        self.log = {"label": "CLI", "source": "out.log", "origin": "test", "lines": [12, 18]}

    def render(self, archive=False, media_root=None, **evidence):
        branch = dict(title="test", expected="target", observed="result", status="通过")
        branch.update(evidence)
        self.cfg.write_text(json.dumps({"title":"test", "branches":[branch]}), encoding="utf-8")
        build(self.cfg, self.html, self.zip if archive else None, media_root)
        return self.html.read_text(encoding="utf-8")

    def test_static_image(self):
        html = self.render(images=[self.picture])
        self.assertIn("&lt;文案&gt;", html)
        self.assertIn("%20%231.png", html)
        self.assertNotIn("window.mountReviewPlayer", html)
        self.assertNotIn("进入录屏环境", html)
        self.assertNotIn('class="media"', html)

    def test_paired_image_package(self):
        marked = dict(self.picture, before="old.png", annotated="mark.png")
        for file in ["old.png", "mark.png"]:
            (self.root / file).write_bytes(self.pixel)
        spec = dict(sourceSha256=hashlib.sha256(self.pixel).hexdigest().upper(), size=[1,1],
                    items=[{"target":[0,0,1,1],"text":"fixture"}])
        (self.root / "mark.json").write_text(json.dumps(spec), encoding="utf-8")
        html = self.render(archive=True, images=[marked, self.picture], logs=[self.log])
        self.assertIn('data-annotated="mark.png"', html)
        self.assertIn('download="mark.json"', html)
        self.assertIn(base64.b64encode((self.root / "mark.json").read_bytes()).decode(), html)
        self.assertIn('href="#log-1-1"', html)
        self.assertIn('id="log-1-1"', html)
        with ZipFile(self.zip) as bundle:
            self.assertCountEqual(bundle.namelist(), ["index.html", self.image, "mark.png", "old.png", "mark.json"])
            self.assertEqual(bundle.read("index.html"), self.html.read_bytes())

    def test_annotation_missing_or_mismatched(self):
        marked = dict(self.picture, annotated="mark.png")
        (self.root / "mark.png").write_bytes(self.pixel)
        with self.assertRaises(FileNotFoundError):
            self.render(images=[marked])
        for size, sha in [([1, 2],hashlib.sha256(self.pixel).hexdigest()), ([1, 1],"0"*64)]:
            (self.root / "mark.json").write_text(json.dumps(dict(sourceSha256=sha, size=size, items=[{}])))
            with self.assertRaises(ValueError):
                self.render(images=[marked])

    def test_local_media_root(self):
        reader = self.root / "review"
        self.html = reader / "index.html"
        html = self.render(images=[self.picture], media_root=self.root)
        self.assertIn('src="../', html)
        self.assertFalse((reader / self.image).exists())
        with self.assertRaises(ValueError):
            self.render(images=[self.picture], media_root=self.root, archive=True)

    def test_bad_attachments_do_not_replace_output(self):
        valid = self.render(archive=True, logs=[self.log])
        prior = self.zip.read_bytes()
        (self.root / "broken.png").write_bytes(b"text")
        for item in [{"file":"../outside.png"}, {"file":"broken.png"}, {"file":"out.log"},
                     {"file":str(self.root/self.image)}, {"file":self.image,"annotation":"x"}]:
            with self.assertRaises(ValueError):
                self.render(archive=True, images=[item], logs=[self.log])
        self.assertEqual(valid, self.html.read_text(encoding="utf-8"))
        self.assertEqual(self.zip.read_bytes(), prior)

    def test_unknown_evidence_is_not_ignored(self):
        for bad in [{"screenshots":[self.picture]}, {"artifacts":[]}, {"images":{}}, {"images":"file.png"}]:
            with self.assertRaises(ValueError):
                self.render(logs=[self.log], **bad)

    def test_status_without_evidence(self):
        for status in ["通过","失败"]:
            with self.assertRaises(ValueError):
                self.render(status=status)
        for status in ["阻塞","未执行"]:
            self.assertIn(status, self.render(status=status))

    def test_json_by_key(self):
        for name, raw in [("before", '[{"id":"aa","ms":0.30},{"id":"bb","ms":1}]'),
                          ("after", '[{"id":"bb","ms":1},{"id":"aa","ms":0.12,"a/b":"<tag>"}]')]:
            (self.root / (name+".json")).write_text(raw, encoding="utf-8")
        item = dict(label="Read", origin="service", key="id", before="before.json", source="after.json")
        html = self.render(data=[item])
        self.assertEqual(html.count('<tr class="changed"'), 2)
        self.assertIn("-0.18",html)
        self.assertIn("&lt;tag&gt;",html)
        self.assertNotIn("<tag>",html)
        self.assertIn("a~1b",html)
        self.assertNotIn("window.mountReviewPlayer",html)

    def test_csv_row_identity_and_errors(self):
        path = self.root / "test.csv"
        item = dict(label="Read", origin="service", source=path.name, key="id")
        path.write_text('id,name\nA,"one,two"\n',encoding="utf-8")
        self.assertIn("one,two", self.render(data=[item]))
        for text in ["id,name\nA,b\nA,c", "id,id\nA,b", "id,name\nx", "id,name\n,name"]:
            path.write_text(text, encoding="utf-8")
            with self.assertRaises(ValueError):
                self.render(data=[item])

    def test_json_duplicate_keys(self):
        (self.root / "dup.json").write_text('{"a": 1, "a": 2}',encoding="utf-8")
        with self.assertRaises(ValueError):
            self.render(data=[dict(source="dup.json", label="x", origin="test")])

    def test_log_windows_and_redaction(self):
        html = self.render(logs=[dict(self.log, redact_lines=[14])])
        self.assertEqual(html.count('class="line focus"'), 2)
        self.assertEqual(html.count('class="codeblock"'), 1)
        self.assertIn("已遮挡",html)
        self.assertIn('id="log-1-1-L2"',html)
        self.assertIn('id="log-1-1-L28"',html)
        self.assertNotIn('id="log-1-1-L29"',html)
        self.assertNotIn("window.mountReviewPlayer",html)

    def test_legacy_video_and_mixed(self):
        (self.root / "clip.webm").touch()
        video = {"file":"clip.webm","chapters":[{"seconds":0,"label":"Initial","highlight":True}]}
        self.assertIn("未记录交互验证入口", self.render(videos=[video]))
        video["live_access"]={"url":"file:///C:/trial.html"}
        page = self.render(videos=[video], images=[self.picture], logs=[self.log])
        for tag in ["window.mountReviewPlayer","进入录屏环境","video-1-1","image-1-1","log-1-1"]:
            self.assertIn(tag,page)
        with self.assertRaises(ValueError):
            self.render(videos=[dict(video,realtime=True,waits=[{"confirmed":True,"start":1,"end":2}])])

    def test_distinguish_types_and_preserve_empty_columns(self):
        for a,b,ext,count in [('{"0":"x"}','["x"]',"json",2), ('{"x":1}','{"x":1.0}',"json",0),
                              ('{"x":true}','{"x":1}',"json",1), ("id,role\n","id,status\n","csv",1)]:
            (self.root / ("a."+ext)).write_text(a,encoding="utf-8")
            (self.root / ("b."+ext)).write_text(b,encoding="utf-8")
            item = dict(label="x",origin="test",before="a."+ext,source="b."+ext)
            if ext=="csv":
                item["key"]="id"
            self.assertEqual(self.render(data=[item]).count('<tr class="changed"'),count)

    def test_unknown_nested_fields(self):
        (self.root / "clip.webm").touch()
        with self.assertRaises(ValueError):
            self.render(logs=[dict(self.log, redact=[1])])
        for spec in [{"chapter":[]}, {"chapters":[dict(seconds=0,label="Start",highlights=True)]}]:
            with self.assertRaises(ValueError):
                self.render(videos=[dict(spec,file="clip.webm")])
