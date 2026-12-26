import type { Signal } from "@angular/core";
import type { GeexModule } from "@geexcode/geex-angular";
import type { User } from "@geexcode/geex-extensions-identity";

export interface AuthenticationModule extends GeexModule<{
  user: Signal<User | null>;
}> {}

declare module "@geexcode/geex-angular" {
  interface GeexModuleMap {
    authentication: AuthenticationModule;
  }
}
