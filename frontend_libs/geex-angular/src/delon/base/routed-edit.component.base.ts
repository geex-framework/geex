import { Component, inject, viewChild } from "@angular/core";
import { NavigationCancel, NavigationEnd, NavigationError, NavigationSkipped } from "@angular/router";
import { filter, firstValueFrom } from "rxjs";
import { GeexEditConflict } from "../../edit-conflict";
import { acceptForm } from "../../extensions/form-changes";
import { EditPageLayoutComponent } from "../layout/edit-page-layout.component";
import { injectGeexCanLeave, isRouteActive, ListInvalidation } from "../router/geex-tab.service";
import { GeexHint, GeexTypedFormGroup } from "../types";
import { RoutedComponent } from "./routed.component.base";

@Component({ template: "", standalone: true })
export abstract class RoutedEditComponent<
  TParams extends GeexHint<{ id?: string }> = { id?: string },
  TEntity extends GeexHint<{ id?: string }> = { id?: string },
  TEditSchema extends object = object,
> extends RoutedComponent<TParams> {
  readonly editConflict = new GeexEditConflict();
  entity?: GeexHint<TEntity>;
  entityForm?: GeexTypedFormGroup<TEditSchema>;
  private readonly layout = viewChild(EditPageLayoutComponent);
  private readonly lists = inject(ListInvalidation);
  private originKey?: string;
  readonly canLeave = injectGeexCanLeave(this, () => this.unsavedConfirmTitle);

  protected override beforeOnRouted(): void {
    // history.state belongs to a different tab if the request finishes in the background.
    this.originKey = this.lists.originKey;
  }

  protected bindForm(form: GeexTypedFormGroup<TEditSchema>): void {
    this.editConflict.reset();
    acceptForm(form);
    this.entityForm = form;
  }

  get dirty(): boolean {
    return (this.layout()?.form() ?? this.entityForm)?.dirty ?? false;
  }

  get saving(): boolean {
    return this.layout()?.saving() ?? false;
  }

  protected get unsavedConfirmTitle(): string | undefined {
    return undefined;
  }

  protected get fallbackUrl(): string {
    const tree = this.router.createUrlTree([this.params().id ? "../../" : "../"], { relativeTo: this.route });
    return this.router.serializeUrl(tree);
  }

  async close(refreshOrigin = false): Promise<void> {
    await this.tabs.closeCurrent({ source: this.route, fallbackUrl: this.fallbackUrl, refreshOrigin });
  }

  protected invalidateOrigin(): void {
    if (this.originKey) this.lists.saved.next(this.originKey);
  }

  protected async onSaved(): Promise<void> {
    this.invalidateOrigin();
    const navigation = this.router.currentNavigation();
    if (navigation) {
      // Detachment finishes during navigation. Closing earlier would interrupt the user's switch.
      const result = await firstValueFrom(this.router.events.pipe(filter(event =>
        (event instanceof NavigationEnd || event instanceof NavigationCancel ||
          event instanceof NavigationError || event instanceof NavigationSkipped) && event.id === navigation.id)));
      if (!(result instanceof NavigationEnd) || isRouteActive(this.router, this.route)) return;
    }
    await this.close(true);
  }
}
