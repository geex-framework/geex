import { inject } from "@angular/core";
import { type Navigation, NavigationCancel, NavigationEnd, NavigationError, NavigationSkipped, Router } from "@angular/router";
import { escape } from "lodash-es";
import { NzModalState, type NzModalRef, NzModalService } from "ng-zorro-antd/modal";
import { filter, firstValueFrom, take } from "rxjs";
import type { GeexI18n } from "../tokens";

export const formOptions = {
  size: 520,
  exact: true,
  modalOptions: {
    nzClassName: "geex-form-modal",
    nzCentered: true,
    // Preserve the field chosen by the user while the dialog is animating in.
    nzAutofocus: null,
    nzMaskClosable: false,
    nzCloseOnNavigation: false,
    nzClosable: true,
    nzBodyStyle: { padding: "16px" },
  },
};

interface FormLeavePolicy {
  saving(): boolean;
  dirty(): boolean;
  confirm(): Promise<boolean>;
}

const forms = new WeakMap<NzModalRef, { canLeave(): Promise<boolean>; locked(): boolean }>();
const decisions = new WeakMap<Navigation, Promise<boolean>>();

export function registerModalForm(dialog: NzModalRef, policy: FormLeavePolicy) {
  let confirmation: Promise<boolean> | undefined;
  const locked = () => dialog.getState() !== NzModalState.OPEN || dialog.getElement().inert || policy.saving();
  const canLeave = async () => {
    if (locked()) return false;
    if (!policy.dirty()) return true;
    confirmation ??= policy.confirm().finally(() => confirmation = undefined);
    return await confirmation && !locked();
  };
  forms.set(dialog, { canLeave, locked });
  dialog.afterClose.subscribe({ complete: () => forms.delete(dialog) });
  // Delon treats a truthy close result as a successful save.
  return async (): Promise<false | undefined> => await canLeave() ? undefined : false;
}

async function leaveForms(router: Router, navigation: Navigation, dialogs: NzModalRef[]): Promise<boolean> {
  for (const dialog of dialogs) {
    if (!await forms.get(dialog)?.canLeave() || router.currentNavigation() !== navigation) return false;
  }
  if (dialogs.some(dialog => forms.get(dialog)?.locked() !== false)) return false;
  // Other guards and resolvers may still cancel. Freeze accepted drafts until
  // this exact navigation commits so a subsequent edit cannot be discarded.
  for (const dialog of dialogs) dialog.getElement().inert = true;
  router.events.pipe(
    filter(event => (event instanceof NavigationEnd || event instanceof NavigationCancel ||
      event instanceof NavigationError || event instanceof NavigationSkipped) && event.id === navigation.id),
    take(1),
  ).subscribe(event => {
    for (const dialog of dialogs) {
      if (!forms.has(dialog)) continue;
      if (event instanceof NavigationEnd) dialog.close();
      else dialog.getElement().inert = false;
    }
  });
  return true;
}

export function canLeaveGeexForms(): boolean | Promise<boolean> {
  const router = inject(Router);
  const navigation = router.currentNavigation();
  if (!navigation) return true;
  // Angular restores the history position after a cancelled Back. With
  // same-URL reload enabled this restoration also runs the guards.
  if (navigation.trigger === "popstate" && navigation.finalUrl && router.serializeUrl(navigation.finalUrl) === router.url) return true;
  const decision = decisions.get(navigation);
  if (decision) return decision;
  const dialogs = inject(NzModalService).openModals.filter(dialog => forms.has(dialog)).reverse();
  if (!dialogs.length) return true;
  const pending = leaveForms(router, navigation, dialogs);
  decisions.set(navigation, pending);
  return pending;
}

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

export async function confirmDiscard(modal: NzModalService, labels: GeexI18n["Geex"]["editDraft"], page: string, title?: string): Promise<boolean> {
  const dialog = modal.confirm({
    nzClassName: "geex-discard-confirm",
    nzTitle: escape(title ?? labels.unsavedTitle.replaceAll("{page}", () => page)),
    nzContent: labels.discardWarning,
    nzCancelText: labels.keepEditing,
    nzOkText: labels.discardChanges,
    nzOkDanger: true,
    nzCentered: true,
    nzAutofocus: "cancel",
    nzOnOk: () => true,
  });
  // Wait for the prompt to return focus before removing the underlying form.
  return (await firstValueFrom(dialog.afterClose, { defaultValue: undefined })) === true;
}
