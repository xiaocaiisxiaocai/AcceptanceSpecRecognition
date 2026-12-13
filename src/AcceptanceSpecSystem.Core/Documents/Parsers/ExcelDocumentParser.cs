using AcceptanceSpecSystem.Core.Documents.Interfaces;
using AcceptanceSpecSystem.Core.Documents.Models;
using ClosedXML.Excel;

namespace AcceptanceSpecSystem.Core.Documents.Parsers;

/// <summary>
/// Excel 文档解析器（.xlsx）
/// - 以工作表作为“表格”（Table）概念
/// - 支持合并单元格展开（表头+数据区）
/// - 以已用区域（Used Range）作为读取边界
/// </summary>
public class ExcelDocumentParser : IDocumentParser
{
    public DocumentType DocumentType => DocumentType.Excel;

    public bool CanParse(string filePath)
    {
        var ext = Path.GetExtension(filePath).ToLowerInvariant();
        return ext == ".xlsx";
    }

    public Task<IReadOnlyList<TableInfo>> GetTablesAsync(
        Stream stream,
        CancellationToken cancellationToken = default)
    {
        return Task.Run<IReadOnlyList<TableInfo>>(() =>
        {
            using var workbook = new XLWorkbook(stream);
            cancellationToken.ThrowIfCancellationRequested();
            return GetSheetInfos(workbook, cancellationToken);
        }, cancellationToken);
    }

    public Task<IReadOnlyList<TableInfo>> GetTablesAsync(
        string filePath,
        CancellationToken cancellationToken = default)
    {
        return Task.Run<IReadOnlyList<TableInfo>>(() =>
        {
            using var workbook = new XLWorkbook(filePath);
            cancellationToken.ThrowIfCancellationRequested();
            return GetSheetInfos(workbook, cancellationToken);
        }, cancellationToken);
    }

    public async Task<TableData> ExtractTableDataAsync(
        Stream stream,
        int tableIndex,
        ColumnMapping? mapping = null,
        int? maxDataRowCount = null,
        CancellationToken cancellationToken = default)
    {
        return await Task.Run(() =>
        {
            using var workbook = new XLWorkbook(stream);
            cancellationToken.ThrowIfCancellationRequested();
            return ExtractSheetTableData(workbook, tableIndex, mapping, maxDataRowCount, cancellationToken);
        }, cancellationToken);
    }

    public async Task<TableData> ExtractTableDataAsync(
        string filePath,
        int tableIndex,
        ColumnMapping? mapping = null,
        int? maxDataRowCount = null,
        CancellationToken cancellationToken = default)
    {
        return await Task.Run(() =>
        {
            using var workbook = new XLWorkbook(filePath);
            cancellationToken.ThrowIfCancellationRequested();
            return ExtractSheetTableData(workbook, tableIndex, mapping, maxDataRowCount, cancellationToken);
        }, cancellationToken);
    }

    public Task<IReadOnlyList<TableData>> ExtractAllTablesDataAsync(
        Stream stream,
        CancellationToken cancellationToken = default)
    {
        return Task.Run<IReadOnlyList<TableData>>(() =>
        {
            using var workbook = new XLWorkbook(stream);
            cancellationToken.ThrowIfCancellationRequested();
            var infos = GetSheetInfos(workbook, cancellationToken);
            return ExtractAllSheetData(workbook, infos, cancellationToken);
        }, cancellationToken);
    }

