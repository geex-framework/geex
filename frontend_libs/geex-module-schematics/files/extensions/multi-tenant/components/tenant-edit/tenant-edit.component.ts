import { Component, inject, OnInit } from "@angular/core";
import { FormControl, Validators } from "@angular/forms";
import { ModalComponentBase, GEEX_I18N, GeexMutation } from "@geexcode/geex-angular";

import { editTenant, createTenant, type editTenantResult } from "../../graphql/operations.gql";
import { SharedModule } from "@/shared/shared.module";

@Component({
  selector: "app-tenant-edit",
  templateUrl: "./tenant-edit.component.html",
  standalone: true,
  imports: [SharedModule],
})
export class TenantEditComponent extends ModalComponentBase implements OnInit {
  readonly I18N = inject(GEEX_I18N);
  readonly mutation = new GeexMutation();
  readonly code = new FormControl("", { nonNullable: true, validators: Validators.pattern(/\S/) });
  readonly name = new FormControl("", { nonNullable: true, validators: [Validators.required, Validators.pattern(/\S/)] });
  tenant?: editTenantResult["editTenant"];

  ngOnInit(): void {
    if (this.tenant) this.name.setValue(this.tenant.name);
    else this.code.addValidators(Validators.required);
    this.code.updateValueAndValidity();
    this.configureForm({
      title: this.tenant ? this.I18N.MultiTenant.edit.updateTitle : this.I18N.MultiTenant.edit.createTitle,
      dirty: () => !!this.code.value || this.name.value !== (this.tenant?.name ?? ""),
      saving: this.mutation.pending,
      disabled: () => this.code.invalid || this.name.invalid,
      save: () => this.submit(),
    });
  }

  async submit(): Promise<void> {
    if (this.mutation.pending() || this.code.invalid || this.name.invalid) return;
    const tenant = this.tenant;
    const code = tenant?.code ?? this.code.value.trim();
    const name = this.name.value.trim();
    const result = tenant
      ? await this.mutation.run(editTenant, { code, name }, ({ editTenant: updated }) =>
          updated?.id === tenant.id && updated.code === code && updated.name === name)
      : await this.mutation.run(createTenant, { code, name }, ({ createTenant: created }) =>
          !!created?.id && created.code === code && created.name === name);
    if (result) this.success();
  }
}
