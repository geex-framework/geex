import type { Signal, WritableSignal } from "@angular/core";
import type { GeexModule } from "@geexcode/geex-angular";
import type { User } from "@geexcode/geex-extensions-identity";

export interface AuthenticationModule extends GeexModule<{
  user: WritableSignal<User | null>;
  /** pims 旧契约：强制重载当前用户资料（会话恢复可覆盖实现）。 */
  loadUserData(userCacheOnly?: boolean): Promise<User | null | undefined>;
}> {
  /** A forced user cache refresh reuses the active session and leaves failure feedback to the caller. */
  init(force?: boolean, options?: { userCacheOnly?: boolean }): Promise<unknown>;
}

declare module "@geexcode/geex-angular" {
  interface GeexModuleMap {
    authentication: AuthenticationModule;
  }
}
