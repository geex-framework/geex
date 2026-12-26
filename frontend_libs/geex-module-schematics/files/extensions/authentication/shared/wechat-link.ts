const loginKey = "geex.authentication.wechatLogin";
const stateKey = "geex.authentication.wechatLink";
export const wechatLinkPrefix = "WechatWebLink";

export function startWechatLogin(returnUrl: string): string {
  const state = "WechatWeb" + crypto.getRandomValues(new Uint32Array(4)).join("");
  sessionStorage.setItem(loginKey, JSON.stringify({ state, returnUrl }));
  return state;
}

export function consumeWechatLogin(state: string): string | null {
  const value = sessionStorage.getItem(loginKey);
  if (!value) return null;
  const pending = JSON.parse(value);
  if (pending?.state !== state) return null;
  sessionStorage.removeItem(loginKey);
  return pending.returnUrl;
}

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
