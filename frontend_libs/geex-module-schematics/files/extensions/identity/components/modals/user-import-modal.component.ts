import { Component, inject, OnInit, signal } from "@angular/core";
import { XlsxService } from "@delon/abc/xlsx";
import { ALAIN_I18N_TOKEN } from "@delon/theme";
import { GEEX_I18N, GeexMutation, loadXlsx, ModalComponentBase } from "@geexcode/geex-angular";
import { readUserImport, userImportHeaders } from "@geexcode/geex-extensions-identity";
import { Apollo } from "apollo-angular";
import { ACLService } from "@delon/acl";
import { AppPermission, type ImportUsersRequest } from "@/gql";
import { NzMessageService } from "ng-zorro-antd/message";

import { SharedModule } from "@/shared/shared.module";
import { importUsers, previewUserImport, type previewUserImportResult } from "../../graphql/user.operations.gql";

type Rows = Awaited<ReturnType<typeof readUserImport>>;
type Errors = previewUserImportResult["previewUserImport"]["errors"];

@Component({
  standalone: true,
  imports: [SharedModule],
  template: `
    <nz-alert nzType="info" nzShowIcon [nzMessage]="labels.importHelp" />
    <div class="my-md">
      <button nz-button type="button" (click)="download()">
        <i nz-icon nzType="download"></i>{{ labels.downloadTemplate }}
      </button>
      <input #file hidden type="file" accept=".xlsx" (change)="preview(file)" />
      <button nz-button type="button" [nzLoading]="checking()" [disabled]="mutation.pending()" (click)="file.click()">
        <i nz-icon nzType="upload"></i>{{ labels.chooseFile }}
      </button>
      {{ filename }}
    </div>
    @if (problem()) {
      <nz-alert nzType="error" nzShowIcon [nzMessage]="problem()" />
    }
    @if (review().length) {
      <nz-alert [nzType]="invalid() ? 'warning' : 'success'" nzShowIcon
        [nzMessage]="(invalid() ? labels.importInvalid : labels.importReady).replace('{count}', '' + review().length)" />
      <nz-table nzTableLayout="fixed" [nzScroll]="{ x: '776px' }" #table nzSize="small" [nzData]="review()" [nzPageSize]="8" [nzHideOnSinglePage]="true">
        <thead><tr>
          <th nzAlign="center" nzWidth="72px" nzLeft>{{ labels.sheetRow }}</th>
          <th nzAlign="center" nzWidth="164px" nzLeft>{{ labels.columnUsername }}</th>
          <th nzAlign="center" nzWidth="148px">{{ labels.schemaOrgCodes }}</th>
          <th nzAlign="center" nzWidth="148px">{{ labels.columnRoles }}</th>
          <th nzAlign="center" nzWidth="244px">{{ labels.checkResult }}</th>
        </tr></thead>
        <tbody>
          @for (row of table.data; track row.rowNumber) {
            <tr>
              @let username = row.username || '-';
              @let orgCodes = row.orgCodes.join(', ') || '-';
              @let roleCodes = row.roleCodes.join(', ') || '-';
              @let result = row.errors.length ? row.errors.join(' / ') : labels.checkPassed;
              <td nzLeft nzAlign="right">{{ row.rowNumber }}</td>
              <td nzLeft nzAlign="left" [title]="username"><span class="d-block text-truncate">{{ username }}</span></td>
              <td nzEllipsis [title]="orgCodes">{{ orgCodes }}</td>
              <td nzEllipsis [title]="roleCodes">{{ roleCodes }}</td>
              <td nzEllipsis nz-tooltip [nzTooltipTitle]="result" [class.text-error]="row.errors.length"
                  [nzAlign]="row.errors.length ? 'left' : 'center'">{{ result }}</td>
            </tr>
          }
        </tbody>
      </nz-table>
    }
  `,
})
export class UserImportModalComponent extends ModalComponentBase implements OnInit {
  private readonly acl = inject(ACLService);
  private readonly apollo = inject(Apollo);
  private readonly xlsx = inject(XlsxService);
  private readonly locale = inject(ALAIN_I18N_TOKEN);
  private readonly messages = inject(NzMessageService);
  readonly labels = inject(GEEX_I18N).Identity.user;
  readonly mutation = new GeexMutation();
  readonly checking = signal(false);
  readonly invalid = signal(false);
  readonly problem = signal("");
  readonly review = signal<Array<Pick<Rows[number], "rowNumber" | "username" | "orgCodes" | "roleCodes"> & { errors: string[] }>>([]);
  filename = "";
  private rows: Rows = [];
  private references?: ImportUsersRequest["references"];

