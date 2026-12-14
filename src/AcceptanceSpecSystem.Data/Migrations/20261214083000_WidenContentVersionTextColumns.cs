using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AcceptanceSpecSystem.Data.Migrations
{
    /// <summary>
    /// 把 AcceptanceSpecContentVersions 的规格/验收/备注快照列从 varchar(4000/4000/2000) 放宽为 longtext，
    /// 与主表 AcceptanceSpecs 的无上限列一致，避免超长内容在写版本快照时失败。
    /// </summary>
    /// <remarks>
    /// 显式写 DDL 而不是依赖 EF 生成的 AlterColumn：保证字符集/排序规则与 EnforceTextColumnCollation 之后的
    /// utf8mb4 / utf8mb4_unicode_ci 保持一致，不会重新引入 utf8mb4_0900_ai_ci。这三列均不在任何索引中。
    /// </remarks>
    public partial class WidenContentVersionTextColumns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                ALTER TABLE `AcceptanceSpecContentVersions`
                    MODIFY COLUMN `Specification` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NOT NULL,
                    MODIFY COLUMN `Acceptance` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NULL,
                    MODIFY COLUMN `Remark` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // 放宽列不做回退：缩回 varchar 在存在超长数据时会截断或失败，且回滚代码版本并不需要收窄。
        }
    }
}
