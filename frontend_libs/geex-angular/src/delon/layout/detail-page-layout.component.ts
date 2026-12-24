import { afterNextRender, Component, DestroyRef, ElementRef, inject, input, output, viewChild } from "@angular/core";
import { GeexPageHeaderComponent, GeexPageLayout } from "./page-header.component";

@Component({
  selector: "detail-page-layout",
  standalone: true,
  imports: [GeexPageHeaderComponent],
  styles: [`
    :host { display: block; }
    .detail { --gap: var(--geex-panel-gap, 12px); --side-top: var(--geex-sticky-top, var(--gap));
      display: flex; gap: var(--gap); align-items: flex-start; }
    .main { flex: 1; min-width: 0; overflow-wrap: anywhere; }
    aside { width: clamp(248px, 24%, 320px); position: sticky; top: var(--side-top);
      max-height: calc(100dvh - var(--side-top) - var(--gap)); overflow: auto; overflow-wrap: anywhere; }
    @media (min-width: 961px) and (min-height: 600px) {
      .detail { --side-top: calc(var(--geex-sticky-top, 0px) + var(--geex-header-height, 0px) + var(--gap)); }
    }
    aside:empty { display: none; }
    @media (max-width: 960px) {
      .detail { display: block; }
      aside { width: auto; position: static; margin-top: var(--gap); max-height: none; }
    }
  `],
  template: `
    <geex-page-header [title]="title()" [parentUrl]="parentUrl()" [tags]="headerTags()" [info]="headerInfo()"
      [action]="headerAction()" [tab]="headerTab()" [showBack]="showBack()" [backText]="backText()" (back)="back.emit()" />
    <div class="detail" data-geex-region="页体">
      <div class="main" data-geex-region="页体.主要内容区域"><ng-content /></div>
      <aside data-geex-region="页体.右侧浮动内容区域"><ng-content select="[sidebar]" /></aside>
    </div>
  `,
})
export class DetailPageLayoutComponent extends GeexPageLayout {
  private readonly heading = viewChild.required(GeexPageHeaderComponent, { read: ElementRef<HTMLElement> });

  constructor() {
    super();
    const host = inject<ElementRef<HTMLElement>>(ElementRef).nativeElement;
    const destroy = inject(DestroyRef);
    // The title, actions and metadata can wrap independently of the viewport.
    afterNextRender(() => {
      const observer = new ResizeObserver(([entry]) => {
        host.style.setProperty("--geex-header-height", `${entry.borderBoxSize[0].blockSize}px`);
      });
      observer.observe(this.heading().nativeElement);
      destroy.onDestroy(() => observer.disconnect());
    });
  }

  readonly showBack = input(true);
  readonly backText = input<string>();
  readonly back = output<void>();
}
