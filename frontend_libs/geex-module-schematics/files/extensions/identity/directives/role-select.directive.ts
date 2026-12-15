import { effect, Directive, OnInit, SimpleChange, inject } from "@angular/core";
import { Apollo } from "apollo-angular";
import { GEEX_I18N } from "@geexcode/geex-angular";
import { NzSelectComponent, type NzSelectOptionInterface } from "ng-zorro-antd/select";
import { map } from "rxjs/operators";

import { rolesCache } from "../graphql/role.operations.gql";

@Directive({
  selector: "[role-select]",
  standalone: false,
})
export class RoleSelectDirective implements OnInit {
  private readonly i18n = inject(GEEX_I18N);
  private loaded = false;

  constructor(
    private host: NzSelectComponent,
    private apollo: Apollo,
  ) {
    this.host.nzDropdownMatchSelectWidth = false;
    this.host.nzOptionOverflowSize = 10;
    this.host.nzAllowClear = true;
    this.host.nzShowSearch = true;
    if (!this.host.nzPlaceHolder) {
      let previous: string | undefined;
      effect(() => {
        const placeholder = this.i18n.Identity.widget.selectRole;
        if (!this.host.nzPlaceHolder || this.host.nzPlaceHolder === previous) {
          this.host.nzPlaceHolder = placeholder;
          previous = placeholder;
        }
      });
    }
  }

  ngOnInit(): void {
    void this.ensureOptions();
    this.host.nzOpenChange.subscribe((open: boolean) => {
      if (open) {
        void this.ensureOptions();
      }
    });
  }

  private async ensureOptions(): Promise<void> {
    if (this.loaded && (this.host.nzOptions?.length ?? 0) > 0) {
      return;
    }
    this.host.nzLoading = true;
    try {
      const options = await this.apollo
        .query({
          query: rolesCache,
          variables: {},
          fetchPolicy: "cache-first",
        })
        .pipe(
          map(x =>
            (x.data.rolesCache ?? [])
              .filter((y): y is NonNullable<typeof y> => y != null)
              .map(
                y =>
                  ({
                    label: y.name,
                    value: y.name,
                  }) satisfies NzSelectOptionInterface,
              ),
          ),
        )
        .firstValuePromise();
      this.applyOptions(options);
      this.loaded = true;
    } finally {
      this.host.nzLoading = false;
    }
  }

  private applyOptions(options: NzSelectOptionInterface[]): void {
    const previous = this.host.nzOptions;
    this.host.nzOptions = options;
    this.host.ngOnChanges({
      nzOptions: new SimpleChange(previous, options, previous == null),
    });
  }
}
