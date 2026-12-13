<script setup lang="ts">
import { computed, ref, watch } from "vue";
import { ElMessage } from "element-plus";
import {
  getTablePreview,
  type ColumnMapping,
  type TableData
} from "@/api/document";
import { getRequestErrorMessage } from "@/utils/error-message";
import {
  normalizePreviewHeaders,
  resolvePreviewColumnCount
} from "./table-preview-columns";

export type TablePreviewLoader = (
  tableIndex: number,
  options: {
    previewRows?: number;
    headerRowIndex?: number;
    headerRowCount?: number;
    dataStartRowIndex?: number;
    dataEndRowIndex?: number;
  }
) => Promise<TableData>;

const DEFAULT_PREVIEW_ROWS = 50;
const MAX_PREVIEW_CACHE_SIZE = 80;
const previewDataCache = new Map<string, TableData>();

const props = withDefaults(
  defineProps<{
    fileId?: number;
    tableIndex: number;
    previewRows?: number;
    headerRowIndex?: number;
    headerRowCount?: number;
    dataStartRowIndex?: number;
    dataEndRowIndex?: number;
    previewLoader?: TablePreviewLoader;
    /** 当前列映射（用于“映射预览”：把原表格映射成 项目/规格/验收/备注 四列） */
    mapping?: ColumnMapping;
    /** 是否让少量预览列自动铺满容器；默认保留宽表横向滚动。 */
    fitColumns?: boolean;
    /** 映射预览中各列的可选固定宽度；未指定的列继续自适应填充。 */
    mappedColumnWidths?: Array<number | undefined>;
    /** 显示源文件行号时，对应第一条数据的 1-based 行号。 */
    rowNumberStart?: number;
  }>(),
  {
    fitColumns: false
  }
);

const emit = defineEmits<{
  (e: "loaded", data: TableData): void;
}>();

const loading = ref(false);
const tableData = ref<TableData | null>(null);
let latestRequestId = 0;

const hasAnyMapping = computed(() => {
  const m = props.mapping;
  if (!m) return false;
  return (
    m.projectColumn !== undefined ||
    m.specificationColumn !== undefined ||
    m.acceptanceColumn !== undefined ||
    m.remarkColumn !== undefined
  );
});

const mappedHeaders = ["项目名称", "规格内容", "验收标准", "备注"];

const pick = (row: string[], col?: number) => {
  if (col === undefined || col === null) return "-";
  return row?.[col] ?? "-";
};

const displayHeaders = computed(() => {
  if (!tableData.value) return [];
  return hasAnyMapping.value
    ? mappedHeaders
    : normalizePreviewHeaders({
        headers: tableData.value.headers,
        rows: tableData.value.rows,
        columnCount: tableData.value.columnCount
      });
});

const displayRows = computed(() => {
  if (!tableData.value) return [];
  if (!hasAnyMapping.value) return tableData.value.rows;

  const m = props.mapping!;
  return tableData.value.rows.map(r => [
    pick(r, m.projectColumn),
    pick(r, m.specificationColumn),
    pick(r, m.acceptanceColumn),
    pick(r, m.remarkColumn)
  ]);
});

const displayColumnCount = computed(() => {
  if (!tableData.value) return 0;
  return hasAnyMapping.value
    ? mappedHeaders.length
    : resolvePreviewColumnCount({
        headers: tableData.value.headers,
        rows: tableData.value.rows,
        columnCount: tableData.value.columnCount
      });
});

const shouldShowHorizontalScrollHint = computed(
  () => displayColumnCount.value > 8
);
const previewColumnMinWidth = computed(() =>
  displayColumnCount.value >= 10 ? 140 : 120
);
const getPreviewColumnMinWidth = (colIndex: number) =>
  props.mappedColumnWidths?.[colIndex] ?? previewColumnMinWidth.value;

const buildPreviewCacheKey = (query: {
  previewRows: number;
  headerRowIndex: number;
  headerRowCount: number;
  dataStartRowIndex: number;
  dataEndRowIndex?: number;
}) => {
  if (props.previewLoader || !props.fileId) return "";
  return [
    props.fileId,
    props.tableIndex,
    query.previewRows,
    query.headerRowIndex,
    query.headerRowCount,
    query.dataStartRowIndex,
    query.dataEndRowIndex ?? ""
  ].join(":");
};

const setPreviewCache = (key: string, data: TableData) => {
  if (!key) return;
  if (previewDataCache.size >= MAX_PREVIEW_CACHE_SIZE) {
    const oldestKey = previewDataCache.keys().next().value;
    if (oldestKey) previewDataCache.delete(oldestKey);
  }
  previewDataCache.set(key, data);
};

