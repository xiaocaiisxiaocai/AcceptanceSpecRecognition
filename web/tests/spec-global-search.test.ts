import test from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { resolve } from "node:path";

const specTableSource = readFileSync(
  resolve(
    process.cwd(),
    "web/src/views/base-data/specs/components/SpecTable.vue"
  ),
  "utf8"
);
const referenceHistoryDrawerSource = readFileSync(
  resolve(
    process.cwd(),
    "web/src/views/base-data/specs/components/SpecReferenceHistoryDrawer.vue"
  ),
  "utf8"
);
const specApiSource = readFileSync(
  resolve(process.cwd(), "web/src/api/spec.ts"),
  "utf8"
);

test("验收规格应以公司总体替代全局搜索开关并保留关键词搜索", () => {
  // 全局搜索复选框与重复排查已在 b945386 中移除：未选分组时即为公司总体范围
  assert.doesNotMatch(specTableSource, /globalSearch/);
  assert.doesNotMatch(specTableSource, /全局搜索/);
  assert.match(specTableSource, /公司总体/);
  assert.match(specTableSource, /项目\/规格\/验收标准\/备注/);
});

test("验收规格未选分组时请求不应携带分组条件", () => {
  assert.match(
    specTableSource,
    /if\s*\(\s*props\.customerId != null\s*\)\s*\{\s*params\.customerId = props\.customerId/
  );
  assert.match(specTableSource, /return params;/);
  assert.match(
    specTableSource,
    /params\.machineModelId = props\.machineModelId/
  );
  assert.match(specTableSource, /params\.processId = props\.processId/);
});

test("验收规格应通过面包屑展示来源范围并移除冗余来源列", () => {
  assert.match(specTableSource, /const scopeBreadcrumbItems = computed/);
  assert.match(specTableSource, /<el-breadcrumb/);
  assert.match(
    specTableSource,
    /v-for="\((item,\s*index)\) in scopeBreadcrumbItems"/
  );
  assert.doesNotMatch(specTableSource, /<el-table-column prop="id"/);
  assert.doesNotMatch(specTableSource, /prop="customerName"/);
  assert.doesNotMatch(specTableSource, /prop="machineModelName"/);
  assert.doesNotMatch(specTableSource, /prop="processName"/);
  assert.match(specTableSource, /prop="project"[\s\S]{0,100}width="140"/);
});

test("规格内容应在列表中保留换行并多行展示", () => {
  assert.match(
    specTableSource,
    /prop="specification"[\s\S]{0,300}class="specification-multiline"/
  );
  assert.match(
    specTableSource,
    /\.specification-multiline\s*\{[\s\S]*white-space:\s*pre-wrap/
  );
  assert.doesNotMatch(
    specTableSource,
    /prop="specification"[\s\S]{0,300}class="line-clamp-1"/
  );
});

test("验收规格列表只允许最新请求更新页面状态", () => {
  assert.match(specTableSource, /let latestLoadRequestId = 0/);
  assert.match(specTableSource, /const requestId = \+\+latestLoadRequestId/);
  assert.match(
    specTableSource,
    /if\s*\(\s*requestId !== latestLoadRequestId\s*\)\s*return/
  );
  assert.match(
    specTableSource,
    /if\s*\(\s*requestId === latestLoadRequestId\s*\)[\s\S]{0,120}loading\.value = false/
  );
});

test("验收规格分页应保留五百条并移除一千条", () => {
  assert.match(specTableSource, /:page-sizes="\[100, 200, 500\]"/);
  assert.doesNotMatch(specTableSource, /:page-sizes="[^"]*1000/);
});

test("验收规格列表应展示更新时间并对历史数据回退导入时间", () => {
  assert.match(
    specTableSource,
    /<el-table-column[^>]*label="更新时间"[^>]*width="180"/
  );
  assert.match(
    specTableSource,
    /formatApiUtcDateTime\(row\.updatedAt \?\? row\.importedAt\)/
  );
});

test("验收规格列表应直接展示所有版本的最近引用时间", () => {
  assert.match(
    specTableSource,
    /<el-table-column[^>]*label="最近引用时间"[^>]*width="180"/
  );
  assert.match(
    specTableSource,
    /row\.lastReferencedAtUtc\s*\?\s*formatApiUtcDateTime\(row\.lastReferencedAtUtc\)\s*:\s*"-"/
  );
  assert.match(specApiSource, /lastReferencedAtUtc\?: string \| null;/);
});

test("验收规格列表、详情和引用抽屉应明确展示当前内容版本", () => {
  assert.match(
    specTableSource,
    /<el-table-column[^>]*label="版本"[^>]*width="76"[\s\S]{0,300}V\{\{ row\.referenceVersion \}\}/
  );
  assert.match(
    specTableSource,
    /<el-descriptions-item label="当前版本">[\s\S]{0,200}V\{\{ detailData\.referenceVersion \}\}/
  );
  assert.match(
    referenceHistoryDrawerSource,
    /<el-descriptions-item label="当前内容版本">[\s\S]{0,200}V\{\{ history\.currentReferenceVersion \}\}/
  );
});

test("验收规格列表和详情应通过引用次数打开逐次时间明细", () => {
  assert.match(
    specTableSource,
    /<el-table-column label="引用次数"[\s\S]{0,500}row\.referenceCount > 0 \|\| row\.referenceVersion > 1[\s\S]{0,300}handleReferenceHistory\(row\)/
  );
  assert.match(
    specTableSource,
    /<el-descriptions-item label="引用次数">[\s\S]{0,400}handleReferenceHistory\(detailData\)/
  );
  assert.match(specTableSource, /<SpecReferenceHistoryDrawer/);
  assert.match(specApiSource, /\/reference-history/);
  assert.match(
    specTableSource,
    /row\.referenceCount <= 0 && row\.referenceVersion <= 1/
  );
});

test("引用时间抽屉应支持第一次第二次、版本筛选和未知历史提示", () => {
  assert.match(
    referenceHistoryDrawerSource,
    /第 \{\{ row\.referenceOrdinal \}\} 次/
  );
  assert.match(referenceHistoryDrawerSource, /最早在前/);
  assert.match(referenceHistoryDrawerSource, /最新在前/);
  assert.match(referenceHistoryDrawerSource, /当前版本/);
  assert.match(referenceHistoryDrawerSource, /全部版本/);
  assert.match(referenceHistoryDrawerSource, /具体时间不可追溯/);
  assert.match(
    referenceHistoryDrawerSource,
    /formatApiUtcDateTime\(row\.referencedAtUtc\)/
  );
  assert.match(referenceHistoryDrawerSource, /加载引用时间失败/);
  assert.match(
    referenceHistoryDrawerSource,
    /@current-change="handlePageChange"/
  );
});

test("验收规格批量删除应要求输入删除数量并防止选择变化后误删", () => {
  const handlerStart = specTableSource.indexOf(
    "const handleBatchDelete = async () =>"
  );
  const handlerEnd = specTableSource.indexOf(
    "const handleOpenSemanticSearch = () =>"
  );
  const handlerSource = specTableSource.slice(handlerStart, handlerEnd);

  assert.ok(handlerStart >= 0 && handlerEnd > handlerStart);
  assert.match(handlerSource, /永久删除/);
  assert.match(handlerSource, /ElMessageBox\.prompt/);
  assert.match(handlerSource, /value\.trim\(\) === String\(deleteCount\)/);
  assert.match(handlerSource, /currentIds/);
  assert.match(handlerSource, /选择内容已变化/);
  assert.ok(
    handlerSource.indexOf("ElMessageBox.prompt") <
      handlerSource.indexOf("batchDeleteSpecs(ids)")
  );
});
