using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Migrations;

/// <inheritdoc />
public partial class ReceivablesPayablesVatAndStatements : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "IsTaxExempt",
            table: "Categories",
            type: "bit",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<bool>(
            name: "IsTaxExempt",
            table: "Products",
            type: "bit",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<decimal>(
            name: "TaxRate",
            table: "Orders",
            type: "decimal(18,4)",
            precision: 18,
            scale: 4,
            nullable: false,
            defaultValue: 0m);

        migrationBuilder.AddColumn<decimal>(
            name: "TaxAmount",
            table: "Orders",
            type: "decimal(18,2)",
            precision: 18,
            scale: 2,
            nullable: false,
            defaultValue: 0m);

        migrationBuilder.AddColumn<decimal>(
            name: "ShippingAmount",
            table: "Orders",
            type: "decimal(18,2)",
            precision: 18,
            scale: 2,
            nullable: false,
            defaultValue: 0m);

        migrationBuilder.CreateTable(
            name: "CustomerReceivables",
            columns: table => new
            {
                Id = table.Column<string>(type: "nvarchar(450)", nullable: false),
                TenantId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                BranchId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true),
                CustomerId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                OrderId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                PaymentId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                JournalEntryId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true),
                OriginalAmount = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                PaidAmount = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                RemainingAmount = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                DueDate = table.Column<DateTime>(type: "datetime2", nullable: true),
                Status = table.Column<int>(type: "int", nullable: false, defaultValue: 1),
                Notes = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CustomerReceivables", x => x.Id);
                table.ForeignKey(
                    name: "FK_CustomerReceivables_FinanceBranches_BranchId",
                    column: x => x.BranchId,
                    principalTable: "FinanceBranches",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_CustomerReceivables_JournalEntries_JournalEntryId",
                    column: x => x.JournalEntryId,
                    principalTable: "JournalEntries",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_CustomerReceivables_Orders_OrderId",
                    column: x => x.OrderId,
                    principalTable: "Orders",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_CustomerReceivables_Users_CustomerId",
                    column: x => x.CustomerId,
                    principalTable: "Users",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "SupplierPayables",
            columns: table => new
            {
                Id = table.Column<string>(type: "nvarchar(450)", nullable: false),
                TenantId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                BranchId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true),
                SupplierId = table.Column<int>(type: "int", nullable: false),
                InventoryBatchId = table.Column<long>(type: "bigint", nullable: true),
                InvoiceNumber = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: true),
                JournalEntryId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true),
                OriginalAmount = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                PaidAmount = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                RemainingAmount = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                DueDate = table.Column<DateTime>(type: "datetime2", nullable: true),
                Status = table.Column<int>(type: "int", nullable: false, defaultValue: 1),
                Notes = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_SupplierPayables", x => x.Id);
                table.ForeignKey(
                    name: "FK_SupplierPayables_FinanceBranches_BranchId",
                    column: x => x.BranchId,
                    principalTable: "FinanceBranches",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_SupplierPayables_InventoryBatch_InventoryBatchId",
                    column: x => x.InventoryBatchId,
                    principalTable: "InventoryBatch",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_SupplierPayables_JournalEntries_JournalEntryId",
                    column: x => x.JournalEntryId,
                    principalTable: "JournalEntries",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_SupplierPayables_Suppliers_SupplierId",
                    column: x => x.SupplierId,
                    principalTable: "Suppliers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_CustomerReceivables_BranchId",
            table: "CustomerReceivables",
            column: "BranchId");

        migrationBuilder.CreateIndex(
            name: "IX_CustomerReceivables_CustomerId",
            table: "CustomerReceivables",
            column: "CustomerId");

        migrationBuilder.CreateIndex(
            name: "IX_CustomerReceivables_JournalEntryId",
            table: "CustomerReceivables",
            column: "JournalEntryId");

        migrationBuilder.CreateIndex(
            name: "IX_CustomerReceivables_OrderId",
            table: "CustomerReceivables",
            column: "OrderId");

        migrationBuilder.CreateIndex(
            name: "IX_CustomerReceivables_TenantId_BranchId_DueDate",
            table: "CustomerReceivables",
            columns: new[] { "TenantId", "BranchId", "DueDate" });

        migrationBuilder.CreateIndex(
            name: "IX_CustomerReceivables_TenantId_CustomerId_Status",
            table: "CustomerReceivables",
            columns: new[] { "TenantId", "CustomerId", "Status" });

        migrationBuilder.CreateIndex(
            name: "IX_CustomerReceivables_TenantId_OrderId_PaymentId",
            table: "CustomerReceivables",
            columns: new[] { "TenantId", "OrderId", "PaymentId" },
            unique: true,
            filter: "[PaymentId] IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_SupplierPayables_BranchId",
            table: "SupplierPayables",
            column: "BranchId");

        migrationBuilder.CreateIndex(
            name: "IX_SupplierPayables_InventoryBatchId",
            table: "SupplierPayables",
            column: "InventoryBatchId");

        migrationBuilder.CreateIndex(
            name: "IX_SupplierPayables_JournalEntryId",
            table: "SupplierPayables",
            column: "JournalEntryId");

        migrationBuilder.CreateIndex(
            name: "IX_SupplierPayables_SupplierId",
            table: "SupplierPayables",
            column: "SupplierId");

        migrationBuilder.CreateIndex(
            name: "IX_SupplierPayables_TenantId_BranchId_DueDate",
            table: "SupplierPayables",
            columns: new[] { "TenantId", "BranchId", "DueDate" });

        migrationBuilder.CreateIndex(
            name: "IX_SupplierPayables_TenantId_InventoryBatchId",
            table: "SupplierPayables",
            columns: new[] { "TenantId", "InventoryBatchId" },
            unique: true,
            filter: "[InventoryBatchId] IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_SupplierPayables_TenantId_SupplierId_Status",
            table: "SupplierPayables",
            columns: new[] { "TenantId", "SupplierId", "Status" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "CustomerReceivables");

        migrationBuilder.DropTable(
            name: "SupplierPayables");

        migrationBuilder.DropColumn(
            name: "TaxRate",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "TaxAmount",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "ShippingAmount",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "IsTaxExempt",
            table: "Products");

        migrationBuilder.DropColumn(
            name: "IsTaxExempt",
            table: "Categories");
    }
}
