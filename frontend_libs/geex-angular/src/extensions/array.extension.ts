import { List } from "linqts-camelcase";

type Predicate<T> = (value: T, index: number, array: readonly T[]) => boolean;
type Projection<T> = (value: T, index: number, array: readonly T[]) => number;
type Comparer<T> = (left: T, right: T) => number;
type NonCallable<D> = D extends (...args: never[]) => unknown ? never : D;

interface OrDefault<T> {
  (predicate?: Predicate<T>): T | undefined;
  <D>(defaultValue: NonCallable<D>): T | D;
  <D>(predicate: Predicate<T> | undefined, defaultValue: D): T | D;
}

interface ArrayQueries<T> {
  any(predicate?: Predicate<T>): boolean;
  average(transform?: Projection<T>): number;
  first(predicate?: Predicate<T>): T;
  firstOrDefault: OrDefault<T>;
  last(predicate?: Predicate<T>): T;
  lastOrDefault: OrDefault<T>;
  single(predicate?: Predicate<T>): T;
  singleOrDefault: OrDefault<T>;
  orderBy<K>(keySelector: (value: T) => K, comparer?: Comparer<T>): T[];
  orderByDescending<K>(keySelector: (value: T) => K, comparer?: Comparer<T>): T[];
  thenBy<K>(keySelector: (value: T) => K): T[];
  thenByDescending<K>(keySelector: (value: T) => K): T[];
}

declare global {
  interface ReadonlyArray<T> extends ArrayQueries<T> {}
  interface Array<T> extends ArrayQueries<T> {
    add(element: T): void;
    addRange(elements: T[]): void;
    aggregate<U>(accumulator: (accum: U, value?: T, index?: number, list?: T[]) => any, initialValue?: U): any;
    all(predicate: Predicate<T>): boolean;
    clear(): void;
    contains(element: T): boolean;
    count(predicate?: Predicate<T>): number;
    defaultIfEmpty(defaultValue?: T): T[];
    distinct(): T[];
    distinctBy(keySelector: (key: T) => string | number): T[];
    elementAt(index: number): T;
    toArray(): T[];
    elementAtOrDefault(index: number): T | undefined;
    except(source: T[]): T[];
    groupBy<TResult = T>(
      grouper: (key: T) => string | number,
      mapper?: (element: T) => TResult,
    ): { [key: string]: TResult[] };
    groupJoin<U, R>(list: List<U>, key1: (k: T) => any, key2: (k: U) => any, result: (first: T, second: List<U>) => R): R[];
    insert(index: number, element: T): void | Error;
    intersect(source: T[]): T[];
    linqJoin<U, R>(list: List<U>, key1: (key: T) => any, key2: (key: U) => any, result: (first: T, second: U) => R): R[];
    max(selector?: (value: T, index: number, array: T[]) => number): number;
    min(selector?: (value: T, index: number, array: T[]) => number): number;
    ofType<U>($type: any): List<U>;
    remove(element: T): boolean;
    removeAll(predicate: (value?: T, index?: number, list?: T[]) => boolean): T[];
    removeAt(index: number): void;
    selectMany<U extends readonly unknown[]>(selector: (element: T, index: number) => U): U[number][];
    sequenceEqual(list: T[]): boolean;
    skip(amount: number): T[];
    skipWhile(predicate: (value?: T, index?: number, list?: T[]) => boolean): T[];
    sum(transform?: Projection<T>): number;
    take(amount: number): T[];
    takeWhile(predicate: (value?: T, index?: number, list?: T[]) => boolean): T[];
    toLookup<TResult>(keySelector: (key: T) => string | number, elementSelector: (element: T) => TResult): { [key: string]: TResult[] };
    union(list: T[]): T[];
    where(predicate: Predicate<T>): T[];
    zip<U, TOut>(list: U[], result: (first: T, second: U) => TOut): TOut[];
  }
}

function matching<T>(items: T[], predicate?: Predicate<T>): List<T> {
  return new List(predicate ? items.filter(predicate) : items);
}

function orDefault(query: "first" | "last" | "single") {
  return function <T, D>(this: T[], input?: Predicate<T> | D, fallback?: D): T | D | undefined {
    if (typeof input === "function") {
      const matches = matching(this, input as Predicate<T>);
      return matches.any() ? matches[query]() : fallback;
    }
    if (this.length) return new List(this)[query]();
    return input === undefined ? fallback : input;
  };
}

