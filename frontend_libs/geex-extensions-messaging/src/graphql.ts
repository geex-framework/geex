import type { TypedDocumentNode } from "apollo-angular";
import gql from "graphql-tag";
import type { CreateMessageInput, EditMessageInput, ManagedMessage, MessageReceipt, MessagingMessage, MessagingNotify, ReceivedMessage, SendMessageInput } from "./messaging.types";

type MessagePage<T> = { items: T[]; totalCount: number };
type PageVariables = { skip: number; take: number };

export const GQL_ON_DATA_CHANGE: TypedDocumentNode<{ onDataChange: MessagingNotify }, Record<string, never>> = gql`
  subscription onDataChange {
    onDataChange {
      __typename
      ... on DataChangeClientNotify { dataChangeType eventId }
    }
  }
`;

export const GQL_ON_PUBLIC_NOTIFY: TypedDocumentNode<{ onPublicNotify: MessagingNotify }, Record<string, never>> = gql`
  subscription onPublicNotify {
    onPublicNotify {
      createdOn
      __typename
      ... on DataChangeClientNotify {
        dataChangeType
      }
      ... on NewMessageClientNotify {
        message {
          id
          title
          messageType
          severity
          createdOn
          meta
        }
      }
    }
  }
`;

export const GQL_ON_PRIVATE_NOTIFY: TypedDocumentNode<{ onPrivateNotify: MessagingNotify }, Record<string, never>> = gql`
  subscription onPrivateNotify {
    onPrivateNotify {
      createdOn
      __typename
      ... on DataChangeClientNotify {
        dataChangeType
        eventId
      }
      ... on NewMessageClientNotify {
        message {
          id
          title
          messageType
          severity
          createdOn
          meta
        }
      }
    }
  }
`;

export const GQL_UNREAD_MESSAGES: TypedDocumentNode<{ unreadMessages: MessagePage<ReceivedMessage> }, PageVariables> = gql`
  query unreadMessages($skip: Int, $take: Int) {
    unreadMessages(skip: $skip, take: $take) {
      totalCount
      items {
        id
        revision
        receipt { id generation }
        title
        messageType
        severity
        createdOn
        meta
      }
    }
  }
`;

export const GQL_MESSAGES: TypedDocumentNode<{ messages: MessagePage<ManagedMessage> }, PageVariables & {
  filter?: { id: { eq: string } };
  toUserId?: string;
}> = gql`
  query messages($skip: Int, $take: Int, $filter: IMessageFilterInput, $toUserId: String) {
    messages(skip: $skip, take: $take, filter: $filter, toUserId: $toUserId) {
      totalCount
      items {
        id
        revision
        title
        messageType
        severity
        createdOn
        meta
      }
    }
  }
`;

export const GQL_MARK_MESSAGES_READ: TypedDocumentNode<{ markMessagesRead: boolean }, { request: { receipts: MessageReceipt[]; userId: string } }> = gql`
  mutation markMessagesRead($request: MarkMessagesReadRequest!) {
    markMessagesRead(request: $request)
  }
`;

export const GQL_CREATE_MESSAGE: TypedDocumentNode<{ createMessage: MessagingMessage }, { request: CreateMessageInput }> = gql`
  mutation createMessage($request: CreateMessageRequest!) {
    createMessage(request: $request) {
      id
      title
      messageType
      severity
      createdOn
    }
  }
`;

export const GQL_SEND_MESSAGE: TypedDocumentNode<{ sendMessage: boolean }, { request: SendMessageInput }> = gql`
  mutation sendMessage($request: SendNotificationMessageRequest!) {
    sendMessage(request: $request)
  }
`;

export const GQL_DELETE_MESSAGE: TypedDocumentNode<{ deleteMessage: boolean }, { request: { messageId: string; revision: string } }> = gql`
  mutation deleteMessage($request: DeleteMessageRequest!) {
    deleteMessage(request: $request)
  }
`;

export const GQL_EDIT_MESSAGE: TypedDocumentNode<{ editMessage: boolean }, { request: EditMessageInput }> = gql`
  mutation editMessage($request: EditMessageRequest!) {
    editMessage(request: $request)
  }
`;

export const GQL_DELETE_MESSAGE_DISTRIBUTIONS: TypedDocumentNode<{ deleteMessageDistributions: boolean }, { request: { messageId: string; revision: string; userIds: string[] } }> = gql`
  mutation deleteMessageDistributions($request: DeleteMessageDistributionsRequest!) {
    deleteMessageDistributions(request: $request)
  }
`;
