import { Component, DestroyRef, inject, OnInit, signal } from "@angular/core";
import { takeUntilDestroyed } from "@angular/core/rxjs-interop";
import { FormControl, Validators } from "@angular/forms";
import { Apollo } from "apollo-angular";
import { firstValueFrom } from "rxjs";
import { AppPermission } from "@/gql";
import { ModalComponentBase, GEEX_I18N, GeexMutation, passwordDigest } from "@geexcode/geex-angular";

import { editTenant, createTenant, tenantAssignablePermissions, type editTenantResult } from "../../graphql/operations.gql";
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
  private readonly apollo = inject(Apollo);
  private readonly destroyRef = inject(DestroyRef);
  readonly initialize = new FormControl(false, { nonNullable: true });
  readonly adminUsername = new FormControl("", { nonNullable: true, validators: [Validators.required, Validators.pattern(/\S/)] });
  readonly password = new FormControl("", { nonNullable: true, validators: [Validators.required, Validators.minLength(6)] });
  readonly available = signal<AppPermission[] | undefined>(undefined);
  readonly loadingPermissions = signal(false);
  selected: string[] = [];
  tenant?: editTenantResult["editTenant"];

  ngOnInit(): void {
    if (this.tenant) this.name.setValue(this.tenant.name);
    else {
      this.code.addValidators(Validators.required);
      this.initialize.valueChanges.pipe(takeUntilDestroyed(this.destroyRef)).subscribe(() => void this.loadPermissions());
    }
    this.code.updateValueAndValidity();
    this.configureForm({
      title: this.tenant ? this.I18N.MultiTenant.edit.updateTitle : this.I18N.MultiTenant.edit.createTitle,
      dirty: () => !!this.code.value || this.name.value !== (this.tenant?.name ?? "") || this.initialize.value,
      saving: this.mutation.pending,
      disabled: () => this.invalid,
      save: () => this.submit(),
    });
  }

  get invalid(): boolean {
    return this.code.invalid || this.name.invalid || (this.initialize.value && (
      this.adminUsername.invalid || this.password.invalid || this.loadingPermissions() ||
      !this.available()?.some(key => this.selected.includes(key))
    ));
  }

  async loadPermissions(): Promise<void> {
    if (!this.initialize.value || this.available() || this.loadingPermissions()) return;
    this.loadingPermissions.set(true);
    try {
      const { data } = await firstValueFrom(this.apollo.query({ query: tenantAssignablePermissions, fetchPolicy: "no-cache" }));
      const granted = new Set(data.myPermissions);
      this.available.set(Object.values(AppPermission).filter(key => granted.has(key)));
    } catch {
      this.available.set(undefined);
    } finally {
      this.loadingPermissions.set(false);
    }
  }

  async submit(): Promise<void> {
    if (this.mutation.pending() || this.invalid) return;
    const tenant = this.tenant;
    const code = tenant?.code ?? this.code.value.trim();
    const name = this.name.value.trim();
    const initialization = !tenant && this.initialize.value ? {
      adminUsername: this.adminUsername.value.trim(),
      password: passwordDigest(this.password.value),
      allowedPermissions: this.available()!.filter(key => this.selected.includes(key)),
    } : undefined;
    const result = tenant
      ? await this.mutation.run(editTenant, { code, name }, ({ editTenant: updated }) =>
          updated?.id === tenant.id && updated.code === code && updated.name === name)
      : await this.mutation.run(createTenant, { request: { code, name, initialization } }, ({ createTenant: created }) =>
          !!created?.id && created.code === code && created.name === name);
    if (result) this.success();
  }
}