// 加载表格预览
async function loadPreview(forceRefresh = false) {
  if (props.tableIndex === undefined) return;
  if (!props.previewLoader && !props.fileId) return;

  const requestId = ++latestRequestId;
  const query = {
    // 预览阶段默认只取有限行，避免切换工作表时整张表都重新解析一遍
    previewRows: props.previewRows ?? DEFAULT_PREVIEW_ROWS,
    headerRowIndex: props.headerRowIndex ?? 0,
    headerRowCount: props.headerRowCount ?? 1,
    dataStartRowIndex: props.dataStartRowIndex ?? 1,
    dataEndRowIndex: props.dataEndRowIndex
  };

  const cacheKey = buildPreviewCacheKey(query);
  if (!forceRefresh && cacheKey) {
    const cached = previewDataCache.get(cacheKey);
    if (cached) {
      tableData.value = cached;
      // 命中缓存时，之前仍在进行的请求回包后会因版本过期直接返回，必须在此复位 loading，否则一直转圈。
      loading.value = false;
      emit("loaded", cached);
      return;
    }
  }

  loading.value = true;
  try {
    const res: {
      code: number;
      data: TableData;
      message?: string;
    } = props.previewLoader
      ? {
          code: 0,
          data: await props.previewLoader(props.tableIndex, query)
        }
      : await getTablePreview(props.fileId!, props.tableIndex, query);
    // 只处理最新一次请求，避免旧请求回包覆盖新配置
    if (requestId !== latestRequestId) {
      return;
    }

    if (res.code === 0) {
      tableData.value = res.data;
      setPreviewCache(cacheKey, res.data);
      emit("loaded", res.data);
    } else {
      ElMessage.error(res.message || "加载预览失败");
    }
  } catch (error) {
    if (requestId !== latestRequestId) return;
    ElMessage.error(getRequestErrorMessage(error, "加载预览失败"));
  } finally {
    if (requestId !== latestRequestId) return;
    loading.value = false;
  }
}

// 监听参数变化
watch(
  () => [
    props.previewLoader,
    props.fileId,
    props.tableIndex,
    props.previewRows,
    props.headerRowIndex,
    props.headerRowCount,
    props.dataStartRowIndex,
    props.dataEndRowIndex
  ],
  () => {
    loadPreview();
  },
  { immediate: true }
);

// 暴露刷新方法
defineExpose({
  refresh: () => loadPreview(true)
});
</script>

<template>
  <div class="table-preview">
    <div v-if="loading" class="loading-container">
      <el-skeleton :rows="5" animated />
    </div>

    <div v-else-if="!tableData" class="empty-container">
      <el-empty description="暂无数据" />
    </div>

    <div v-else class="preview-content">
      <div class="preview-info">
        <span
          >共 {{ tableData.totalRows }} 行数据，{{
            displayColumnCount
          }}
          列</span
        >
        <span
          v-if="tableData.rows.length < tableData.totalRows"
          class="preview-tip"
        >
          (显示前 {{ tableData.rows.length }} 行)
        </span>
        <span
          v-if="shouldShowHorizontalScrollHint"
          class="preview-tip preview-tip--scroll"
        >
          可左右滚动查看全部列
        </span>
      </div>

      <div class="table-container">
        <el-table
          :data="displayRows"
          border
          stripe
          :fit="fitColumns"
          height="100%"
          size="small"
        >
          <el-table-column
            v-if="rowNumberStart !== undefined"
            label="行号"
            width="64"
            align="center"
            :resizable="false"
          >
            <template #default="{ $index }">
              {{ rowNumberStart + (tableData.rowOffset ?? 0) + $index }}
            </template>
          </el-table-column>
          <el-table-column
            v-for="(header, colIndex) in displayHeaders"
            :key="colIndex"
            :label="header || `列${colIndex + 1}`"
            :prop="String(colIndex)"
            :width="mappedColumnWidths?.[colIndex]"
            :min-width="getPreviewColumnMinWidth(colIndex)"
            :resizable="false"
            show-overflow-tooltip
          >
            <template #default="{ row }">
              <span class="cell-content">{{ row[colIndex] || "-" }}</span>
            </template>
          </el-table-column>
        </el-table>
      </div>
    </div>
  </div>
</template>

<style scoped>
.table-preview {
  display: flex;
  flex-direction: column;
  width: 100%;
  min-width: 0;
  height: min(620px, calc(100vh - 360px));
  min-height: 480px;
}

.loading-container,
.empty-container {
  padding: 40px 0;
}

.preview-content {
  display: flex;
  flex: 1;
  flex-direction: column;
  gap: 12px;
  min-width: 0;
  min-height: 0;
}

.preview-info {
  font-size: 14px;
  color: var(--app-text-secondary);
}

.preview-tip {
  margin-left: 8px;
  color: var(--app-text-disabled);
}

.preview-tip--scroll {
  color: var(--app-primary);
}

.table-container {
  flex: 1;
  width: 100%;
  min-width: 0;
  min-height: 360px;
  padding-bottom: 8px;
  overflow: auto hidden;
}

.table-preview :deep(.el-table td) {
  vertical-align: top;
}

.cell-content {
  display: block;
  max-width: 320px;
  line-height: 1.5;
  word-break: break-word;
  white-space: pre-wrap;
}
</style>
