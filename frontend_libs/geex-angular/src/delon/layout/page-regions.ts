/** Technical names used while inspecting a development build. */
export function pageRegion(target: Element): string | undefined {
  if (target.closest("td, th, .ant-table-row, .ant-table-placeholder")) return;
  if (target.closest("reuse-tab")) return "多页签";
  if (target.closest(".geex-form-modal")) {
    if (target.closest(".ant-modal-close")) return "弹窗.页头.关闭按钮";
    if (target.closest(".ant-modal-header")) return "弹窗.页头.标题栏.标题文本";
    if (target.closest(".ant-modal-footer")) return "弹窗.页脚.操作栏";
    return "弹窗.页体.表单区域";
  }
  const slot = target.closest("[data-geex-region]")?.getAttribute("data-geex-region");
  if (slot === "页体.主要内容区域" || slot === "页体.右侧浮动内容区域") {
    const card = target.closest("nz-card");
    if (card) {
      const part = target.closest(".ant-card-head-title") ? "标题文本" :
        target.closest(".ant-card-extra .ant-tag") ? "标签文本" :
        target.closest(".ant-card-extra") ? "交互区域" : "内容区域";
      return `${slot}.卡片.${part}`;
    }
  }
  return slot ?? (target.closest("geex-page-header") ? "页头" : undefined);
}

export function inspectPageRegions(doc: Document): () => void {
  let restore: (() => void) | undefined;
  const clear = () => { restore?.(); restore = undefined; };
  const hover = (event: MouseEvent) => {
    clear();
    if (!event.altKey || !(event.target instanceof HTMLElement)) return;
    const target = event.target;
    const name = pageRegion(target);
    if (!name) return;
    const original = target.getAttribute("title");
    target.title = name;
    restore = () => {
      if (target.title !== name) return;
      if (original == null) target.removeAttribute("title");
      else target.title = original;
    };
  };
  doc.addEventListener("mouseover", hover);
  doc.addEventListener("mouseout", clear);
  doc.addEventListener("keyup", clear);
  return () => {
    clear();
    doc.removeEventListener("mouseover", hover);
    doc.removeEventListener("mouseout", clear);
    doc.removeEventListener("keyup", clear);
  };
}
