using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Migrations;

/// <inheritdoc />
public partial class AccountingIntegrityHardening : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterColumn<string>(
            name: "ClosedBy",
            table: "AccountingPeriods",
            type: "nvarchar(120)",
            maxLength: 120,
            nullable: true,
            oldClrType: typeof(string),
            oldType: "nvarchar(max)",
            oldNullable: true);

        migrationBuilder.AddColumn<int>(
            name: "Status",
            table: "AccountingPeriods",
            type: "int",
            nullable: false,
            defaultValue: 1);

        migrationBuilder.AddColumn<DateTime>(
            name: "LockedOn",
            table: "AccountingPeriods",
            type: "datetime2",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "LockedBy",
            table: "AccountingPeriods",
            type: "nvarchar(120)",
            maxLength: 120,
            nullable: true);

        migrationBuilder.Sql("UPDATE [AccountingPeriods] SET [Status] = 2 WHERE [IsClosed] = 1 AND [Status] = 1;");

        migrationBuilder.AddColumn<byte[]>(
            name: "RowVersion",
            table: "FinanceAccounts",
            type: "rowversion",
            rowVersion: true,
            nullable: false,
            defaultValue: Array.Empty<byte>());

        migrationBuilder.AlterColumn<string>(
            name: "SourceDocumentId",
            table: "FinancialTransactions",
            type: "nvarchar(120)",
            maxLength: 120,
            nullable: true,
            oldClrType: typeof(string),
            oldType: "nvarchar(max)",
            oldNullable: true);

        migrationBuilder.AddColumn<string>(
            name: "PaymentId",
            table: "FinancialTransactions",
            type: "nvarchar(100)",
            maxLength: 100,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "IdempotencyKey",
            table: "FinancialTransactions",
            type: "nvarchar(200)",
            maxLength: 200,
            nullable: true);

        migrationBuilder.CreateTable(
            name: "FinanceNumberSequences",
            columns: table => new
            {
                TenantId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                SequenceType = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                PeriodKey = table.Column<int>(type: "int", nullable: false),
                LastValue = table.Column<long>(type: "bigint", nullable: false),
                UpdatedOn = table.Column<DateTime>(type: "datetime2", nullable: false),
                RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_FinanceNumberSequences", x => new { x.TenantId, x.SequenceType, x.PeriodKey });
            });

        migrationBuilder.CreateIndex(
            name: "IX_FinancialTransactions_TenantId_IdempotencyKey",
            table: "FinancialTransactions",
            columns: new[] { "TenantId", "IdempotencyKey" },
            unique: true,
            filter: "[IdempotencyKey] IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_FinancialTransactions_TenantId_SourceDocumentType_SourceDocumentId_PaymentId",
            table: "FinancialTransactions",
            columns: new[] { "TenantId", "SourceDocumentType", "SourceDocumentId", "PaymentId" },
            unique: true,
            filter: "[SourceDocumentId] IS NOT NULL AND [PaymentId] IS NOT NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_FinancialTransactions_TenantId_IdempotencyKey",
            table: "FinancialTransactions");

        migrationBuilder.DropIndex(
            name: "IX_FinancialTransactions_TenantId_SourceDocumentType_SourceDocumentId_PaymentId",
            table: "FinancialTransactions");

        migrationBuilder.DropTable(
            name: "FinanceNumberSequences");

        migrationBuilder.DropColumn(
            name: "IdempotencyKey",
            table: "FinancialTransactions");

        migrationBuilder.DropColumn(
            name: "PaymentId",
            table: "FinancialTransactions");

        migrationBuilder.AlterColumn<string>(
            name: "SourceDocumentId",
            table: "FinancialTransactions",
            type: "nvarchar(max)",
            nullable: true,
            oldClrType: typeof(string),
            oldType: "nvarchar(120)",
            oldMaxLength: 120,
            oldNullable: true);

        migrationBuilder.DropColumn(
            name: "RowVersion",
            table: "FinanceAccounts");

        migrationBuilder.DropColumn(
            name: "LockedBy",
            table: "AccountingPeriods");

        migrationBuilder.DropColumn(
            name: "LockedOn",
            table: "AccountingPeriods");

        migrationBuilder.DropColumn(
            name: "Status",
            table: "AccountingPeriods");

        migrationBuilder.AlterColumn<string>(
            name: "ClosedBy",
            table: "AccountingPeriods",
            type: "nvarchar(max)",
            nullable: true,
            oldClrType: typeof(string),
            oldType: "nvarchar(120)",
            oldMaxLength: 120,
            oldNullable: true);
    }
}
