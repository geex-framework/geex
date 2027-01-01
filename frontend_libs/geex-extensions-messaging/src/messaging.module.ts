import { DestroyRef, Injector, signal } from "@angular/core";
import { Apollo } from "apollo-angular";
import { OAuthService } from "angular-oauth2-oidc";
import { firstValueFrom, Subject, Subscription } from "rxjs";
import { map } from "rxjs/operators";
import { GeexDataChanges, type GeexModule, type GeexMutationContext, GeexStartupService, requireListPage } from "@geexcode/geex-angular";
import {
  GQL_CREATE_MESSAGE,
  GQL_DELETE_MESSAGE,
  GQL_DELETE_MESSAGE_DISTRIBUTIONS,
  GQL_EDIT_MESSAGE,
  GQL_MARK_MESSAGES_READ,
  GQL_MESSAGES,
  GQL_ON_DATA_CHANGE,
  GQL_ON_PRIVATE_NOTIFY,
  GQL_ON_PUBLIC_NOTIFY,
  GQL_SEND_MESSAGE,
  GQL_UNREAD_MESSAGES,
} from "./graphql";
import type {
  CreateMessageInput,
  EditMessageInput,
  MessageReceipt,
  ReceivedMessage,
  MessagingModule,
  MessagingNotify,
  SendMessageInput,
} from "./messaging.types";

