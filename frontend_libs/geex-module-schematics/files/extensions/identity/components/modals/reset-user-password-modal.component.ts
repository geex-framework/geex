import { Component, inject, Input, OnInit } from "@angular/core";
import { ACLService } from "@delon/acl";
import { ModalHelper } from "@delon/theme";
import { GEEX_I18N, GeexMutation, ModalComponentBase, passwordDigest } from "@geexcode/geex-angular";
import { NzMessageService } from "ng-zorro-antd/message";

import { AppPermission } from "@/gql";
import { SharedModule } from "@/shared/shared.module";
import { resetUserPassword } from "../../graphql/user.operations.gql";

@Component({
  standalone: true,
  imports: [SharedModule],
  template: `
    <strong>{{ username }}</strong>
    <label class="d-block mt-md">
      {{ labels.resetPasswordPrompt }}
      <input nz-input [(ngModel)]="password" type="password" autocomplete="new-password" [disabled]="mutation.pending()" />
    </label>
  `,
})
export class ResetUserPasswordModalComponent extends ModalComponentBase implements OnInit {
  @Input() userId!: string;
  @Input() username!: string;
  readonly labels = inject(GEEX_I18N).Identity.user;
  private readonly acl = inject(ACLService);
  private readonly message = inject(NzMessageService);
  readonly mutation = new GeexMutation();
  password = "";

  static open(modal: ModalHelper, userId: string, username: string): void {
    modal.createStatic(ResetUserPasswordModalComponent, { userId, username }, ResetUserPasswordModalComponent.formOptions).subscribe();
  }

  ngOnInit(): void {
    this.configureForm({
      title: this.labels.resetPassword,
      disabled: () => !this.password,
      dirty: () => !!this.password,
      saving: this.mutation.pending,
      save: () => this.submit(),
    });
  }

  private async submit(): Promise<void> {
    if (!this.password || !this.userId || !this.acl.can(AppPermission.identity_mutation_resetUserPassword)) return;
    const request = { userId: this.userId, password: passwordDigest(this.password) };
    if (!(await this.mutation.run(resetUserPassword, { request }, data => data.resetUserPassword?.id === this.userId))) return;
    this.password = "";
    this.message.success(this.labels.resetSuccess);
    this.success();
  }
}
