import { Component, DestroyRef, inject, OnInit, ViewEncapsulation } from "@angular/core";
import { takeUntilDestroyed } from "@angular/core/rxjs-interop";
import { ControlUIWidget, SFSchemaEnum, SFValue, getData, SFSchemaEnumType, SFUISchemaItem } from "@delon/form";
import { Apollo } from "apollo-angular";
import type { NzSafeAny } from "ng-zorro-antd/core/types";
import { TransferCanMove, TransferChange, TransferItem, TransferSearchChange, TransferSelectChange } from "ng-zorro-antd/transfer";
import { Observable, of } from "rxjs";
import { map } from "rxjs/operators";

import { type RoleMinimal, rolesCache as RolesCacheGql } from "../graphql/role.operations.gql";
import { SFTransferWidgetSchema } from "@delon/form/widgets/transfer";
import { GEEX_I18N } from "@geexcode/geex-angular";

export type RoleTransferWidgetSchema = SFTransferWidgetSchema & SFUISchemaItem & {
  filter?: (role: RoleMinimal) => boolean;
};

@Component({
  selector: "sf-role-transfer",
  template: `<sf-item-wrap [id]="id" [schema]="schema" [ui]="ui" [showError]="showError" [error]="error" [showTitle]="schema.title">
    <nz-transfer
      [nzDataSource]="$any(list)"
      [nzDisabled]="disabled"
      [nzTitles]="ui.titles"
      [nzOperations]="ui.operations"
      [nzListStyle]="ui.listStyle!"
      [nzItemUnit]="ui.itemUnit"
      [nzItemsUnit]="ui.itemsUnit"
      [nzShowSearch]="ui.showSearch"
      [nzFilterOption]="ui.filterOption"
      [nzSearchPlaceholder]="ui.searchPlaceholder"
      [nzNotFoundContent]="ui.notFoundContent"
      [nzCanMove]="_canMove"
      (nzChange)="_change($event)"
      (nzSearchChange)="_searchChange($event)"
      (nzSelectChange)="_selectChange($event)"
    >
    </nz-transfer>
  </sf-item-wrap>`,
  standalone: false,
  preserveWhitespaces: false,
  encapsulation: ViewEncapsulation.None,
})
export class RoleTransferWidget extends ControlUIWidget<RoleTransferWidgetSchema> implements OnInit {
  /* 用于注册小部件 KEY 值 */
  static readonly KEY = "role-transfer";
  private readonly lifetime = inject(DestroyRef);
  list: SFSchemaEnum[] = [];
  private _data: SFSchemaEnum[] = [];

  async ngOnInit() {
    const { titles, operations, itemUnit, itemsUnit, showSearch, filter } = this.ui;
    const i18n = this.injector.get(GEEX_I18N);
    this.ui = {
      titles: titles || [i18n.Common.transfer.notOwned, i18n.Common.transfer.owned],
      operations: operations || ["", ""],
      itemUnit: itemUnit || i18n.Common.transfer.itemUnit,
      itemsUnit: itemsUnit || i18n.Common.transfer.itemUnit,
      showSearch: showSearch || true,
      asyncData: () => {
        return this.injector
          .get(Apollo)
          .query({
            query: RolesCacheGql,
            fetchPolicy: "no-cache",
            variables: {},
          })
          .pipe(
            map(x =>
              (x.data.rolesCache ?? [])
                .filter((y): y is NonNullable<typeof y> => y != null)
                .filter(role => !filter || filter(role))
                .map(y => ({ title: y.name, value: y.id }) as SFSchemaEnumType),
            ),
          );
      },
    };
  }

  override reset(value: SFValue): void {
    getData(this.schema, this.ui, null).pipe(takeUntilDestroyed(this.lifetime)).subscribe(list => {
      let formData = value;
      if (!Array.isArray(formData)) {
        formData = [formData];
      }
      list.forEach((item: SFSchemaEnum) => {
        if (~(formData as NzSafeAny[]).indexOf(item.value)) {
          item.direction = "right";
        }
      });
      this.list = list;
      this._data = list.filter(w => w.direction === "right");
      this.detectChanges();
    });
  }

  private notify(): void {
    this.formProperty.setValue(
      this._data.map(i => i.value),
      false,
    );
  }

  _canMove = (arg: TransferCanMove): Observable<TransferItem[]> => {
    return this.ui.canMove ? this.ui.canMove(arg) : of(arg.list);
  };

  _change(options: TransferChange): void {
    if (this.disabled) return;
    if (options.to === "right") {
      this._data = this._data.concat(...options.list);
    } else {
      this._data = this._data.filter((w: SFSchemaEnum) => options.list.indexOf(w as TransferItem) === -1);
    }
    if (this.ui.change) this.ui.change(options);
    this.notify();
  }

  _searchChange(options: TransferSearchChange): void {
    if (this.ui.searchChange) this.ui.searchChange(options);
    this.detectChanges();
  }

  _selectChange(options: TransferSelectChange): void {
    if (this.ui.selectChange) this.ui.selectChange(options);
    this.detectChanges();
  }
}
