/** Delon's XlsxService checks the global before falling back to its CDN. */
export async function loadXlsx() {
  const runtime = globalThis as typeof globalThis & { XLSX?: typeof import("xlsx") };
  return runtime.XLSX ??= await import("xlsx");
}
