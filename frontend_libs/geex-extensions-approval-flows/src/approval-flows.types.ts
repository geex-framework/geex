import { I18N, type GeexModule } from "@geexcode/geex-angular";

export enum GeexApproveStatus {
  Default = "Default",
  Submitted = "Submitted",
  Approved = "Approved",
}

export type GeexApproveStatusOption = {
  readonly label: string;
  readonly value: GeexApproveStatus;
};

export const DEFAULT_GEEX_APPROVE_STATUS_OPTIONS: readonly GeexApproveStatusOption[] = [
  { get label() { return I18N.Geex.approvalStatus.Default; }, value: GeexApproveStatus.Default },
  { get label() { return I18N.Geex.approvalStatus.Approved; }, value: GeexApproveStatus.Approved },
  { get label() { return I18N.Geex.approvalStatus.Submitted; }, value: GeexApproveStatus.Submitted },
];

export interface ApprovalFlowsModule extends GeexModule<{
  statusOptions: readonly GeexApproveStatusOption[];
}> {}

declare module "@geexcode/geex-angular" {
  interface GeexModuleMap {
    approvalFlows: ApprovalFlowsModule;
  }
}
