import type { TableData } from "@/api/document";

export const DATA_IMPORT_PREVIEW_WINDOW_ROWS = 500;
export const DATA_IMPORT_PREVIEW_WINDOW_COLUMNS = 100;

export type DataImportPreviewWindowRequest = {
  rowOffset: number;
  previewRows: number;
  /** 仅在表格列数超过单窗口上限、需要追加列窗口时出现；首个列窗口不带这两个字段。 */
  columnOffset?: number;
  previewColumns?: number;
};

/** 把同一行区间的多个列窗口按列顺序横向拼接成一个窗口。 */
const mergeColumnWindows = (windows: TableData[]): TableData => {
  const [first, ...rest] = windows;
  if (rest.length === 0) return first;
  const columnCount = windows.reduce(
    (sum, window) => sum + window.headers.length,
    0
  );
  return {
    ...first,
    headers: windows.flatMap(window => window.headers),
    rows: first.rows.map((row, rowIndex) =>
      windows.flatMap(window => window.rows[rowIndex] ?? [])
    ),
    ...(first.structuredRows
      ? {
          structuredRows: first.structuredRows.map((row, rowIndex) =>
            windows.flatMap(window => window.structuredRows?.[rowIndex] ?? [])
          )
        }
      : {}),
    columnCount
  };
};

/**
 * 使用服务端允许的有界窗口加载完整待导入行，并在前端按顺序合并。
 * 完整导入仍由后端执行；这里仅用于确认用户可见行及恢复剔除选择。
 */
export const loadBoundedFullTablePreview = async ({
  loadWindow,
  pageSize = DATA_IMPORT_PREVIEW_WINDOW_ROWS
}: {
  loadWindow: (request: DataImportPreviewWindowRequest) => Promise<TableData>;
  pageSize?: number;
}): Promise<TableData> => {
  if (!Number.isInteger(pageSize) || pageSize <= 0) {
    throw new Error("预览分页大小必须为正整数");
  }

  const windows: TableData[] = [];
  let rowOffset = 0;
  let totalRows: number | undefined;

  do {
    let window = await loadWindow({ rowOffset, previewRows: pageSize });
    // 服务端单个窗口最多返回 DATA_IMPORT_PREVIEW_WINDOW_COLUMNS 列；更宽的表继续按列窗口追加，
    // 保证映射到靠后列（>100）的内容也能完整预览，而不是被静默截断。
    const totalColumns = window.totalColumns ?? window.columnCount;
    if (window.rows.length > 0 && totalColumns > window.headers.length) {
      const columnWindows = [window];
      let columnOffset = window.headers.length;
      while (columnOffset < totalColumns) {
        const next = await loadWindow({
          rowOffset,
          previewRows: pageSize,
          columnOffset,
          previewColumns: Math.min(
            DATA_IMPORT_PREVIEW_WINDOW_COLUMNS,
            totalColumns - columnOffset
          )
        });
        if (next.headers.length === 0) {
          throw new Error("完整预览列分页未返回剩余列，请重试");
        }
        columnWindows.push(next);
        columnOffset += next.headers.length;
      }
      window = mergeColumnWindows(columnWindows);
    }
    const resolvedTotalRows = Math.max(0, window.totalRows);
    if (totalRows == null) totalRows = resolvedTotalRows;
    else totalRows = Math.min(totalRows, resolvedTotalRows);

    windows.push(window);
    if (window.rows.length === 0) {
      if (rowOffset < totalRows) {
        throw new Error("完整预览分页未返回剩余数据，请重试");
      }
      break;
    }
    rowOffset += window.rows.length;
  } while (rowOffset < (totalRows ?? 0));

  const first = windows[0];
  const structuredWindows = windows.flatMap(window =>
    window.structuredRows ? [window.structuredRows] : []
  );
  return {
    tableIndex: first?.tableIndex ?? 0,
    headers: first?.headers ?? [],
    rows: windows.flatMap(window => window.rows),
    ...(structuredWindows.length > 0
      ? { structuredRows: structuredWindows.flat() }
      : {}),
    totalRows: totalRows ?? 0,
    columnCount: first?.columnCount ?? 0,
    rowOffset: 0,
    columnOffset: first?.columnOffset ?? 0,
    totalColumns: first?.totalColumns ?? first?.columnCount ?? 0
  };
};
