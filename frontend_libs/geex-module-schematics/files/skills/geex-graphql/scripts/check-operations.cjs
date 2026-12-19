const { readFileSync } = require("node:fs");
const { createRequire } = require("node:module");
const { resolve } = require("node:path");

function check(args) {
  const split = args.indexOf("--");
  if (split < 1 || split === args.length - 1 || split !== args.lastIndexOf("--")) {
    throw new Error("node check-operations.cjs schema.graphql [扩展文件...] -- 操作文件 [片段文件...]");
  }

  const fromClient = createRequire(resolve("package.json"));
  const { Source, parse, concatAST, buildASTSchema, validate, Kind } = fromClient("graphql");
  const documents = files => concatAST(files.map(file =>
    parse(new Source(readFileSync(file, "utf8"), file))
  ));
  const schema = buildASTSchema(documents(args.slice(0, split)));
  const document = documents(args.slice(split + 1));
  const operations = document.definitions.filter(node => node.kind === Kind.OPERATION_DEFINITION);
  if (!operations.length) throw new Error("输入中缺少 GraphQL 操作.");

  const errors = validate(schema, document);
  if (errors.length) {
    for (const error of errors) console.error(error.toString());
    process.exitCode = 1;
    return;
  }
  console.log("通过 " + operations.length + " 个操作的静态校验. " +
    operations.map(node => node.name?.value ?? "(anonymous)").join(", "));
}

try {
  check(process.argv.slice(2));
} catch (error) {
  console.error(error.code === "MODULE_NOT_FOUND"
    ? "请在已安装 graphql 的目标客户端包目录运行. " + error.message
    : error.toString());
  process.exitCode = 1;
}
