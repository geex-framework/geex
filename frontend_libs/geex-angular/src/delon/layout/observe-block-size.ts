/** Reserve space once on hosts without live resize notifications. */
export function observeBlockSize(element: HTMLElement, apply: (size: number) => void): () => void {
  if (typeof ResizeObserver !== "function") {
    apply(element.offsetHeight);
    return () => {};
  }
  const observer = new ResizeObserver(([entry]) => {
    apply(entry.borderBoxSize?.[0]?.blockSize ?? element.offsetHeight);
  });
  observer.observe(element, { box: "border-box" });
  return () => observer.disconnect();
}
