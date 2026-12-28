import { deepStrictEqual } from "node:assert";
import { readFileSync } from "node:fs";
import { buildSchema, executeSync, validate } from "graphql";
import type { ResultOf, VariablesOf } from "@graphql-typed-document-node/core";
import type { MockWechatProfile } from "@geexcode/geex-extensions-mocking";
import { terminalProfiles } from "@/terminal/graphql/operations.gql";
import messages from "@/terminal/i18n/en-US";

const schema = buildSchema(readFileSync(process.argv[2], "utf8"));
deepStrictEqual(validate(schema, terminalProfiles), []);
const variables: VariablesOf<typeof terminalProfiles> = { token: "terminal-test" };
const reader: Pick<MockWechatProfile, "nickname"> = { nickname: "Receiving desk" };
const response = executeSync({
  schema, document: terminalProfiles, variableValues: variables,
  rootValue: {
    mockWechatAuthorizeProfiles({ token }: { token: string }) {
      return token === "terminal-test" ? [reader] : [];
    },
  },
});
deepStrictEqual(response.errors, undefined);
const menu = response.data as ResultOf<typeof terminalProfiles>;
deepStrictEqual(messages.title, "Receiving desk");
deepStrictEqual(menu.profiles.map(profile => profile.name), [messages.title]);
console.log(JSON.stringify(response.data));
