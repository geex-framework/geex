import assert from "node:assert/strict";
import { readFileSync, realpathSync } from "node:fs";
import { createRequire } from "node:module";
import { dirname, join, resolve } from "node:path";
import { test } from "node:test";
import { chromium } from "playwright";

const angular = resolve(import.meta.dirname, "../../../frontend_libs/geex-angular");
const modules = join(angular, "node_modules");
const less = createRequire(realpathSync(join(modules, "ng-packagr/package.json")))("less");
const zorro = createRequire(realpathSync(join(modules, "ng-zorro-antd/package.json")));
const icons = join(dirname(zorro.resolve("@ant-design/icons-angular/package.json")), "src/inline-svg/outline");

// Keep the shipped viewBox and paths. NzIcon adds the icon name and sizes the SVG in em.
function icon(name) {
  return readFileSync(join(icons, name + ".svg"), "utf8")
    .replace("<svg ", `<svg data-icon="${name}" width="1em" height="1em" `);
}

function visibleBounds(svg) {
  const bounds = svg.getBBox();
  const matrix = svg.getScreenCTM();
  const start = new DOMPoint(bounds.x, bounds.y).matrixTransform(matrix);
  const end = new DOMPoint(bounds.x + bounds.width, bounds.y + bounds.height).matrixTransform(matrix);
  return { left: start.x, top: start.y, right: end.x, bottom: end.y };
}

test("standard tab suffixes occupy the same visible bounds as the close icon", async t => {
  const { css } = await less.render("@import './admin.less';", {
    filename: join(angular, "dist/styles/consumer.less"), paths: [modules],
  });
  const browser = await chromium.launch();
  t.after(() => browser.close());
  for (const name of ["unordered-list", "plus", "edit", "file-text"]) {
    await t.test(name, async t => {
      const page = await browser.newPage();
      t.after(() => page.close());
      await page.setContent(`<!doctype html>
        <style>${css}</style>
        <reuse-tab geexTabs class="reuse-tab reuse-tab__line">
          <div class="ant-tabs-nav"><div class="ant-tabs-tab">
            <button class="ant-tabs-tab-btn">
              <div class="reuse-tab__name"><span class="reuse-tab__name-width">
                <span>用户管理</span><i class="anticon geex-tab-suffix">${icon(name)}</i>
              </span></div>
              <nz-icon class="anticon reuse-tab__op">${icon("close")}</nz-icon>
            </button>
          </div></div>
        </reuse-tab>`);
      const suffix = page.locator(".geex-tab-suffix svg");
      const close = page.locator(".reuse-tab__op svg");
      assert.ok(await suffix.isVisible() && !await close.isVisible());
      const before = await suffix.evaluate(visibleBounds);
      await page.locator(".ant-tabs-tab").hover();
      assert.ok(await close.isVisible() && !await suffix.isVisible());
      const after = await close.evaluate(visibleBounds);
      for (const edge of Object.keys(before)) {
        assert.ok(Math.abs(before[edge] - after[edge]) < 0.02, `${edge}: ${before[edge]} vs ${after[edge]}`);
      }
    });
  }
});
