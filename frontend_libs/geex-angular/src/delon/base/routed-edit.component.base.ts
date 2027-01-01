import { Component, effect, inject, signal, viewChild } from "@angular/core";
import { NavigationCancel, NavigationEnd, NavigationError, NavigationSkipped } from "@angular/router";
import type { ACLCanType } from "@delon/acl";
import { isEqual } from "lodash-es";
import { filter, firstValueFrom } from "rxjs";
import { GeexEditConflict } from "../../edit-conflict";
import { acceptForm } from "../../extensions/form-changes";
import { bindMutationLayout, resetMutationDraft } from "../../mutation-draft";
import { EditPageLayoutComponent } from "../layout/edit-page-layout.component";
import { injectGeexCanLeave, isRouteActive, ListInvalidation } from "../router/geex-tab.service";
import { GeexHint, GeexTypedFormGroup } from "../types";
import { RoutedComponent } from "./routed.component.base";

type Revisioned<T> = T & { id: string; revision: string };

@Component({ template: "", standalone: true })
export abstract class RoutedEditComponent<
  TParams extends GeexHint<{ id?: string }> = { id?: string },
  TEntity extends GeexHint<{ id?: string }> = { id?: string },
  TEditSchema extends object = object,
> extends RoutedComponent<TParams> {
  readonly editConflict = new GeexEditConflict();
  entity?: GeexHint<TEntity>;
  /** pims 旧契约：表单原始快照（用于脏检查与关闭时重置）。 */
  originalValue?: TEditSchema;
  // Conflict recovery can replace the form without a navigation or a change to the page title.
  private readonly currentForm = signal<GeexTypedFormGroup<TEditSchema> | undefined>(undefined);

  get entityForm(): GeexTypedFormGroup<TEditSchema> | undefined {
    return this.currentForm();
  }

  set entityForm(form: GeexTypedFormGroup<TEditSchema> | undefined) {
    if (this.currentForm() !== form) resetMutationDraft(this.mutation);
    this.currentForm.set(form);
  }

  private readonly layout = viewChild(EditPageLayoutComponent);
  private readonly lists = inject(ListInvalidation);
  private originKey?: string;
  readonly canLeave = injectGeexCanLeave(this, () => this.unsavedConfirmTitle);

  constructor() {
    super();
    effect(onCleanup => {
      const layout = this.layout();
      if (layout) onCleanup(bindMutationLayout(layout, this.mutation));
    });
  }

  /** pims 旧契约：返回（reload 时关闭当前页签并回源刷新）。 */
  async back(reload: boolean = false) {
    if (reload) {
      const fallback = this.router.createUrlTree([this.params().id ? "../../" : "../"], { relativeTo: this.route });
      await this.tabs.closeCurrent({ fallbackUrl: this.router.serializeUrl(fallback), refreshOrigin: true });
    } else {
      this.location.back();
    }
  }

  protected override beforeOnRouted(): void {
    // Upload and template editors reuse the same form across route loads.
    resetMutationDraft(this.mutation);
    // history.state belongs to a different tab if the request finishes in the background.
    this.originKey = this.lists.originKey;
  }

  protected bindForm(form: GeexTypedFormGroup<TEditSchema>): void {
    this.editConflict.reset();
    acceptForm(form);
    this.entityForm = form;
  }

  private awaitingCommit?: Revisioned<TEntity>;

  protected editReview?: {
    project: (value: TEditSchema) => Partial<TEditSchema>;
    read: (id: string) => Promise<Revisioned<TEntity> | null | undefined>;
    apply: (item: Revisioned<TEntity>) => void;
    labels: () => Record<string, string>;
    allow: (item: Revisioned<TEntity>) => boolean;
  };

  protected override changeBusy(): boolean {
    return super.changeBusy() || this.saving || this.editConflict.refreshing();
  }

  protected override async checkDataChange(current = () => true): Promise<void> {
    const review = this.editReview;
    const detail = this.entity as Revisioned<TEntity> | undefined;
    const form = this.entityForm;
    if (!review || !form || !detail?.id || this.editConflict.has(form)) return;
    const params = this.params();
    const latest = await review.read(detail.id);
    if (!current() || params !== this.params() || this.entity !== detail || form !== this.entityForm ||
        this.saving || this.mutation.pending() || this.editConflict.has(form)) return;
    if (latest?.id === detail.id && typeof latest.revision === "string") {
      if (latest.revision === detail.revision || this.acceptCommitted(latest)) return;
      if (latest.revision && !form.dirty) {
        review.apply(latest);
        return;
      }
    }
    await this.rejectEdit(detail, review.read, review.apply, latest);
  }

  /** The mutation detail is materialized before commit. A notification or the next edit can verify it. */
  protected rememberSaved(detail: Revisioned<TEntity>): void {
    this.entity = detail;
    this.awaitingCommit = detail;
  }

  protected acceptCommitted(latest: Revisioned<TEntity> | null | undefined): boolean {
    const detail = this.awaitingCommit;
    if (!detail || detail !== this.entity || !latest) return false;
    if (!latest.revision) throw new Error("Missing committed revision");
    if (!isEqual(latest, { ...detail, revision: latest.revision })) return false;
    this.entity = latest;
    this.awaitingCommit = undefined;
    return true;
  }

  /** An edit can fail because a related record is missing while the original target is still current. */
  protected reviewEditFailure(form: GeexTypedFormGroup<TEditSchema>): Promise<false> {
    const detail = this.entity as Revisioned<TEntity> | undefined;
    const review = this.editReview;
    if (!detail || !review || form !== this.entityForm || !(this.mutation.conflicted || this.mutation.notFound))
      return Promise.resolve(false);
    const missing = this.mutation.notFound;
    return this.rejectEdit(detail, async id => {
      const latest = await review.read(id);
      if (missing && latest?.id === id && latest.revision === detail.revision &&
          this.entity === detail && this.entityForm === form) this.editConflict.reset();
      return latest;
    }, review.apply);
  }

  protected async rejectEdit(
    detail: Revisioned<TEntity>,
    read: (id: string) => Promise<Revisioned<TEntity> | null | undefined>,
    apply: (value: Revisioned<TEntity>) => void,
    initial?: Revisioned<TEntity> | null,
  ): Promise<false> {
    const form = this.entityForm;
    if (!form) return false;
    const params = this.params();
    const review = this.editReview;
    let edits: Record<string, unknown> = {};
    let snapshot: unknown;
    return this.editConflict.reject(form, {
      current: () => params === this.params() && form === this.entityForm && detail === this.entity,
      confirm: () => this.mutation.confirmRefresh(),
      review: review && (async latest => {
        snapshot = form.getRawValue();
        edits = form.getChanges(review.project) as Record<string, unknown>;
        const fields = review.labels();
        const keys = Object.keys(edits);
        const allowed = review.allow(latest) && keys.length > 0 && keys.every(key => Object.hasOwn(fields, key));
        const rows = Object.entries(fields).flatMap(([key, label]) => {
          const baseline = (detail as Record<string, unknown>)[key];
          const value = (latest as Record<string, unknown>)[key];
          const changed = Object.hasOwn(edits, key);
          return changed || !isEqual(baseline, value)
            ? [{ label, baseline, latest: value, draft: edits[key], changed }] : [];
        });
        const decision = await this.mutation.reviewChanges(rows, allowed);
        if (!isEqual(snapshot, form.getRawValue()) || (decision === "overwrite" && (!allowed || !review.allow(latest))))
          return "keep";
        return decision;
      }),
      read: async () => {
        const current = initial ?? await read(detail.id);
        initial = undefined;
        if (current?.id === detail.id && typeof current.revision === "string" && (!detail.revision || current.revision)) return current;
        this.msgSrv.error(current === null ? this.I18N.Geex.http.status[404] : this.I18N.Geex.editLoadFailed);
        return;
      },
      apply: (latest, overwrite) => {
        apply(latest);
        if (overwrite && this.entityForm) {
          // bindForm captured the compared baseline. Preserve only explicitly reviewed edits.
          this.entityForm.patchValue(edits as Partial<TEditSchema>);
          this.entityForm.markAsDirty();
        }
      },
    });
  }

  protected async revisionForEdit(
    detail: Revisioned<TEntity>,
    read: (id: string) => Promise<Revisioned<TEntity> | null | undefined>,
    changed: (latest: Revisioned<TEntity>) => Promise<unknown>,
  ): Promise<string | undefined> {
    if (detail !== this.entity) return;
    if (detail !== this.awaitingCommit) return detail.revision;
    const form = this.entityForm;
    let current;
    try {
      current = await read(detail.id);
    } catch {
      return;
    }
    if (detail !== this.entity || form !== this.entityForm) return;
    if (!current?.revision || current.id !== detail.id) {
      this.msgSrv.error(this.I18N.Geex.editLoadFailed);
      return;
    }
    if (this.acceptCommitted(current)) return current.revision;
    await changed(current);
    return;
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

  protected readonly listPermission?: ACLCanType;

  protected get fallbackUrl(): string {
    if (this.listPermission !== undefined && !this.can(this.listPermission)) return "/";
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