export function createMessagingModule(
  injector: Injector,
  deps?: () => (Pick<GeexModule, "init"> & { refreshOrgs?: () => Promise<unknown> }) | undefined,
): MessagingModule {
  const privateNotifications = new Subject<MessagingNotify>();
  const unreadSignal = signal<ReceivedMessage[]>([]);
  const refreshFailed = signal(false);
  const changes = injector.get(GeexDataChanges);
  const rejected = new Set<string>();
  const key = (receipt: MessageReceipt) => JSON.stringify([receipt.id, receipt.generation]);
  let recovering = false;
  let inboxRevision = 0;
  let listeners = new Subscription();
  let generation = 0;
  let refresh: Promise<ReceivedMessage[]> | undefined;
  let refreshAgain = false;
  let _initPromise: Promise<void> | null = null;
  const stop = () => {
    generation++;
    changes.reset();
    rejected.clear();
    recovering = false;
    listeners.unsubscribe();
    listeners = new Subscription();
    unreadSignal.set([]);
    refreshFailed.set(false);
    refreshAgain = false;
    _initPromise = null;
    refresh = undefined;
  };

  const documents = {
    onDataChange: GQL_ON_DATA_CHANGE,
    onPublicNotify: GQL_ON_PUBLIC_NOTIFY,
    onPrivateNotify: GQL_ON_PRIVATE_NOTIFY,
    unreadMessages: GQL_UNREAD_MESSAGES,
    messages: GQL_MESSAGES,
    markMessagesRead: GQL_MARK_MESSAGES_READ,
    createMessage: GQL_CREATE_MESSAGE,
    sendMessage: GQL_SEND_MESSAGE,
    deleteMessage: GQL_DELETE_MESSAGE,
    editMessage: GQL_EDIT_MESSAGE,
    deleteMessageDistributions: GQL_DELETE_MESSAGE_DISTRIBUTIONS,
  };

  const refreshInbox = () => module.loadUnreadMessages().catch(err => console.error("Unread message refresh failed", err));
  const module: MessagingModule = {
    documents,
    unreadMessages: unreadSignal.asReadonly(),
    unreadRefreshFailed: refreshFailed.asReadonly(),
    onPublicNotify(notify: MessagingNotify) {
      if (notify.__typename === "DataChangeClientNotify" && notify.dataChangeType === "Org") {
        void deps?.()?.refreshOrgs?.().catch(error => console.error("Organization refresh failed", error));
      }
    },
    watchPrivateNotifications: listener => privateNotifications.subscribe(listener),
    onPrivateNotify(notify: MessagingNotify) {
      privateNotifications.next(notify);
      if (notify?.__typename === "DataChangeClientNotify" && notify.dataChangeType === "MessageDistribution" && notify.eventId) {
        changes.notify(notify.dataChangeType, notify.eventId);
      }
      if (notify?.__typename === "SubscriptionReadyClientNotify" || notify?.__typename === "NewMessageClientNotify") {
        void refreshInbox();
      }
    },
    async loadUnreadMessages() {
      inboxRevision++;
      if (refresh) { refreshAgain = true; return refresh; }
      const currentGeneration = generation;
      refresh = (async () => {
        do {
          refreshAgain = false;
          const rows = new Map<string, ReceivedMessage>();
          let skip = 0;
          while (true) {
            const res = await firstValueFrom(
              injector.get(Apollo).query({ query: GQL_UNREAD_MESSAGES, variables: { skip, take: 50 }, fetchPolicy: "no-cache", errorPolicy: "none" }),
            );
            if (generation !== currentGeneration) return [];
            // Notifications and acknowledgements can shift every later offset.
            if (refreshAgain) break;
            const page = requireListPage(res.data?.unreadMessages);
            for (const row of page.items) {
              if (!row.receipt?.id || typeof row.receipt.generation !== "string") throw new Error("Missing delivery receipt.");
              rows.set(row.id, row);
            }
            skip += page.items.length;
            if (skip >= page.totalCount || !page.items.length) {
              if (rows.size !== page.totalCount) throw new Error("Incomplete unread message list.");
              break;
            }
          }
          if (!refreshAgain) {
            const items = [...rows.values()];
            inboxRevision++;
            rejected.clear();
            unreadSignal.set(items);
            refreshFailed.set(false);
            return items;
          }
        } while (currentGeneration === generation);
        return [];
      })();
      try { return await refresh; }
      catch (error) {
        if (currentGeneration === generation) refreshFailed.set(true);
        throw error;
      } finally {
        if (currentGeneration === generation) refresh = undefined;
      }
    },
    async loadMessages(options = {}) {
      const res = await firstValueFrom(
        injector.get(Apollo).query({
          query: GQL_MESSAGES,
          variables: {
            skip: options.skip ?? 0, take: options.take ?? 20,
            ...(options.id != null && { filter: { id: { eq: options.id } } }),
            ...(options.toUserId != null && { toUserId: options.toUserId }),
          },
          fetchPolicy: "no-cache",
          errorPolicy: "none",
        }),
      );
      if (res.error) throw res.error;
      return requireListPage(res.data?.messages);
    },
    async acknowledge(mutation, receipts, userId, clear) {
      if (recovering || mutation.pending() || !receipts.length) return false;
      const session = generation;
      // A conflict invalidates this selection, not every still-current delivery in it.
      const batch = JSON.stringify([...new Set(receipts.map(key))].sort());
      if (!rejected.has(batch)) {
        const saved = await mutation.run(() => module.markMessagesRead(receipts, userId), ok => ok === true);
        if (session !== generation) return false;
        if (saved) { clear(); return true; }
        if (!mutation.conflicted) return false;
        rejected.add(batch);
      }
      if (recovering) return false;
      recovering = true;
      try {
        if (await mutation.confirmRefresh() && session === generation) {
          await module.loadUnreadMessages();
          if (session === generation) clear();
        }
      } catch {
        // The inbox retains the old selection and exposes the failed read for retry.
      } finally {
        if (session === generation) recovering = false;
      }
      return false;
    },
    async markMessagesRead(receipts: MessageReceipt[] | string[], userId: string) {
      const sentAt = inboxRevision;
      const currentGeneration = generation;
      // pims 兼容：字符串消息 Id 走 messageIds（后端兼容壳），回执对象走 V11 receipts。
      const request = typeof receipts[0] === "string"
        ? { messageIds: receipts, userId }
        : { receipts: (receipts as MessageReceipt[]).map(({ id, generation }) => ({ id, generation })), userId };
      const res = await firstValueFrom(
        injector.get(Apollo).mutate({
          mutation: GQL_MARK_MESSAGES_READ,
          errorPolicy: "none",
          variables: { request },
        }),
      );
      if (currentGeneration !== generation) return false;
      if (res.data?.markMessagesRead !== true) return false;
      // A resend reuses the delivery. Only the server can order it against this receipt.
      if (sentAt !== inboxRevision) {
        await refreshInbox();
        return currentGeneration === generation;
      }
      if (refresh) refreshAgain = true;
      const read = new Map(receipts.map(row => [row.id, row.generation]));
      unreadSignal.update(list => list.filter(({ receipt }) => read.get(receipt.id) !== receipt.generation));
      return true;
    },
    async createMessage(input: CreateMessageInput, context?: GeexMutationContext) {
      const res = await firstValueFrom(
        injector.get(Apollo).mutate({
          mutation: GQL_CREATE_MESSAGE,
          context: context?.forCreate(),
          errorPolicy: "none",
          variables: { request: input },
        }),
      );
      return res.data?.createMessage?.id ? res.data.createMessage : null;
    },
    async sendMessage(input: SendMessageInput) {
      const res = await firstValueFrom(
        injector.get(Apollo).mutate({
          mutation: GQL_SEND_MESSAGE,
          errorPolicy: "none",
          variables: { request: input },
        }),
      );
      return res.data?.sendMessage === true;
    },
    async editMessage(input: EditMessageInput) {
      const res = await firstValueFrom(
        injector.get(Apollo).mutate({
          mutation: GQL_EDIT_MESSAGE,
          errorPolicy: "none",
          variables: { request: input },
        }),
      );
      return res.data?.editMessage === true;
    },
    async deleteMessage(messageId: string, revision: string) {
      const res = await firstValueFrom(
        injector.get(Apollo).mutate({
          mutation: GQL_DELETE_MESSAGE,
          errorPolicy: "none",
          variables: { request: { messageId, revision } },
        }),
      );
      return res.data?.deleteMessage === true;
    },
    async deleteMessageDistributions(messageId: string, revision: string, userIds: string[]) {
      const res = await firstValueFrom(
        injector.get(Apollo).mutate({
          mutation: GQL_DELETE_MESSAGE_DISTRIBUTIONS,
          errorPolicy: "none",
          variables: { request: { messageId, revision, userIds } },
        }),
      );
      return res.data?.deleteMessageDistributions === true;
    },
    init: (force = false) => {
      if (force) {
        stop();
      }
      if (!_initPromise) {
        const initGeneration = generation;
        const fail = (err: unknown) => {
          if (initGeneration === generation) stop();
          console.error(err);
        };
        _initPromise = (async () => {
          await deps?.()?.init();
          if (initGeneration !== generation || !injector.get(OAuthService).hasValidAccessToken()) return;
          const redirect = injector.get(GeexStartupService, null)?.pendingAutoLoginRedirect;
          if (redirect) {
            // Startup awaits this snapshot. Only the live channels can wait for its redirect decision.
            void redirect.then(leaving => {
              if (!leaving && initGeneration === generation && injector.get(OAuthService).hasValidAccessToken()) {
                subscribe(initGeneration);
              }
            }).catch(fail);
          } else {
            subscribe(initGeneration);
          }
          await refreshInbox();
        })().catch(fail);
      }
      return _initPromise;
    },
  };

  function subscribe(initGeneration: number) {
    listeners.add(changes.watch(injector.get(DestroyRef), {
      types: ["Message", "MessageDistribution"],
      active: () => generation === initGeneration,
      busy: () => recovering,
      check: async () => { await refreshInbox(); },
    }));
    const subClient = injector.get(Apollo).use("subscription");
    listeners.add(subClient.subscribe({ query: GQL_ON_DATA_CHANGE, fetchPolicy: "no-cache" }).subscribe({
      next: result => {
        if (generation !== initGeneration) return;
        const event = result.data?.onDataChange;
        if (event?.__typename === "SubscriptionReadyClientNotify") changes.notify();
        if (event?.__typename === "DataChangeClientNotify" && event.dataChangeType && event.eventId)
          changes.notify(event.dataChangeType, event.eventId);
      },
      error: err => console.error("onDataChange subscription error", err),
    }));
    listeners.add(subClient
      .subscribe({
        query: GQL_ON_PUBLIC_NOTIFY,
        fetchPolicy: "no-cache",
      })
      .pipe(map(res => res?.data?.onPublicNotify))
      .subscribe({
        next: notify => {
          if (notify) {
            module.onPublicNotify(notify);
          }
        },
        error: err => console.error("onPublicNotify subscription error", err),
      }));
    listeners.add(subClient
      .subscribe({
        query: GQL_ON_PRIVATE_NOTIFY,
        fetchPolicy: "no-cache",
      })
      .pipe(map(res => res?.data?.onPrivateNotify))
      .subscribe({
        next: notify => {
          if (notify) {
            module.onPrivateNotify(notify);
          }
        },
        error: err => console.error("onPrivateNotify subscription error", err),
      }));
  }

  const authEvents = injector.get(OAuthService).events.subscribe(event => {
    if (event.type === "logout" || event.type === "session_terminated" || event.type === "session_error") stop();
    if (event.type === "token_received") void module.init(true);
  });
  injector.get(DestroyRef).onDestroy(() => { stop(); authEvents.unsubscribe(); privateNotifications.complete(); });
  return module;
}
