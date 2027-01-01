import "./array.extension";

type Equal<A, B> = (<T>() => T extends A ? 1 : 2) extends (<T>() => T extends B ? 1 : 2) ? true : false;
type Expect<T extends true> = T;

interface Org {
  code: string;
  rank: number;
}
declare const orgs: Org[];
declare const options: readonly Org[];

const first = orgs.firstOrDefault();
const last = orgs.lastOrDefault(org => org.rank === 0);
const single = orgs.singleOrDefault();
const firstOption = options.firstOrDefault(org => org.code === "HQ");
const lastOption = options.lastOrDefault();
const singleOption = options.singleOrDefault(org => org.rank > 0);
const partial = orgs.firstOrDefault({ code: "none" });
const missing = options.firstOrDefault(org => org.rank > 0, null);
const lastFallback = orgs.lastOrDefault(undefined, false as const);
const singleFallback = options.singleOrDefault(0 as const);
const average = orgs.average(org => org.rank);
const codes = orgs.selectMany<string[]>(org => [org.code]);

type Results = [
  Expect<Equal<typeof first, Org | undefined>>,
  Expect<Equal<typeof last, Org | undefined>>,
  Expect<Equal<typeof single, Org | undefined>>,
  Expect<Equal<typeof firstOption, Org | undefined>>,
  Expect<Equal<typeof lastOption, Org | undefined>>,
  Expect<Equal<typeof singleOption, Org | undefined>>,
  Expect<Equal<typeof partial, Org | { code: string }>>,
  Expect<Equal<typeof missing, Org | null>>,
  Expect<Equal<typeof lastFallback, Org | false>>,
  Expect<Equal<typeof singleFallback, Org | 0>>,
  Expect<Equal<typeof average, number>>,
  Expect<Equal<typeof codes, string[]>>,
  Expect<Equal<Org[]["first"], typeof options.first>>,
  Expect<Equal<Org[]["any"], typeof options.any>>,
  Expect<Equal<Org[]["firstOrDefault"], typeof options.firstOrDefault>>,
  Expect<Equal<Org[]["lastOrDefault"], typeof options.lastOrDefault>>,
  Expect<Equal<Org[]["singleOrDefault"], typeof options.singleOrDefault>>,
  Expect<Equal<"toDictionary" extends keyof Org[] ? true : false, false>>,
  Expect<Equal<"clear" extends keyof typeof options ? true : false, false>>,
];
