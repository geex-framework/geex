import { inject, Injectable } from "@angular/core";
import { ActivatedRouteSnapshot, ChildrenOutletContexts, DetachedRouteHandle, PRIMARY_OUTLET } from "@angular/router";
import { ReuseTabStrategy } from "@delon/abc/reuse-tab";

function isTabPage(route: ActivatedRouteSnapshot): boolean {
  const config = route?.routeConfig;
  return !!config && !!route.component && route.outlet === PRIMARY_OUTLET &&
    !config.children && !config.loadChildren && config.redirectTo == null;
}

@Injectable()
export class GeexReuseTabStrategy extends ReuseTabStrategy {
  private readonly outlets = inject(ChildrenOutletContexts);

  override shouldReuseRoute(future: ActivatedRouteSnapshot, curr: ActivatedRouteSnapshot): boolean {
    if (!future || !curr) {
      return false;
    }
    return super.shouldReuseRoute(future, curr);
  }

  override shouldDetach(route: ActivatedRouteSnapshot): boolean {
    if (!isTabPage(route) || !super.shouldDetach(route)) return false;
    // A componentless group reuses its parent's outlet. Only the mounted leaf
    // can detach, even for an empty path or an outlet rendered conditionally.
    let contexts = this.outlets;
    for (const part of route.pathFromRoot) {
      if (!part.routeConfig || !part.component) continue;
      const context = contexts.getContext(part.outlet);
      if (!context) return false;
      if (part === route) {
        const outlet = context.outlet;
        return !!outlet?.isActivated && outlet.activatedRoute?.snapshot === route;
      }
      contexts = context.children;
    }
    return false;
  }

  override retrieve(route: ActivatedRouteSnapshot): DetachedRouteHandle | null {
    return isTabPage(route) ? super.retrieve(route) : null;
  }

  override shouldAttach(route: ActivatedRouteSnapshot): boolean {
    return isTabPage(route) && super.shouldAttach(route);
  }
}
