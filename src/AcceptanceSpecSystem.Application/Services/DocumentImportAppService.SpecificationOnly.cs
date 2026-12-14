using AcceptanceSpecSystem.Core.Documents.Models;

namespace AcceptanceSpecSystem.Application.Services;

public sealed partial class DocumentImportAppService
{
    private static void ValidateSpecificationOnlyProjectBackfill(
        bool isSpecificationOnly,
        int? projectColumn,
        int? specificationColumn,
        int projectColumnBase)
    {
        if (!specificationColumn.HasValue)
        {
            throw new ApplicationServiceException(400, "规格内容列为必填");
        }

        if (projectColumn.HasValue && projectColumn.Value < projectColumnBase)
        {
            throw new ApplicationServiceException(400, "项目列配置不合法");
        }

        if (!projectColumn.HasValue && !isSpecificationOnly)
        {
            throw new ApplicationServiceException(400, "缺少项目列；如确认该表为仅规格导入，请先启用仅规格确认后再导入");
        }
    }

    private static void ValidateSpecificationOnlyColumnHealth(
        TableData tableData,
        int? projectColumn,
        int specificationColumn,
        bool isSpecificationOnly)
    {
        if (!ShouldBackfillProjectFromSpecification(isSpecificationOnly, projectColumn))
        {
            return;
        }

        var hasSpecificationValue = tableData.Rows.Any(row =>
            !string.IsNullOrWhiteSpace(GetCellValue(row, specificationColumn)));
        if (!hasSpecificationValue)
        {
            throw new ApplicationServiceException(400, "仅规格导入要求规格列存在有效数据");
        }
    }

    private static string? ResolveImportProjectValue(
        RowData row,
        int? projectColumn,
        int specificationColumn,
        bool isSpecificationOnly)
    {
        if (projectColumn.HasValue)
        {
            return GetCellValue(row, projectColumn.Value);
        }

        return ShouldBackfillProjectFromSpecification(isSpecificationOnly, projectColumn)
            ? GetCellValue(row, specificationColumn)
            : null;
    }

    private static void MarkSpecificationOnlyBackfill(
        DocumentImportAppResult result,
        bool isSpecificationOnly,
        int? projectColumn)
    {
        if (ShouldBackfillProjectFromSpecification(isSpecificationOnly, projectColumn))
        {
            result.Result.ProjectBackfilledFromSpecification = true;
        }
    }

    /// <summary>
    /// 与 Excel 端一致：Word 映射列号不得超出表格实际列数，否则整列会被静默读成空值。
    /// </summary>
    private static void ValidateMappedColumnsWithinTable(
        TableData tableData,
        int? projectColumn,
        int? specificationColumn,
        int? acceptanceColumn,
        int? remarkColumn)
    {
        var columns = new (string Name, int? Index)[]
        {
            ("ProjectColumn", projectColumn),
            ("SpecificationColumn", specificationColumn),
            ("AcceptanceColumn", acceptanceColumn),
            ("RemarkColumn", remarkColumn)
        };

        foreach (var (name, index) in columns)
        {
            if (index.HasValue && (index.Value < 0 || index.Value >= tableData.ColumnCount))
            {
                throw new ApplicationServiceException(
                    400,
                    $"列号越界：{name}，表格共 {tableData.ColumnCount} 列");
            }
        }
    }

    private static bool ShouldBackfillProjectFromSpecification(
        bool isSpecificationOnly,
        int? projectColumn)
    {
        return isSpecificationOnly && !projectColumn.HasValue;
    }
}
