import type { Signal } from "@angular/core";
import type { GeexModule, GeexMutation, GeexMutationContext } from "@geexcode/geex-angular";
import type { DocumentNode } from "graphql";

export interface MessagingMessage {
  id: string;
  title?: string | null;
  messageType?: string | null;
  severity?: string | null;
  createdOn?: unknown;
  [key: string]: unknown;
}

export interface MessageReceipt {
  id: string;
  generation: string;
}

export interface ReceivedMessage extends MessagingMessage {
  revision: string;
  receipt: MessageReceipt;
}

export function deliveryKey(message: ReceivedMessage): string {
  return JSON.stringify([message.receipt.id, message.receipt.generation]);
}

export interface ManagedMessage extends MessagingMessage {
  revision: string;
}

export interface MessagingNotify {
  __typename?: string;
  createdOn?: unknown;
  dataChangeType?: string;
  eventId?: string;
  message?: MessagingMessage | null;
  [key: string]: unknown;
}

export interface CreateMessageInput {
  text: string;
  severity?: string | null;
  meta?: unknown;
}

export interface SendMessageInput {
  revision: string;
  messageId: string;
  toUserIds: string[];
}

export interface EditMessageInput {
  revision: string;
  id: string;
  text?: string;
  severity?: string;
  messageType?: string;
}

export interface MessagingModule extends GeexModule<{
  readonly unreadMessages: Signal<ReceivedMessage[]>;
  readonly unreadRefreshFailed: Signal<boolean>;
  onPublicNotify(notify: MessagingNotify): void;
  onPrivateNotify(notify: MessagingNotify): void;
  watchPrivateNotifications(listener: (notify: MessagingNotify) => void): { unsubscribe(): void };
  loadUnreadMessages(): Promise<ReceivedMessage[]>;
  loadMessages(options?: { skip?: number; take?: number; id?: string; toUserId?: string }): Promise<{
    items: ManagedMessage[];
    totalCount: number;
  }>;
  acknowledge(mutation: GeexMutation, receipts: MessageReceipt[], userId: string, clear: () => void): Promise<boolean>;
  markMessagesRead(receipts: MessageReceipt[] | string[], userId: string): Promise<boolean>;
  createMessage(input: CreateMessageInput, context?: GeexMutationContext): Promise<MessagingMessage | null>;
  sendMessage(input: SendMessageInput): Promise<boolean>;
  editMessage(input: EditMessageInput): Promise<boolean>;
  deleteMessage(messageId: string, revision: string): Promise<boolean>;
  deleteMessageDistributions(messageId: string, revision: string, userIds: string[]): Promise<boolean>;
  readonly documents: {
    onDataChange: DocumentNode;
    onPublicNotify: DocumentNode;
    onPrivateNotify: DocumentNode;
    unreadMessages: DocumentNode;
    messages: DocumentNode;
    markMessagesRead: DocumentNode;
    createMessage: DocumentNode;
    sendMessage: DocumentNode;
    deleteMessage: DocumentNode;
    editMessage: DocumentNode;
    deleteMessageDistributions: DocumentNode;
  };
}> {}

declare module "@geexcode/geex-angular" {
  interface GeexModuleMap {
    messaging: MessagingModule;
  }
}
