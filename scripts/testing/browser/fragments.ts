import gql from "graphql-tag";

export const PageInfo = gql`
  fragment PageInfo on CollectionSegmentInfo { hasPreviousPage hasNextPage }
`;

export const orgsCache = gql`
  query orgsCache { orgsCache { id code name parentOrgCode orgType ... on Org { tenantCode } } }
`;
