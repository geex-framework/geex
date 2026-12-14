import { GeexMutation } from "@geexcode/geex-angular";
import { Component, inject, OnInit } from "@angular/core";
import { Apollo } from "apollo-angular";
import { NzModalRef } from "ng-zorro-antd/modal";
import { GEEX_I18N } from "@geexcode/geex-angular";

import { editTenant, createTenant } from "../../graphql/operations.gql";
import { SharedModule } from "@/shared/shared.module";

@Component({
  selector: "app-tenant-edit",
  templateUrl: "./tenant-edit.component.html",
  styles: [],
  standalone: true,
  imports: [SharedModule],
})
export class TenantEditComponent implements OnInit {
  readonly mutation = new GeexMutation();
  readonly I18N = inject(GEEX_I18N);
  constructor(
    private modalRef: NzModalRef,
    private apollo: Apollo,
  ) {}
  isCreate: boolean;
  name: string;
  code: string;
  ngOnInit(): void {
    if (this.code && this.code.length > 0) {
      this.isCreate = false;
    } else {
      this.isCreate = true;
    }
  }
  async submit() {
    if (this.isCreate) {
      if (!(await this.mutation.run(createTenant, { code: this.code, name: this.name }, data => !!data.createTenant?.id))) return;
    } else {
      if (!(await this.mutation.run(editTenant, { code: this.code, name: this.name }, data => !!data.editTenant?.id))) return;
    }
    this.modalRef.close(true);
  }
}
