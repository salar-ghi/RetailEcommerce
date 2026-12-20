using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Migrations;

/// <inheritdoc />
public partial class MultiStorePosAndTransfers : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "CashRegisters",
            columns: table => new
            {
                Id = table.Column<string>(type: "nvarchar(450)", nullable: false),
                TenantId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                BranchId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                Name = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: false),
                Code = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                FinanceAccountId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                IsActive = table.Column<bool>(type: "bit", nullable: false),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CashRegisters", x => x.Id);
                table.ForeignKey(
                    name: "FK_CashRegisters_FinanceAccounts_FinanceAccountId",
                    column: x => x.FinanceAccountId,
                    principalTable: "FinanceAccounts",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_CashRegisters_FinanceBranches_BranchId",
                    column: x => x.BranchId,
                    principalTable: "FinanceBranches",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "CashierShifts",
            columns: table => new
            {
                Id = table.Column<string>(type: "nvarchar(450)", nullable: false),
                TenantId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                RegisterId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                BranchId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                CashierUserId = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                OpenedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                ClosedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                OpeningFloat = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                ExpectedCash = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                CountedCash = table.Column<decimal>(type: "decimal(18,2)", nullable: true),
                Variance = table.Column<decimal>(type: "decimal(18,2)", nullable: true),
                Status = table.Column<int>(type: "int", nullable: false, defaultValue: 1),
                ClosingNotes = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                VarianceJournalEntryId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true),
                RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CashierShifts", x => x.Id);
                table.ForeignKey(
                    name: "FK_CashierShifts_CashRegisters_RegisterId",
                    column: x => x.RegisterId,
                    principalTable: "CashRegisters",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_CashierShifts_FinanceBranches_BranchId",
                    column: x => x.BranchId,
                    principalTable: "FinanceBranches",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_CashierShifts_JournalEntries_VarianceJournalEntryId",
                    column: x => x.VarianceJournalEntryId,
                    principalTable: "JournalEntries",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "CashShiftMovements",
            columns: table => new
            {
                Id = table.Column<string>(type: "nvarchar(450)", nullable: false),
                TenantId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                ShiftId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                Type = table.Column<int>(type: "int", nullable: false),
                Amount = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                Currency = table.Column<int>(type: "int", nullable: false),
                CounterpartyAccountId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true),
                JournalEntryId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true),
                Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                PerformedBy = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: true),
                OccurredAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CashShiftMovements", x => x.Id);
                table.ForeignKey(
                    name: "FK_CashShiftMovements_CashierShifts_ShiftId",
                    column: x => x.ShiftId,
                    principalTable: "CashierShifts",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_CashShiftMovements_FinanceAccounts_CounterpartyAccountId",
                    column: x => x.CounterpartyAccountId,
                    principalTable: "FinanceAccounts",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_CashShiftMovements_JournalEntries_JournalEntryId",
                    column: x => x.JournalEntryId,
                    principalTable: "JournalEntries",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.AddColumn<int>(
            name: "Channel",
            table: "Orders",
            type: "int",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<string>(
            name: "BranchId",
            table: "Orders",
            type: "nvarchar(450)",
            maxLength: 450,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "RegisterId",
            table: "Orders",
            type: "nvarchar(450)",
            maxLength: 450,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "CashierShiftId",
            table: "Orders",
            type: "nvarchar(450)",
            maxLength: 450,
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_CashRegisters_BranchId",
            table: "CashRegisters",
            column: "BranchId");

        migrationBuilder.CreateIndex(
            name: "IX_CashRegisters_FinanceAccountId",
            table: "CashRegisters",
            column: "FinanceAccountId");

        migrationBuilder.CreateIndex(
            name: "IX_CashRegisters_TenantId_Code",
            table: "CashRegisters",
            columns: new[] { "TenantId", "Code" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_CashierShifts_BranchId_Status",
            table: "CashierShifts",
            columns: new[] { "BranchId", "Status" });

        migrationBuilder.CreateIndex(
            name: "IX_CashierShifts_RegisterId",
            table: "CashierShifts",
            column: "RegisterId",
            unique: true,
            filter: "[Status] = 1 AND [IsDeleted] = 0");

        migrationBuilder.CreateIndex(
            name: "IX_CashierShifts_VarianceJournalEntryId",
            table: "CashierShifts",
            column: "VarianceJournalEntryId");

        migrationBuilder.CreateIndex(
            name: "IX_CashShiftMovements_CounterpartyAccountId",
            table: "CashShiftMovements",
            column: "CounterpartyAccountId");

        migrationBuilder.CreateIndex(
            name: "IX_CashShiftMovements_JournalEntryId",
            table: "CashShiftMovements",
            column: "JournalEntryId");

        migrationBuilder.CreateIndex(
            name: "IX_CashShiftMovements_ShiftId_OccurredAt",
            table: "CashShiftMovements",
            columns: new[] { "ShiftId", "OccurredAt" });

        migrationBuilder.CreateIndex(
            name: "IX_Orders_BranchId",
            table: "Orders",
            column: "BranchId");

        migrationBuilder.CreateIndex(
            name: "IX_Orders_BranchId_Channel",
            table: "Orders",
            columns: new[] { "BranchId", "Channel" });

        migrationBuilder.CreateIndex(
            name: "IX_Orders_CashierShiftId",
            table: "Orders",
            column: "CashierShiftId");

        migrationBuilder.CreateIndex(
            name: "IX_Orders_RegisterId",
            table: "Orders",
            column: "RegisterId");

        migrationBuilder.AddForeignKey(
            name: "FK_Orders_CashierShifts_CashierShiftId",
            table: "Orders",
            column: "CashierShiftId",
            principalTable: "CashierShifts",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);

        migrationBuilder.AddForeignKey(
            name: "FK_Orders_CashRegisters_RegisterId",
            table: "Orders",
            column: "RegisterId",
            principalTable: "CashRegisters",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);

        migrationBuilder.AddForeignKey(
            name: "FK_Orders_FinanceBranches_BranchId",
            table: "Orders",
            column: "BranchId",
            principalTable: "FinanceBranches",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_Orders_CashierShifts_CashierShiftId",
            table: "Orders");

        migrationBuilder.DropForeignKey(
            name: "FK_Orders_CashRegisters_RegisterId",
            table: "Orders");

        migrationBuilder.DropForeignKey(
            name: "FK_Orders_FinanceBranches_BranchId",
            table: "Orders");

        migrationBuilder.DropIndex(
            name: "IX_Orders_BranchId",
            table: "Orders");

        migrationBuilder.DropIndex(
            name: "IX_Orders_BranchId_Channel",
            table: "Orders");

        migrationBuilder.DropIndex(
            name: "IX_Orders_CashierShiftId",
            table: "Orders");

        migrationBuilder.DropIndex(
            name: "IX_Orders_RegisterId",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "BranchId",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "CashierShiftId",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "Channel",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "RegisterId",
            table: "Orders");

        migrationBuilder.DropTable(
            name: "CashShiftMovements");

        migrationBuilder.DropTable(
            name: "CashierShifts");

        migrationBuilder.DropTable(
            name: "CashRegisters");
    }
}
