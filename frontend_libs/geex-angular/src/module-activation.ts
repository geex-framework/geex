import { computed, inject, Injectable, Injector, Signal, signal } from "@angular/core";
import { type CanMatchFn, Router } from "@angular/router";
import { Apollo, gql, type TypedDocumentNode } from "apollo-angular";
import { firstValueFrom } from "rxjs";
import { SilentApollo } from "./provide-geex-apollo";

const enabledModules: TypedDocumentNode<{ enabledModules: string[] }, Record<string, never>> =
  gql`query enabledModules { enabledModules }`;

/** Returning false for a pathless child can leave its parent layout active with an empty outlet. */
export function moduleEnabledGuard(enabled: () => boolean): CanMatchFn {
  return () => enabled() || inject(Router).parseUrl("/exception/404");
}

/** One discovery request per application, shared by bootstrap and extension initializers. */
@Injectable({ providedIn: "root" })
export class GeexModuleActivation {
  private readonly active = signal<ReadonlySet<string> | undefined>(undefined);
  private request?: Promise<void>;

  constructor(private readonly injector: Injector) {}

  enabled(name: string): Signal<boolean> {
    return computed(() => this.active()?.has(name) ?? false);
  }

  load(): Promise<void> {
    return this.request ??= this.discover().catch(error => {
      this.request = undefined;
      throw error;
    });
  }

  private async discover(): Promise<void> {
    const client = this.injector.get(SilentApollo, null) ?? this.injector.get(Apollo);
    const result = await firstValueFrom(client.query({
      query: enabledModules, fetchPolicy: "no-cache", errorPolicy: "none",
    }));
    const names = result.data?.enabledModules;
    if (result.error || !Array.isArray(names) || names.some(name => typeof name !== "string")) {
      throw result.error ?? new Error("Invalid enabledModules response");
    }
    this.active.set(new Set(names));
  }
}
