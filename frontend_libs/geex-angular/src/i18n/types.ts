/**
 * Nested i18n dictionary typing.
 * Leaf values keep the source type (so Go-to-Definition can reach pack literals).
 * Nested objects expose a lookup method unless the pack defines its own "get" key.
 */
export type LangObject<O = Record<string, any>> = O extends object
  ? O extends (...args: never[]) => unknown
    ? O
    : { [K in keyof O]: LangObject<O[K]> } & ("get" extends keyof O
        ? unknown
        : { get(x: string, notFoundValue?: string): string })
  : O;
