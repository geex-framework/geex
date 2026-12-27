import { Component, computed, forwardRef, inject, input, signal } from "@angular/core";
import { ControlValueAccessor, FormsModule, NG_VALUE_ACCESSOR } from "@angular/forms";
import { ArrayService } from "@delon/util";
import { geex, GEEX_I18N } from "@geexcode/geex-angular";
import { GEEX_ORG_OWNERSHIP_FILTER, type Org, OrgTypeEnum } from "@geexcode/geex-extensions-identity";
import { NzTreeSelectModule } from "ng-zorro-antd/tree-select";

type Selection = string[] | Pick<Org, "id" | "code"> | null;

@Component({
  selector: "app-org-tree-select",
  standalone: true,
  imports: [FormsModule, NzTreeSelectModule],
  providers: [{ provide: NG_VALUE_ACCESSOR, useExisting: forwardRef(() => OrgTreeSelectComponent), multi: true }],
  styles: [":host { display: block; min-width: 90px; } nz-tree-select { width: 100%; }"],
  template: `
    <nz-tree-select [nzNodes]="nodes()" [nzMultiple]="filter()" [nzCheckable]="filter()"
      [nzAllowClear]="true" [nzDropdownMatchSelectWidth]="false" [nzDisabled]="disabled()"
      [nzPlaceHolder]="i18n.Identity.widget.selectOrg" [ngModel]="keys()" [ngModelOptions]="{ standalone: true }"
      (ngModelChange)="select($event)" (nzOpenChange)="!$event && touch()" />
  `,
})
export class OrgTreeSelectComponent implements ControlValueAccessor {
  readonly mode = input<"filter" | "reference">("filter");
  readonly orgTenant = input<string | null>();
  protected readonly i18n = inject(GEEX_I18N);
  private readonly tree = inject(ArrayService);
  private readonly ownership = inject(GEEX_ORG_OWNERSHIP_FILTER);
  protected readonly filter = computed(() => this.mode() === "filter");
  protected readonly disabled = signal(false);
  protected readonly keys = signal<string[] | string | null>(null);
  private readonly options = computed(() => {
    const tenant = this.orgTenant() ?? geex.multiTenant?.current()?.code ?? "";
    const orgs = geex.identity.orgs().filter(org => (org.tenantCode ?? "") === tenant && org.orgType === OrgTypeEnum.Default);
    orgs.sort((a, b) => a.code.localeCompare(b.code));
    if (this.filter()) return orgs.map(org => ({ ...org, disabled: false }));

    // Keep the path to a membership visible, but only its exact tenant and code grant a reference.
    const user = geex.authentication.user();
    const memberships = new Set(user?.orgs.filter(org => (org.tenantCode ?? "") === tenant).map(org => org.code));
    return this.ownership(orgs, user).map(org => ({ ...org, disabled: !memberships.has(org.code) }));
  });

  protected readonly nodes = computed(() => {
    const options = this.options();
    const keys = new Map(options.map(org => [org.code, this.filter() ? org.code : org.id]));
    return this.tree.arrToTreeNode(options.map(org => ({
      key: keys.get(org.code)!,
      parent: keys.get(org.code.substring(0, org.code.lastIndexOf("."))),
      name: org.name,
      disabled: org.disabled,
      expanded: !org.code.includes("."),
    })), { parentIdMapName: "parent", idMapName: "key", titleMapName: "name" });
  });

  private change: (value: Selection) => void = () => {};
  protected touch: () => void = () => {};
  registerOnChange(fn: (value: Selection) => void): void { this.change = fn; }
  registerOnTouched(fn: () => void): void { this.touch = fn; }
  setDisabledState(value: boolean): void { this.disabled.set(value); }
  writeValue(value: Selection): void {
    this.keys.set(Array.isArray(value) ? value : value?.id ?? null);
  }

  protected select(value: string[] | string | null): void {
    if (this.disabled()) return;
    if (this.filter()) {
      this.keys.set(value);
      // NG-ZORRO folds fully checked branches into the parent. List queries use exact codes.
      const selected = new Set(Array.isArray(value) ? value : []);
      for (const org of this.options()) {
        if (selected.has(org.code.substring(0, org.code.lastIndexOf(".")))) selected.add(org.code);
      }
      this.change([...selected]);
    } else {
      const selected = this.options().find(org => org.id === value && !org.disabled);
      if (value != null && !selected) return;
      this.keys.set(selected?.id ?? null);
      this.change(selected ? { id: selected.id, code: selected.code } : null);
    }
  }
}
