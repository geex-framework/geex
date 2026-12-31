import { readFileSync } from "node:fs";

const reports = process.argv.slice(2);
if (!reports.length) throw new Error("Pass the Coverlet coverage.json files for one build and test scope.");

function record(points, location, hits) {
  if (!Number.isInteger(hits) || hits < 0) throw new Error("Invalid hits for " + location);
  points.set(location, hits > 0 || points.get(location) === true);
}

function locations(documents) {
  const lines = new Map();
  const branches = new Map();
  for (const [path, classes] of Object.entries(documents)) {
    const file = path.replaceAll("\\", "/").split("/framework_modules/").at(-1);
    for (const [type, methods] of Object.entries(classes)) {
      for (const [method, body] of Object.entries(methods)) {
        for (const [line, hits] of Object.entries(body.Lines)) record(lines, file + ":" + line, hits);
        // Several decisions can share a line, including short-circuit paths in the same method.
        for (const b of body.Branches) {
          const key = [file, type, method, b.Line, b.Offset, b.EndOffset, b.Path, b.Ordinal];
          if (key.includes(undefined)) throw new Error("Incomplete branch in " + file);
          record(branches, JSON.stringify(key), b.Hits);
        }
      }
    }
  }
  return { lines, branches };
}

function union(target, current, assembly) {
  if (assembly && (target.size !== current.size || [...current.keys()].some(key => !target.has(key)))) {
    throw new Error("Coverage locations changed between reports for " + assembly);
  }
  for (const [key, hit] of current) target.set(key, hit || target.get(key) === true);
}

function counts(points) {
  let covered = 0;
  for (const hit of points.values()) if (hit) covered++;
  return { covered, total: points.size, percent: points.size ? Number((100 * covered / points.size).toFixed(2)) : null };
}

const modules = new Map();
for (const report of reports) {
  const data = JSON.parse(readFileSync(report, "utf8").replace(/^\uFEFF/, ""));
  if (!Object.keys(data).length) throw new Error("No coverage in " + report);
  for (const [assembly, documents] of Object.entries(data)) {
    const current = locations(documents);
    if (!current.lines.size) throw new Error("No source lines in " + assembly + " from " + report);
    const previous = modules.get(assembly);
    if (previous) {
      union(previous.lines, current.lines, assembly);
      union(previous.branches, current.branches, assembly);
    } else {
      modules.set(assembly, current);
    }
  }
}

const lines = new Map();
const branches = new Map();
const assemblies = {};
for (const [assembly, points] of [...modules].sort(([a], [b]) => a.localeCompare(b))) {
  union(lines, points.lines);
  union(branches, points.branches);
  assemblies[assembly] = { lines: counts(points.lines), branches: counts(points.branches) };
}
console.log(JSON.stringify({ lines: counts(lines), branches: counts(branches), assemblies }, null, 2));
