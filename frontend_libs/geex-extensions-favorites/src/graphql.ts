import { gql, type TypedDocumentNode } from "apollo-angular";
import type { FavoriteListVariables, FavoritePage, FavoriteStatus, FavoriteTypeConfiguration } from "./favorites.types";

type FavoriteVariables = { request: Pick<FavoriteStatus, "entityType" | "entityId"> };

export const FAVORITE_TYPES: TypedDocumentNode<{ favoriteEntityTypes: FavoriteTypeConfiguration[] }, Record<string, never>> = gql`query favoriteEntityTypes {
  favoriteEntityTypes { entityType nameField detailRoute }
}`;
export const FAVORITE_STATUSES: TypedDocumentNode<{ favoriteStatuses: FavoriteStatus[] }, { entityType: string; entityIds: string[] }> = gql`query favoriteStatuses($entityType: FavoriteEntityType!, $entityIds: [String!]!) {
  favoriteStatuses(entityType: $entityType, entityIds: $entityIds) { entityType entityId isFavorite createdOn }
}`;
export const FAVORITES: TypedDocumentNode<{ favorites: FavoritePage }, FavoriteListVariables> = gql`query favorites($entityType: FavoriteEntityType!, $skip: Int!, $take: Int!, $filter: FavoriteItemFilterInput, $sort: [FavoriteItemSortInput!]) {
  favorites(entityType: $entityType, skip: $skip, take: $take, filter: $filter, sort: $sort) {
    items { id entityType entityId createdOn displayValue detailUrl }
    totalCount
  }
}`;
export const ADD_FAVORITE: TypedDocumentNode<{ addFavorite: FavoriteStatus }, FavoriteVariables> = gql`mutation addFavorite($request: FavoriteReferenceInput!) {
  addFavorite(request: $request) { entityType entityId isFavorite createdOn }
}`;
export const REMOVE_FAVORITE: TypedDocumentNode<{ removeFavorite: boolean }, FavoriteVariables> = gql`mutation removeFavorite($request: FavoriteReferenceInput!) {
  removeFavorite(request: $request)
}`;
