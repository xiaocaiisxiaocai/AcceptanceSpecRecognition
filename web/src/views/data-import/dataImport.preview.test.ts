import { describe, expect, it, vi } from "vitest";
import {
  DATA_IMPORT_PREVIEW_WINDOW_ROWS,
  loadBoundedFullTablePreview
} from "./dataImport.preview";
import type { TableData } from "@/api/document";

const createWindow = (
  rowOffset: number,
  rowCount: number,
  totalRows: number
): TableData => ({
  tableIndex: 0,
  headers: ["项目", "规格"],
  rows: Array.from({ length: rowCount }, (_, index) => [
    `row-${rowOffset + index}`
  ]),
  structuredRows: Array.from({ length: rowCount }, () => []),
  totalRows,
  columnCount: 2,
  rowOffset,
  columnOffset: 0,
  totalColumns: 2
});

describe("data import bounded full preview", () => {
  it("使用正数有界窗口分页加载并合并全部行", async () => {
    const loadWindow = vi.fn(
      async ({
        rowOffset,
        previewRows
      }: {
        rowOffset: number;
        previewRows: number;
      }) =>
        createWindow(rowOffset, Math.min(previewRows, 1200 - rowOffset), 1200)
    );

    const result = await loadBoundedFullTablePreview({ loadWindow });

    expect(loadWindow.mock.calls.map(([request]) => request)).toEqual([
      { rowOffset: 0, previewRows: DATA_IMPORT_PREVIEW_WINDOW_ROWS },
      { rowOffset: 500, previewRows: DATA_IMPORT_PREVIEW_WINDOW_ROWS },
      { rowOffset: 1000, previewRows: DATA_IMPORT_PREVIEW_WINDOW_ROWS }
    ]);
    expect(result.rows).toHaveLength(1200);
    expect(result.rows[1199]).toEqual(["row-1199"]);
    expect(result.structuredRows).toHaveLength(1200);
  });

  it("列数超过单窗口上限时继续按列窗口追加并横向拼接", async () => {
    const totalColumns = 230;
    const loadWindow = vi.fn(
      async ({
        rowOffset,
        previewRows,
        columnOffset = 0,
        previewColumns = 100
      }: {
        rowOffset: number;
        previewRows: number;
        columnOffset?: number;
        previewColumns?: number;
      }): Promise<TableData> => {
        const count = Math.min(previewColumns, totalColumns - columnOffset);
        const cols = Array.from({ length: count }, (_, i) => columnOffset + i);
        return {
          tableIndex: 0,
          headers: cols.map(c => `h${c}`),
          rows: Array.from(
            { length: Math.min(previewRows, 3 - rowOffset) },
            () => cols.map(c => `c${c}`)
          ),
          totalRows: 3,
          columnCount: count,
          rowOffset,
          columnOffset,
          totalColumns
        };
      }
    );

    const result = await loadBoundedFullTablePreview({ loadWindow });

    expect(result.headers).toHaveLength(totalColumns);
    expect(result.headers[229]).toBe("h229");
    expect(result.rows).toHaveLength(3);
    expect(result.rows[0]).toHaveLength(totalColumns);
    expect(result.rows[2][150]).toBe("c150");
    expect(result.columnCount).toBe(totalColumns);
    expect(loadWindow).toHaveBeenCalledTimes(3);
  });

  it("空区域只请求一个合法窗口", async () => {
    const loadWindow = vi.fn(async () => createWindow(0, 0, 0));

    const result = await loadBoundedFullTablePreview({ loadWindow });

    expect(loadWindow).toHaveBeenCalledOnce();
    expect(loadWindow).toHaveBeenCalledWith({
      rowOffset: 0,
      previewRows: DATA_IMPORT_PREVIEW_WINDOW_ROWS
    });
    expect(result.rows).toEqual([]);
  });

  it("服务端未返回剩余窗口数据时明确失败而不是无限重试", async () => {
    await expect(
      loadBoundedFullTablePreview({
        loadWindow: async () => createWindow(0, 0, 10)
      })
    ).rejects.toThrow("完整预览分页未返回剩余数据");
  });
});