  ngOnInit() {
    this.configureForm({
      title: this.labels.importUsers, saveText: this.labels.confirmImport,
      saving: () => this.mutation.pending() || this.checking(),
      disabled: () => !this.review().length || this.invalid(),
      dirty: () => false,
      save: () => this.submit(),
    });
  }

  async download() {
    try {
      await loadXlsx();
      const data = [userImportHeaders(this.locale.currentLang)];
      await this.xlsx.export({ filename: this.labels.templateName + ".xlsx", sheets: [{ data }] });
    } catch {
      this.messages.error(this.labels.downloadFailed);
    }
  }

  private canImport(rows: Rows): boolean {
    if (!this.acl.can(AppPermission.identity_mutation_importUsers)) {
      this.problem.set(this.labels.importDenied);
    } else if (!this.acl.can(AppPermission.identity_mutation_assignRoles) && rows.some(row => row.roleCodes.length)) {
      this.problem.set(this.labels.importRolesDenied);
    } else if (!this.acl.can(AppPermission.identity_mutation_assignOrgs) && rows.some(row => row.orgCodes.length)) {
      this.problem.set(this.labels.importOrgsDenied);
    } else {
      return true;
    }
    this.invalid.set(true);
    return false;
  }

  async preview(input: HTMLInputElement) {
    const file = input.files?.[0];
    if (!file || this.checking() || this.mutation.pending()) return;
    input.value = "";
    this.checking.set(true);
    this.filename = file.name;
    this.review.set([]);
    this.problem.set("");
    this.rows = [];
    this.references = undefined;
    try {
      const rows = await readUserImport(file);
      if (!rows.length) {
        this.problem.set(this.labels.importEmpty);
        return;
      }
      if (!this.canImport(rows)) return;
      const { data } = await this.apollo.query({
        query: previewUserImport, variables: { request: { rows } }, fetchPolicy: "no-cache", errorPolicy: "none",
      }).firstValuePromise();
      const { errors, references } = data.previewUserImport;
      if (!errors.length && !references) {
        this.problem.set(this.labels.importFailed);
        return;
      }
      if (references) {
        this.references = {
          organizations: references.organizations.map(({ id, code }) => ({ id, code })),
          roles: references.roles.map(({ id, code }) => ({ id, code })),
        };
      }
      this.rows = rows;
      this.showResults(errors);
    } catch {
      this.problem.set(this.labels.importFailed);
    } finally {
      this.checking.set(false);
    }
  }

  private showResults(errors: Errors) {
    this.invalid.set(errors.length > 0);
    const byRow = new Map<number, string[]>();
    for (const error of errors) byRow.set(error.rowNumber, [...(byRow.get(error.rowNumber) ?? []), error.message]);
    this.review.set(this.rows.map(({ rowNumber, username, orgCodes, roleCodes }) =>
      ({ rowNumber, username, orgCodes, roleCodes, errors: byRow.get(rowNumber) ?? [] }))
      .sort((a, b) => Number(!!b.errors.length) - Number(!!a.errors.length)));
  }

  private async submit() {
    if (!this.references || !this.review().length || this.invalid() || this.checking() || !this.canImport(this.rows)) return;
    const result = await this.mutation.run(importUsers, { request: { rows: this.rows, references: this.references } },
      data => data.importUsers?.createdCount === this.rows.length || !!data.importUsers?.errors.length);
    if (!result) return;
    if (result.importUsers.errors.length) {
      this.showResults(result.importUsers.errors);
      return;
    }
    this.messages.success(this.labels.importSuccess.replace("{count}", String(result.importUsers.createdCount)));
    this.success();
  }
}
