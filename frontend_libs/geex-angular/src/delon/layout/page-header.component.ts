import { NgTemplateOutlet } from "@angular/common";
import { Component, computed, contentChild, Directive, effect, inject, input, output, TemplateRef, ViewEncapsulation } from "@angular/core";
import { toSignal } from "@angular/core/rxjs-interop";
import { ActivatedRoute, Router, RouterLink } from "@angular/router";
import { PageHeaderModule } from "@delon/abc/page-header";
import { ReuseTabService } from "@delon/abc/reuse-tab";
import { ALAIN_I18N_TOKEN, MenuService, TitleService } from "@delon/theme";
import { NzBreadCrumbModule } from "ng-zorro-antd/breadcrumb";
import { NzButtonModule } from "ng-zorro-antd/button";
import { NzIconModule } from "ng-zorro-antd/icon";

import { geexTabPath } from "../router/geex-tab-policy";
import { isRouteActive } from "../router/geex-tab.service";
import { tabPageType, type TabPageType } from "../router/tab-page-type";
import { GEEX_I18N } from "../tokens";

@Directive()
export abstract class GeexPageLayout {
  readonly title = input.required<string>();
  readonly parentUrl = input<string>();
  readonly headerTags = contentChild<TemplateRef<void>>("headerTags");
  readonly headerAction = contentChild<TemplateRef<void>>("headerAction");
  readonly headerInfo = contentChild<TemplateRef<void>>("headerInfo");
  readonly headerTab = contentChild<TemplateRef<void>>("headerTab");
}

@Component({
  selector: "geex-page-header",
  standalone: true,
  imports: [NgTemplateOutlet, PageHeaderModule, RouterLink, NzBreadCrumbModule, NzButtonModule, NzIconModule],
  encapsulation: ViewEncapsulation.None,
  styleUrl: "./page-header.component.css",
  template: `
    <page-header class="geex-header" [title]="heading" [action]="action() || showBack() ? actions : null"
      [tab]="tab() ? tabs : null" [autoBreadcrumb]="false" [autoTitle]="false" [syncTitle]="false">
      @if (info()) {
        <div class="geex-page-info" data-geex-region="页头.信息栏"><ng-container [ngTemplateOutlet]="info()" /></div>
      }
      <ng-content />
    </page-header>
    <ng-template #heading>
      <span class="geex-page-heading" data-geex-region="页头.标题栏">
        @if (ancestors().length || recordName()) {
          <nz-breadcrumb data-geex-region="页头.面包屑" [nzSeparator]="separator">
            @for (item of ancestors(); track $index) {
              <nz-breadcrumb-item>
                @if (item.link) {
                  <a [routerLink]="item.link">{{ item.i18n ? i18n.fanyi(item.i18n) : item.text }}</a>
                } @else {
                  {{ item.i18n ? i18n.fanyi(item.i18n) : item.text }}
                }
              </nz-breadcrumb-item>
            }
            @if (recordName()) {
              <nz-breadcrumb-item>{{ title() }}</nz-breadcrumb-item>
            }
          </nz-breadcrumb>
          <ng-container [ngTemplateOutlet]="separator" />
        }
        <span class="geex-page-title" data-geex-region="页头.标题栏.标题文本" [title]="displayTitle()">
          @if (recordName() && recordUrl(); as url) {
            <a [routerLink]="url">{{ displayTitle() }}</a>
          } @else {
            {{ displayTitle() }}
          }
        </span>
        @if (tags()) {
          <span data-geex-region="页头.标题栏.标签文本"><ng-container [ngTemplateOutlet]="tags()" /></span>
        }
      </span>
    </ng-template>
    <ng-template #separator><i nz-icon nzType="right" class="geex-path-separator"></i></ng-template>
    <ng-template #actions>
      <div class="geex-page-actions" data-geex-region="页头.标题栏.交互区域">
        <ng-container [ngTemplateOutlet]="action()" />
        @if (showBack()) {
          <button type="button" nz-button nzType="text" data-geex-region="页头.返回按钮" [disabled]="backDisabled()" (click)="back.emit()">
            <i nz-icon nzType="arrow-left"></i>{{ backText() || labels.Geex.back }}
          </button>
        }
      </div>
    </ng-template>
    <ng-template #tabs><div class="geex-page-tabs" data-geex-region="页头.Tab栏"><ng-container [ngTemplateOutlet]="tab()" /></div></ng-template>
  `,
})
export class GeexPageHeaderComponent {
  readonly title = input.required<string>();
  readonly pageType = input<TabPageType>();
  readonly parentUrl = input<string>();
  readonly recordName = input<string | null>();
  readonly recordUrl = input<string>();
  readonly tags = input<TemplateRef<void>>();
  readonly action = input<TemplateRef<void>>();
  readonly info = input<TemplateRef<void>>();
  readonly tab = input<TemplateRef<void>>();
  readonly showBack = input(false);
  readonly backDisabled = input(false);
  readonly backText = input<string>();
  readonly back = output<void>();

  protected readonly displayTitle = computed(() => this.recordName() || this.title());
  protected readonly i18n = inject(ALAIN_I18N_TOKEN);
  protected readonly labels = inject(GEEX_I18N);
  private readonly menus = inject(MenuService);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  private readonly titles = inject(TitleService);
  private readonly tabs = inject(ReuseTabService, { optional: true });
  private readonly path = "/" + this.route.snapshot.pathFromRoot.flatMap(route => route.url.map(segment => segment.path)).join("/");

  private readonly menuChanges = toSignal(this.menus.change);
  protected readonly ancestors = computed(() => {
    this.menuChanges();
    const parent = this.parentUrl();
    return this.menus.getPathByUrl(parent || this.path, true)
      .filter(item => !item.hideInBreadcrumb && (item.i18n || item.text) && (!item.link || geexTabPath(item.link) !== this.path));
  });

  constructor() {
    effect(() => {
      const title = this.displayTitle();
      // A slow response from a detached page must not rename the active tab.
      this.router.navigationReload();
      if (!isRouteActive(this.router, this.route)) return;
      if (this.tabs) tabPageType(this.route.snapshot).set(this.pageType());
      if (!title) return;
      this.titles.setTitle(title);
      if (this.tabs) this.tabs.title = title;
    });
  }
}
