import { Injectable, InjectionToken, Injector, inject, makeEnvironmentProviders } from "@angular/core";
import { geex, GeexMutation } from "@geexcode/geex-angular";

import type { ReceivedMessage } from "./messaging.types";

export interface MessageActionMessage { id: string; meta?: unknown; }
export interface MessageAction {
  readonly key: string;
  label(injector: Injector): string;
  matches(message: MessageActionMessage): boolean;
  allowed(injector: Injector, message: MessageActionMessage): boolean;
  execute(injector: Injector, message: MessageActionMessage): Promise<boolean>;
}
export const GEEX_MESSAGE_ACTIONS = new InjectionToken<readonly (readonly MessageAction[])[]>("GEEX_MESSAGE_ACTIONS");
export function provideGeexMessageActions(actions: readonly MessageAction[]) {
  return makeEnvironmentProviders([{ provide: GEEX_MESSAGE_ACTIONS, multi: true, useValue: actions }]);
}
@Injectable({ providedIn: "root" })
export class GeexMessageActions {
  private readonly injector = inject(Injector);
  readonly registered = (inject(GEEX_MESSAGE_ACTIONS, { optional: true }) ?? []).flat();
  private readonly executing = new Set<string>();
  constructor() {
    if (new Set(this.registered.map(action => action.key)).size !== this.registered.length)
      throw new Error("Duplicate message action key.");
  }
  label(action: MessageAction): string { return action.label(this.injector); }
  available(action: MessageAction, message: MessageActionMessage): boolean {
    return action.matches(message) && action.allowed(this.injector, message);
  }
  async execute(key: string, message: ReceivedMessage | (Omit<ReceivedMessage, "receipt"> & { receipt?: MessageReceipt }), userId: string | undefined, mutation?: GeexMutation): Promise<boolean> {
    const action = this.registered.find(item => item.key === key);
    if (!userId || !action || !this.available(action, message) || this.executing.has(message.id)) return false;
    this.executing.add(message.id);
    try {
      if (!await action.execute(this.injector, message)) return false;
      // pims 兼容：缺 receipt 的旧消息类型按 messageIds 标读（后端兼容壳按当前用户物化回执）；
      // 有 receipt 时走 V11 acknowledge（generation 防误标）。
      if (message.receipt) {
        await geex.messaging.acknowledge(mutation ?? this.injector.get(GeexMutation), [message.receipt], userId, () => {});
      } else {
        await geex.messaging.markMessagesRead([message.id], userId);
      }
      return true;
    } finally { this.executing.delete(message.id); }
  }
}
