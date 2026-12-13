import test from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { resolve } from "node:path";

const read = (name: string) =>
  readFileSync(resolve(process.cwd(), `web/src/api/${name}`), "utf8");

/** 取出 `export const <name> = ...` 到下一个 `export const` 之间的源码。 */
const block = (source: string, name: string) => {
  const start = source.indexOf(`export const ${name} =`);
  assert.ok(start >= 0, `未找到 ${name}`);
  const next = source.indexOf("\nexport const ", start + 1);
  return source.slice(start, next < 0 ? undefined : next);
};

const cases: Array<[string, string[]]> = [
  [
    "matching.ts",
    [
      "uploadBatchReplySource",
      "uploadBatchReplyTargets",
      "getBatchReplyTables",
      "getBatchReplyTargetTables",
      "getBatchReplyTablePreview",
      "getBatchReplyTargetTablePreview",
      "downloadBatchReplyResult",
      "downloadFillResult"
    ]
  ],
  [
    "file-compare.ts",
    ["uploadCompareFiles", "previewCompare", "downloadCompare"]
  ],
  ["execution-history.ts", ["downloadSmartFillArchive"]]
];

for (const [file, names] of cases) {
  for (const name of names) {
    test(`${file} 的 ${name} 必须显式设置超时，不能沿用全局 10 秒默认值`, () => {
      assert.match(block(read(file), name), /timeout:/);
    });
  }
}
