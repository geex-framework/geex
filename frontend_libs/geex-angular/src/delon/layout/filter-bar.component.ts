import { NgTemplateOutlet } from "@angular/common";
import { Component, contentChild, inject, input, output, signal, TemplateRef } from "@angular/core";
import { NzButtonModule } from "ng-zorro-antd/button";
import { NzIconModule } from "ng-zorro-antd/icon";
import { NzToolTipModule } from "ng-zorro-antd/tooltip";
import { GEEX_I18N } from "../tokens";

/** Place inside the owning inline form so both rows share submission and reset. */
@Component({
  selector: "geex-filter-bar",
  standalone: true,
  imports: [NgTemplateOutlet, NzButtonModule, NzIconModule, NzToolTipModule],
  styles: [`
    :host, .extended, .actions { display: flex; flex-wrap: wrap; align-items: center; gap: 8px 12px; }
    :host { width: 100%; min-width: 0; }
    .extended { flex-basis: 100%; }
    .extended[hidden] { display: none; }
    .actions { gap: 8px; }
  `],
  template: `
    <ng-content />
    <div class="actions" data-geex-region="页头.筛选栏.交互区域">
      <ng-content select="[filterActions]">
        <button nz-button nzType="primary" type="submit"><i nz-icon nzType="search"></i>{{ labels.Geex.query }}</button>
        <button nz-button type="button" (click)="resetFilters.emit()">{{ labels.Geex.resetFilters }}</button>
      </ng-content>
      @if (extended()) {
        <button nz-button nzType="link" type="button" nz-tooltip [nzTooltipTitle]="expanded() ? null : summary().join(' / ') || null"
          [attr.aria-expanded]="expanded()" (click)="expanded.set(!expanded())">
          {{ expanded() ? labels.Geex.collapseFilters : labels.Geex.expandFilters }}
          @if (!expanded() && summary().length) {
            ({{ labels.Geex.activeFilters.replace('{count}', '' + summary().length) }})
          }
          <i nz-icon [nzType]="expanded() ? 'up' : 'down'"></i>
        </button>
      }
    </div>
    @if (extended()) {
      <div class="extended" data-geex-region="页头.筛选栏.扩展筛选栏" [hidden]="!expanded()">
        <ng-container [ngTemplateOutlet]="extended()" />
      </div>
    }
  `,
})
export class GeexFilterBarComponent {
  readonly resetFilters = output<void>();
  readonly summary = input<readonly string[]>([]);
  protected readonly labels = inject(GEEX_I18N);
  protected readonly expanded = signal(false);
  protected readonly extended = contentChild<TemplateRef<void>>("extendedFilters");
}
