import type { LangObject } from "@geexcode/geex-angular";
import type { i18n } from "../../geex-module-schematics/files/extensions/backups/i18n";

// Standalone page compilation has no generated host module registry.
declare module "@geexcode/geex-angular" {
  interface GeexI18n extends LangObject<{ Backups: typeof i18n["zh-CN"] }> {}
}