Array.prototype.first = function first<T>(this: T[], predicate?: Predicate<T>): T {
  return matching(this, predicate).first();
};
Array.prototype.last = function last<T>(this: T[], predicate?: Predicate<T>): T {
  return matching(this, predicate).last();
};
Array.prototype.single = function single<T>(this: T[], predicate?: Predicate<T>): T {
  return matching(this, predicate).single();
};
Array.prototype.firstOrDefault = orDefault("first");
Array.prototype.lastOrDefault = orDefault("last");
Array.prototype.singleOrDefault = orDefault("single");

// A sort result owns its comparator. Separate branches must not reorder each other or their input.
const sortRules = new WeakMap<readonly unknown[], Comparer<never>>();

function byKey<T, K>(key: (item: T) => K, direction: 1 | -1): Comparer<T> {
  return (left, right) => {
    const a = key(left);
    const b = key(right);
    return a < b ? -direction : a > b ? direction : 0;
  };
}

function ordered<T>(items: readonly T[], compare: Comparer<T>, secondary = false): T[] {
  const previous = secondary ? sortRules.get(items) as Comparer<T> | undefined : undefined;
  const rule = previous ? (a: T, b: T) => previous(a, b) || compare(a, b) : compare;
  const result = items.slice().sort(rule);
  sortRules.set(result, rule);
  return result;
}

Array.prototype.orderBy = function orderBy<T, K>(this: T[], key: (item: T) => K, comparer?: Comparer<T>): T[] {
  return ordered(this, comparer ?? byKey(key, 1));
};
Array.prototype.orderByDescending = function orderByDescending<T, K>(this: T[], key: (item: T) => K, comparer?: Comparer<T>): T[] {
  return ordered(this, comparer ?? byKey(key, -1));
};
Array.prototype.thenBy = function thenBy<T, K>(this: T[], key: (item: T) => K): T[] {
  return ordered(this, byKey(key, 1), true);
};
Array.prototype.thenByDescending = function thenByDescending<T, K>(this: T[], key: (item: T) => K): T[] {
  return ordered(this, byKey(key, -1), true);
};