    public Task<DocumentTableSnapshot> ExtractDocumentSnapshotAsync(
        Stream stream,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            using var workbook = new XLWorkbook(stream);
            cancellationToken.ThrowIfCancellationRequested();
            var infos = GetSheetInfos(workbook, cancellationToken);
            return new DocumentTableSnapshot
            {
                Tables = infos,
                TableData = ExtractAllSheetData(workbook, infos, cancellationToken)
            };
        }, cancellationToken);
    }

    private static IReadOnlyList<TableData> ExtractAllSheetData(
        XLWorkbook workbook,
        IReadOnlyList<TableInfo> infos,
        CancellationToken cancellationToken)
    {
        var list = new List<TableData>(infos.Count);
        foreach (var info in infos)
        {
            cancellationToken.ThrowIfCancellationRequested();
            list.Add(ExtractSheetTableData(
                workbook,
                info.Index,
                mapping: null,
                cancellationToken: cancellationToken));
        }

        return list;
    }

    private static List<TableInfo> GetSheetInfos(
        XLWorkbook workbook,
        CancellationToken cancellationToken)
    {
        var list = new List<TableInfo>();

        var index = 0;
        foreach (var sheet in workbook.Worksheets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var used = sheet.RangeUsed();
            var hasMerged = sheet.MergedRanges?.Count > 0;

            var startRow = used?.RangeAddress.FirstAddress.RowNumber ?? 1;
            var startCol = used?.RangeAddress.FirstAddress.ColumnNumber ?? 1;
            var rowCount = used?.RowCount() ?? 0;
            var colCount = used?.ColumnCount() ?? 0;

            // 默认以已用区域的第一行作为 headers（仅用于列表展示；真实导入按用户配置）
            IReadOnlyList<string>? headers = null;
            if (used != null && rowCount > 0 && colCount > 0)
            {
                var headerRow = startRow;
                var cols = new List<string>(colCount);
                for (var c = 0; c < colCount; c++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var absCol = startCol + c;
                    cols.Add(GetCellString(sheet, headerRow, absCol, mergedLookup: null));
                }
                headers = cols;
            }

            string? previewText = null;
            if (used != null && rowCount > 0 && colCount > 0)
            {
                var sample = GetCellString(sheet, startRow, startCol, mergedLookup: null);
                previewText = string.IsNullOrWhiteSpace(sample) ? null : sample;
            }

            list.Add(new TableInfo
            {
                Index = index,
                Name = sheet.Name,
                RowCount = rowCount,
                ColumnCount = colCount,
                IsNested = false,
                PreviewText = previewText,
                Headers = headers,
                HasMergedCells = hasMerged,
                UsedRangeStartRow = startRow,
                UsedRangeStartColumn = startCol
            });

            index++;
        }

        return list;
    }

    private static TableData ExtractSheetTableData(
        XLWorkbook workbook,
        int tableIndex,
        ColumnMapping? mapping,
        int? maxDataRowCount = null,
        CancellationToken cancellationToken = default)
    {
        var sheets = workbook.Worksheets.ToList();
        if (tableIndex < 0 || tableIndex >= sheets.Count)
            throw new ArgumentOutOfRangeException(nameof(tableIndex));

        var sheet = sheets[tableIndex];
        var used = sheet.RangeUsed();

        // 空工作表：返回空表
        if (used == null)
        {
            return new TableData
            {
                TableIndex = tableIndex,
                Headers = Array.Empty<string>(),
                Rows = new List<RowData>(),
                OriginalRowCount = 0
            };
        }

        var startRow = used.RangeAddress.FirstAddress.RowNumber;
        var startCol = used.RangeAddress.FirstAddress.ColumnNumber;
        var rowCount = used.RowCount();
        var colCount = used.ColumnCount();

        var headerRowIndex = mapping?.HeaderRowIndex ?? 0;
        var dataStartRowIndex = mapping?.DataStartRowIndex ?? 1;

        if (headerRowIndex < 0) headerRowIndex = 0;
        if (dataStartRowIndex < 0) dataStartRowIndex = 0;

        // 合并单元格展开：建立“子单元格 -> 左上角单元格”映射
        var mergedLookup = BuildMergedLookup(sheet, used, cancellationToken);

        // headers：支持多行表头（HeaderRowCount），按列将每一行非空片段用 " / " 拼接
        var headerAbsRow = startRow + headerRowIndex;
        var headerRowCount = mapping?.HeaderRowCount ?? 1;
        if (headerRowCount < 1) headerRowCount = 1;

        var headers = new string[colCount];
        for (var c = 0; c < colCount; c++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var absCol = startCol + c;
            var parts = new List<string>(headerRowCount);
            for (var k = 0; k < headerRowCount; k++)
            {
                var r = headerAbsRow + k;
                // 超出已用区域则停止
                if (r > startRow + rowCount - 1) break;
                var v = GetCellString(sheet, r, absCol, mergedLookup).Trim();
                if (!string.IsNullOrWhiteSpace(v))
                    parts.Add(v);
            }

            headers[c] = parts.Count == 0 ? string.Empty : string.Join(" / ", parts);
        }

        var rows = new List<RowData>();
        var dataAbsStartRow = startRow + dataStartRowIndex;
        var dataAbsEndRow = startRow + rowCount - 1;
        var totalDataRowCount = Math.Max(0, dataAbsEndRow - dataAbsStartRow + 1);
        if (maxDataRowCount.HasValue && maxDataRowCount.Value >= 0)
        {
            dataAbsEndRow = Math.Min(
                dataAbsEndRow,
                dataAbsStartRow + Math.Max(0, maxDataRowCount.Value) - 1);
        }

        var rowIndex = 0;
        for (var r = dataAbsStartRow; r <= dataAbsEndRow; r++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var row = new RowData { Index = rowIndex };
            for (var c = 0; c < colCount; c++)
            {
                var absCol = startCol + c;
                var val = GetCellString(sheet, r, absCol, mergedLookup);
                row.Cells.Add(new CellData
                {
                    ColumnIndex = c,
                    Value = val
                });
            }
            rows.Add(row);
            rowIndex++;
        }

        return new TableData
        {
            TableIndex = tableIndex,
            Headers = headers,
            Rows = rows,
            TotalDataRowCount = totalDataRowCount,
            OriginalRowCount = rowCount,
            MergedCells = BuildMergedCells(sheet, used, cancellationToken)
        };
    }

    private static List<MergedCellInfo> BuildMergedCells(
        IXLWorksheet sheet,
        IXLRange usedRange,
        CancellationToken cancellationToken)
    {
        var usedStart = usedRange.RangeAddress.FirstAddress;
        var usedEnd = usedRange.RangeAddress.LastAddress;
        var mergedCells = new List<MergedCellInfo>();

        foreach (var merged in sheet.MergedRanges)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!merged.Intersects(usedRange))
                continue;

            var first = merged.RangeAddress.FirstAddress;
            var last = merged.RangeAddress.LastAddress;
            mergedCells.Add(new MergedCellInfo
            {
                StartRow = Math.Max(first.RowNumber, usedStart.RowNumber) - usedStart.RowNumber,
                StartColumn = Math.Max(first.ColumnNumber, usedStart.ColumnNumber) - usedStart.ColumnNumber,
                EndRow = Math.Min(last.RowNumber, usedEnd.RowNumber) - usedStart.RowNumber,
                EndColumn = Math.Min(last.ColumnNumber, usedEnd.ColumnNumber) - usedStart.ColumnNumber
            });
        }

        return mergedCells;
    }

    private static Dictionary<(int Row, int Col), (int MasterRow, int MasterCol)> BuildMergedLookup(
        IXLWorksheet sheet,
        IXLRange usedRange,
        CancellationToken cancellationToken)
    {
        var dict = new Dictionary<(int Row, int Col), (int MasterRow, int MasterCol)>();

        // 仅考虑与已用区域相交的合并区域，避免大表性能问题
        foreach (var merged in sheet.MergedRanges)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!merged.Intersects(usedRange))
                continue;

            var master = merged.RangeAddress.FirstAddress;
            var masterRow = master.RowNumber;
            var masterCol = master.ColumnNumber;

            var r1 = merged.RangeAddress.FirstAddress.RowNumber;
            var c1 = merged.RangeAddress.FirstAddress.ColumnNumber;
            // 展开范围裁剪到已用区域：避免超大合并区域（如 A1:XFD1048576）展开数十亿单元格耗尽 CPU/内存
            var usedAddress = usedRange.RangeAddress;
            r1 = Math.Max(r1, usedAddress.FirstAddress.RowNumber);
            c1 = Math.Max(c1, usedAddress.FirstAddress.ColumnNumber);
            var r2 = Math.Min(merged.RangeAddress.LastAddress.RowNumber, usedAddress.LastAddress.RowNumber);
            var c2 = Math.Min(merged.RangeAddress.LastAddress.ColumnNumber, usedAddress.LastAddress.ColumnNumber);

            for (var r = r1; r <= r2; r++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                for (var c = c1; c <= c2; c++)
                {
                    dict[(r, c)] = (masterRow, masterCol);
                }
            }
        }

        return dict;
    }

    private static string GetCellString(IXLWorksheet sheet, int absRow, int absCol, Dictionary<(int Row, int Col), (int MasterRow, int MasterCol)>? mergedLookup)
    {
        if (mergedLookup != null && mergedLookup.TryGetValue((absRow, absCol), out var master))
        {
            absRow = master.MasterRow;
            absCol = master.MasterCol;
        }

        var cell = sheet.Cell(absRow, absCol);
        if (cell == null)
            return string.Empty;

        // 统一按文本读取：避免数值/日期精度争议；公式不做特别处理
        var text = cell.GetFormattedString();
        return text ?? string.Empty;
    }
}
