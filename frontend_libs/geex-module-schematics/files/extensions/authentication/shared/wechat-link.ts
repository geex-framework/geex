const stateKey = "geex.authentication.wechatLink";
export const wechatLinkPrefix = "WechatWebLink";

export function startWechatLink(userId: string): string {
  const state = wechatLinkPrefix + crypto.getRandomValues(new Uint32Array(4)).join("");
  sessionStorage.setItem(stateKey, JSON.stringify({ userId, state }));
  return state;
}

export function cancelWechatLink(): void {
  sessionStorage.removeItem(stateKey);
}

export function consumeWechatLink(userId: string, state: string): boolean {
  const matches = sessionStorage.getItem(stateKey) === JSON.stringify({ userId, state });
  cancelWechatLink();
  return matches;
}