Array.prototype.add = function add<T>(this: T[], element: T): void {
  this.push(element);
};
Array.prototype.clear = function clear<T>(this: T[]): void {
  this.length = 0;
};
Array.prototype.addRange = function addRange<T>(this: T[], elements: T[]): void {
  new List(this).addRange(elements);
};
Array.prototype.aggregate = function aggregate<T, U>(
  this: T[],
  accumulator: (accum: U, value?: T, index?: number, list?: T[]) => any,
  initialValue?: U,
) {
  return new List(this).aggregate(accumulator, initialValue);
};
Array.prototype.all = function all<T>(this: T[], predicate: Predicate<T>): boolean {
  return this.every(predicate);
};
Array.prototype.any = function any<T>(this: T[], predicate?: Predicate<T>): boolean {
  return this !== undefined && (predicate ? this.some(predicate) : this.length > 0);
};
Array.prototype.sum = function sum<T>(this: T[], transform?: Projection<T>): number {
  return this.reduce((total, value, index) => total + (transform ? transform(value, index, this) : Number(value)), 0);
};
Array.prototype.average = function average<T>(this: T[], transform?: Projection<T>): number {
  return this.sum(transform) / this.length;
};
Array.prototype.contains = function contains<T>(this: T[], element: T): boolean {
  return new List(this).contains(element);
};
Array.prototype.count = function count<T>(this: T[], predicate?: Predicate<T>): number {
  return predicate ? this.filter(predicate).length : this.length;
};
Array.prototype.defaultIfEmpty = function defaultIfEmpty<T>(this: T[], defaultValue?: T): T[] {
  return new List(this).defaultIfEmpty(defaultValue).toArray();
};
Array.prototype.distinct = function distinct<T>(this: T[]): T[] {
  return new List(this).distinct().toArray();
};
Array.prototype.distinctBy = function distinctBy<T>(this: T[], keySelector: (key: T) => string | number): T[] {
  return new List(this).distinctBy(keySelector).toArray();
};
Array.prototype.elementAt = function elementAt<T>(this: T[], index: number): T {
  return new List(this).elementAt(index);
};
Array.prototype.elementAtOrDefault = function elementAtOrDefault<T>(this: T[], index: number): T | undefined {
  return this?.[index];
};
Array.prototype.except = function except<T>(this: T[], source: T[]): T[] {
  return new List(this).except(new List(source)).toArray();
};
Array.prototype.groupBy = function groupBy<T, TResult = T>(
  this: T[],
  grouper: (key: T) => string | number,
  mapper?: (element: T) => TResult,
): { [key: string]: TResult[] } {
  return new List(this).groupBy(grouper, mapper);
};
Array.prototype.groupJoin = function groupJoin<T, U, R>(
  this: T[],
  list: List<U>,
  key1: (k: T) => any,
  key2: (k: U) => any,
  result: (first: T, second: List<U>) => R,
): R[] {
  return new List(this).groupJoin(list, key1, key2, result).toArray();
};
Array.prototype.insert = function insert<T>(this: T[], index: number, element: T): void | Error {
  return new List(this).insert(index, element);
};
Array.prototype.intersect = function intersect<T>(this: T[], source: T[]): T[] {
  return new List(this).intersect(new List(source)).toArray();
};
Array.prototype.linqJoin = function linqJoin<T, U, R>(
  this: T[],
  list: List<U>,
  key1: (key: T) => any,
  key2: (key: U) => any,
  result: (first: T, second: U) => R,
): R[] {
  return new List(this).join(list, key1, key2, result).toArray();
};
Array.prototype.max = function max<T>(this: T[], selector?: (value: T, index: number, array: T[]) => number): number {
  const list = new List(this);
  return selector ? list.max(selector) : list.max();
};
Array.prototype.min = function min<T>(this: T[], selector?: (value: T, index: number, array: T[]) => number): number {
  const list = new List(this);
  return selector ? list.min(selector) : list.min();
};
Array.prototype.ofType = function ofType<T, U>(this: T[], $type: any): List<U> {
  return new List(this).ofType<U>($type);
};
Array.prototype.remove = function remove<T>(this: T[], element: T): boolean {
  return new List(this).remove(element);
};
Array.prototype.removeAll = function removeAll<T>(
  this: T[],
  predicate: (value?: T, index?: number, list?: T[]) => boolean,
): T[] {
  return new List(this).removeAll(predicate).toArray();
};
Array.prototype.removeAt = function removeAt<T>(this: T[], index: number): void {
  new List(this).removeAt(index);
};
Array.prototype.selectMany = function selectMany<T, U extends readonly unknown[]>(
  this: T[],
  selector: (element: T, index: number) => U,
): U[number][] {
  return this.flatMap<U[number]>(selector);
};
Array.prototype.sequenceEqual = function sequenceEqual<T>(this: T[], list: T[]): boolean {
  if (this.length !== list?.length) return false;
  for (let i = 0; i < this.length; i++) {
    if (this[i] !== list[i]) return false;
  }
  return true;
};
Array.prototype.skip = function skip<T>(this: T[], amount: number): T[] {
  return new List(this).skip(amount).toArray();
};
Array.prototype.skipWhile = function skipWhile<T>(this: T[], predicate: (value?: T, index?: number, list?: T[]) => boolean): T[] {
  return new List(this).skipWhile(predicate).toArray();
};
Array.prototype.take = function take<T>(this: T[], amount: number): T[] {
  return new List(this).take(amount).toArray();
};
Array.prototype.takeWhile = function takeWhile<T>(this: T[], predicate: (value?: T, index?: number, list?: T[]) => boolean): T[] {
  return new List(this).takeWhile(predicate).toArray();
};
Array.prototype.toLookup = function toLookup<T, TResult>(
  this: T[],
  keySelector: (key: T) => string | number,
  elementSelector: (element: T) => TResult,
): { [key: string]: TResult[] } {
  return new List(this).toLookup(keySelector, elementSelector);
};
Array.prototype.union = function union<T>(this: T[], list: T[]): T[] {
  return new List(this).union(new List(list)).toArray();
};
Array.prototype.where = function where<T>(this: T[], predicate: Predicate<T>): T[] {
  return this.filter(predicate);
};
Array.prototype.toArray = function toArray<T>(this: T[]): T[] {
  return this;
};
Array.prototype.zip = function zip<T, U, TOut>(this: T[], list: U[], result: (first: T, second: U) => TOut): TOut[] {
  return new List(this).zip(new List(list), result).toArray();
};
