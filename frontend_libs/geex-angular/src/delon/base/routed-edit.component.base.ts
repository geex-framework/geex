import { Component, inject, viewChild } from "@angular/core";
import { acceptForm } from "../../extensions/form-changes";
import { EditPageLayoutComponent } from "../layout/edit-page-layout.component";
import { ListInvalidation } from "../router/geex-tab.service";
import { GeexHint, GeexTypedFormGroup } from "../types";
import { confirmDiscard } from "./form-modal";
import { RoutedComponent } from "./routed.component.base";

@Component({ template: "", standalone: true })
export abstract class RoutedEditComponent<
  TParams extends GeexHint<{ id?: string }> = { id?: string },
  TEntity extends GeexHint<{ id?: string }> = { id?: string },
  TEditSchema extends object = object,
> extends RoutedComponent<TParams> {
  entity?: GeexHint<TEntity>;
  entityForm?: GeexTypedFormGroup<TEditSchema>;
  private readonly layout = viewChild(EditPageLayoutComponent);
  private readonly lists = inject(ListInvalidation);
  private originKey?: string;
  private confirmation?: Promise<boolean>;

  protected override beforeOnRouted(): void {
    // history.state belongs to a different tab if the request finishes in the background.
    this.originKey = this.lists.originKey;
  }

  protected bindForm(form: GeexTypedFormGroup<TEditSchema>): void {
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

  async canLeave(): Promise<boolean> {
    const labels = this.I18N.Geex.editDraft;
    if (this.saving) {
      this.msgSrv.info(labels.saving);
      return false;
    }
    if (!this.dirty) return true;
    const title = this.reuseTabSrv?.get(this.router.url)?.title.text;
    const page = title && title !== this.router.url ? title : labels.currentPage;
    this.confirmation ??= confirmDiscard(this.nzModalSrv, labels, page, this.unsavedConfirmTitle)
      .finally(() => this.confirmation = undefined);
    return this.confirmation;
  }

  protected get fallbackUrl(): string {
    const tree = this.router.createUrlTree([this.params().id ? "../../" : "../"], { relativeTo: this.route });
    return this.router.serializeUrl(tree);
  }

  async close(refreshOrigin = false): Promise<void> {
    await this.tabs.closeCurrent({ source: this.route, fallbackUrl: this.fallbackUrl, refreshOrigin });
  }

  protected async onSaved(): Promise<void> {
    if (this.originKey) this.lists.saved.next(this.originKey);
    if (!this.router.currentNavigation()) await this.close(true);
  }
}
