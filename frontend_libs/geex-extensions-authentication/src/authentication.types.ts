import type { Signal } from "@angular/core";
import type { GeexModule } from "@geexcode/geex-angular";
import type { User } from "@geexcode/geex-extensions-identity";

export interface AuthenticationModule extends GeexModule<{
  user: Signal<User | null>;
}> {
  /** A forced user cache refresh reuses the active session and leaves failure feedback to the caller. */
  init(force?: boolean, options?: { userCacheOnly?: boolean }): Promise<unknown>;
}

declare module "@geexcode/geex-angular" {
  interface GeexModuleMap {
    authentication: AuthenticationModule;
  }
}
