import { effect, ChangeDetectorRef, Directive, Input, OnInit, SimpleChange, inject } from "@angular/core";
import { GEEX_I18N } from "@geexcode/geex-angular";
import { Apollo } from "apollo-angular";
import { NzSelectComponent, type NzSelectOptionInterface } from "ng-zorro-antd/select";
import { map } from "rxjs/operators";

import { usersCache, type UserMinimal } from "../graphql/user.operations.gql";

@Directive({
  selector: "[user-select]",
  // eslint-disable-next-line @angular-eslint/prefer-standalone -- SharedModule 声明并导出此指令.
  standalone: false,
})
export class UserSelectDirective implements OnInit {
  private readonly i18n = inject(GEEX_I18N);
  private readonly cdr = inject(ChangeDetectorRef);
  private readonly host = inject(NzSelectComponent);
  private readonly apollo = inject(Apollo);
  private loadSequence = 0;
  private users: UserMinimal[] = [];
  private scope?: { enabledOnly?: boolean; orgCode?: string | null };

  @Input() set userScope(scope: { enabledOnly?: boolean; orgCode?: string | null } | undefined) {
    this.scope = scope;
    this.applyOptions();
  }
  private lockedIds = new Set<string>();

  @Input() set lockedUserIds(ids: readonly string[] | null | undefined) {
    this.lockedIds = new Set(ids ?? []);
    this.applyOptions();
  }

  constructor() {
    this.host.nzDropdownMatchSelectWidth = false;
    this.host.nzOptionOverflowSize = 10;
    this.host.nzAllowClear = true;
    this.host.nzShowSearch = true;
    if (!this.host.nzPlaceHolder) {
      let previous: string | undefined;
      effect(() => {
        const placeholder = this.i18n.Identity.widget.selectUser;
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
    const sequence = ++this.loadSequence;
    this.host.nzLoading = true;
    try {
      const users = await this.apollo
        .query({
          query: usersCache,
          variables: {},
          fetchPolicy: "no-cache",
        })
        .pipe(
          map(x =>
            (x.data.usersCache ?? [])
              .filter((y): y is NonNullable<typeof y> => y != null),
          ),
        )
        .firstValuePromise();
      if (sequence !== this.loadSequence) return;
      this.users = users;
      this.applyOptions();
    } catch {
      // The Apollo error link reports the failure. Reopening the selector retries the query.
    } finally {
      if (sequence === this.loadSequence) this.host.nzLoading = false;
      this.cdr.markForCheck();
    }
  }

  private applyOptions(): void {
    const { enabledOnly, orgCode } = this.scope ?? {};
    const options: NzSelectOptionInterface[] = this.users
      .filter(user => (!enabledOnly || user.isEnable) && (!orgCode || user.orgCodes.includes(orgCode)))
      .map(user => ({
        label: `${user.username}${user.nickname ? ` (${user.nickname})` : ""}`,
        value: user.id,
        disabled: this.lockedIds.has(user.id),
      }));
    for (const id of this.lockedIds) {
      if (!options.some(option => option.value === id)) options.push({ label: id, value: id, disabled: true });
    }
    const previous = this.host.nzOptions;
    this.host.nzOptions = options;
    this.host.ngOnChanges({
      nzOptions: new SimpleChange(previous, options, previous == null),
    });
  }
}
