using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AcceptanceSpecSystem.Data.Migrations
{
    /// <summary>
    /// 将 20260711010000_EnforceDatabaseCollation 之后新建的表与新增的文本列统一转换为 utf8mb4_unicode_ci。
    /// </summary>
    /// <remarks>
    /// 背景：Pomelo 为文本列生成 "CHARACTER SET utf8mb4" 却不带 COLLATE，MySQL 8 因此采用该字符集默认的
    /// utf8mb4_0900_ai_ci，而非库默认的 utf8mb4_unicode_ci，共 27 列、10 张表偏离（新表的表级默认排序规则同样偏离）。
    /// 本迁移同时把 MySQL 字符集/排序规则声明写入模型快照，后续新列会自动带 COLLATE。
    /// EF 依据快照生成的逐列 AlterColumn/AlterTable 会重写全部表，这里替换为只转换受影响表的受控 DDL，
    /// 与 EnforceDatabaseCollation 一样记录进度，维护窗口中断后可从未完成的表继续。
    /// </remarks>
    public partial class EnforceTextColumnCollation : Migration
    {
        private const string MigrationId = "20261212012351_EnforceTextColumnCollation";

        /// <summary>
        /// 含 utf8mb4_0900_ai_ci 文本列或表级默认排序规则偏离的表。
        /// </summary>
        internal static readonly string[] AffectedTables =
        [
            "AcceptanceSpecCleanupDeletionRecords",
            "AcceptanceSpecCleanupScanItems",
            "AcceptanceSpecCleanupScans",
            "AcceptanceSpecContentVersions",
            "AcceptanceSpecReferenceEvents",
            "AcceptanceSpecs",
            "DocumentImportExecutions",
            "DocumentTemplateRegions",
            "ExecutionHistoryRecords",
            "WordFiles"
        ];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                CREATE TABLE IF NOT EXISTS `__ControlledMigrationProgress` (
                    `MigrationId` varchar(150) NOT NULL,
                    `ObjectName` varchar(150) NOT NULL,
                    `CompletedAt` datetime(6) NOT NULL,
                    PRIMARY KEY (`MigrationId`, `ObjectName`)
                ) CHARACTER SET=utf8mb4 COLLATE=utf8mb4_unicode_ci;
                """);

            // 受影响表之间存在字符串外键（如 CleanupScanItems.ScanId → CleanupScans.Id）。外键检查开启时，
            // MySQL 禁止对含外键字符串列的表做字符集/排序规则转换，逐表转换的中间态两端也会不兼容；
            // 按 MySQL 文档在本会话内临时关闭外键检查，外键两端全部转换完成后再恢复。
            // 中途失败时连接归还连接池会重置会话变量；续跑会再次关闭检查并补齐未完成的表。
            migrationBuilder.Sql(
                """
                SET @controlled_previous_foreign_key_checks = @@SESSION.foreign_key_checks;
                SET SESSION foreign_key_checks = 0;
                """);

            foreach (var table in AffectedTables)
            {
                migrationBuilder.Sql(
                    $"""
                    SET @controlled_ddl = IF(
                        EXISTS(
                            SELECT 1 FROM `__ControlledMigrationProgress`
                            WHERE `MigrationId` = '{MigrationId}'
                              AND `ObjectName` = '{table}'
                        ),
                        'SELECT 1',
                        'ALTER TABLE `{table}` CONVERT TO CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci'
                    );
                    PREPARE controlled_stmt FROM @controlled_ddl;
                    EXECUTE controlled_stmt;
                    DEALLOCATE PREPARE controlled_stmt;
                    INSERT IGNORE INTO `__ControlledMigrationProgress` (`MigrationId`, `ObjectName`, `CompletedAt`)
                    VALUES ('{MigrationId}', '{table}', UTC_TIMESTAMP(6));
                    """);
            }

            migrationBuilder.Sql(
                "SET SESSION foreign_key_checks = COALESCE(@controlled_previous_foreign_key_checks, 1);");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // 与 EnforceDatabaseCollation 一致：回滚代码版本时保留统一的 utf8mb4_unicode_ci，
            // 不回退到 utf8mb4_0900_ai_ci，避免重新引入跨列排序规则不一致（Illegal mix of collations）。
        }
    }
}
