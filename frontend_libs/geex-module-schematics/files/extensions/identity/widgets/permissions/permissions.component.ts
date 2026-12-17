import { Component, computed, inject, input, model, signal } from "@angular/core";
import { FormsModule } from "@angular/forms";
import { NzIconModule } from "ng-zorro-antd/icon";
import { NzInputModule } from "ng-zorro-antd/input";
import { NzTreeModule, type NzFormatEmitEvent, type NzTreeNode, type NzTreeNodeOptions } from "ng-zorro-antd/tree";

import { GEEX_APP_PERMISSION, GEEX_I18N } from "@geexcode/geex-angular";
import { GEEX_PERMISSION_FILTER } from "@geexcode/geex-extensions-identity";

@Component({
  selector: "app-permissions",
  templateUrl: "./permissions.component.html",
  styles: [".permission-label { white-space: normal; overflow-wrap: anywhere; }"],
  standalone: true,
  imports: [FormsModule, NzTreeModule, NzInputModule, NzIconModule],
})
export class PermissionsComponent {
  readonly permissions = model<string[]>([]);
  readonly availablePermissions = input<readonly string[]>();
  readonly disabled = input(false);
  readonly search = signal("");
  readonly I18N = inject(GEEX_I18N);
  private readonly appPermission = inject(GEEX_APP_PERMISSION);
  private readonly permissionFilter = inject(GEEX_PERMISSION_FILTER);

  private readonly options = computed(() => {
    const available = this.availablePermissions();
    return this.permissionFilter(Object.values(this.appPermission))
      .filter(key => !available || available.includes(key))
      .sort();
  });

  readonly nodes = computed<NzTreeNodeOptions[]>(() => {
    const query = this.search().trim().toLowerCase();
    const groups = new Map<string, NzTreeNodeOptions>();
    const common = { selectable: false, disableCheckbox: this.disabled() };
    for (const key of this.options()) {
      const module = key.split("_")[0];
      const group = this.I18N.permissions.get(module, module);
      const title = this.I18N.permissions.get(key, key);
      if (query && ![group, title, key].some(value => value.toLowerCase().includes(query))) continue;
      if (!groups.has(module)) groups.set(module, { ...common, key: module, title: group, children: [] });
      groups.get(module)!.children!.push({ ...common, key, title, isLeaf: true });
    }
    return groups.size ? [{
      ...common, key: "all", children: [...groups.values()],
      title: query ? this.I18N.Identity.permission.matches : this.I18N.Identity.widget.permissionsAll,
    }] : [];
  });

  readonly expandedKeys = computed(() => ["all", ...(this.search().trim()
    ? (this.nodes()[0]?.children ?? []).map(node => node.key) : [])]);

  readonly checkedKeys = computed(() => {
    const visible = new Set(this.nodes()[0]?.children?.flatMap(group => group.children!.map(node => node.key)));
    return this.permissions().filter(key => visible.has(key));
  });

  check({ node }: NzFormatEmitEvent): void {
    if (!node || this.disabled()) return;
    const selected = new Set(this.permissions());
    const apply = (item: NzTreeNode) => {
      if (!item.isLeaf) item.getChildren().forEach(apply);
      else if (item.isChecked) selected.add(item.key);
      else selected.delete(item.key);
    };
    apply(node);
    this.permissions.set(this.options().filter(key => selected.has(key)));
  }
}
