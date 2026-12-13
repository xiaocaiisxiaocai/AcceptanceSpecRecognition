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
