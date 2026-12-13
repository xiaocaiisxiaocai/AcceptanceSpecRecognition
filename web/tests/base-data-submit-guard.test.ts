import test from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { resolve } from "node:path";

const readProjectFile = (relativePath: string) =>
  readFileSync(resolve(process.cwd(), relativePath), "utf8");

for (const view of ["customers", "processes", "machine-models"]) {
  test(`基础数据 ${view} 表单提交应防重入`, () => {
    const source = readProjectFile(`web/src/views/base-data/${view}/index.vue`);

    assert.match(source, /const submitting = ref\(false\)/);
    assert.match(source, /if \(submitting\.value\) return;/);
    assert.match(source, /finally \{\s*submitting\.value = false;/);
    assert.match(source, /:loading="submitting"/);
  });
}

test("规格分组存在性比较应对 null/undefined 归一化", () => {
  const source = readProjectFile("web/src/views/base-data/specs/index.vue");

  assert.match(
    source,
    /\(g\.machineModelId \?\? null\) === \(sg\.machineModelId \?\? null\)/
  );
  assert.match(
    source,
    /\(g\.processId \?\? null\) === \(sg\.processId \?\? null\)/
  );
});
