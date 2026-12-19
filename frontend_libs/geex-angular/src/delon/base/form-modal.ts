import { escape } from "lodash-es";
import { NzModalState, type NzModalRef, type NzModalService } from "ng-zorro-antd/modal";
import type { GeexI18n } from "../tokens";

export const formOptions = {
  size: 520,
  exact: true,
  modalOptions: {
    nzClassName: "geex-form-modal",
    nzCentered: true,
    nzMaskClosable: false,
    nzClosable: true,
    nzBodyStyle: { padding: "16px" },
  },
};

/** Keep confirmed dialogs inert during the exit animation. Components may close their own dialog. */
export async function submitModalForm(dialog: NzModalRef, submit: () => Promise<boolean | void>): Promise<boolean> {
  const element = dialog.getElement();
  if (element.inert) return false;
  element.inert = true;
  let confirmed = false;
  try {
    confirmed = (await submit()) === true;
    return confirmed;
  } finally {
    if (!confirmed && dialog.getState() === NzModalState.OPEN) element.inert = false;
  }
}

export function confirmDiscard(modal: NzModalService, labels: GeexI18n["Geex"]["editDraft"], page: string, title?: string) {
  return new Promise<boolean>(resolve => {
    modal.confirm({
      nzTitle: escape(title ?? labels.unsavedTitle.replaceAll("{page}", () => page)),
      nzContent: labels.discardWarning,
      nzCancelText: labels.keepEditing,
      nzOkText: labels.discardChanges,
      nzOkDanger: true,
      nzCentered: true,
      nzAutofocus: "cancel",
      nzOnOk: () => resolve(true),
      nzOnCancel: () => resolve(false),
    });
  });
}
