/** Keep relative URLs and existing parameters byte-for-byte, including any explicit tenant. */
export function withTenantQuery(url: string, tenant: string): string {
  const hash = url.indexOf("#");
  const target = hash < 0 ? url : url.slice(0, hash);
  const query = target.indexOf("?");
  if (query >= 0 && new URLSearchParams(target.slice(query + 1)).has("__tenant")) return url;
  const separator = query < 0 ? "?" : target.endsWith("?") || target.endsWith("&") ? "" : "&";
  return target + separator + "__tenant=" + encodeURIComponent(tenant) + url.slice(target.length);
}
