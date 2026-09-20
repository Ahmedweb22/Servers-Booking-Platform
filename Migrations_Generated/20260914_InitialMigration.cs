```csharp
using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EnterpriseBillingSystem.Migrations
{
    public partial class InitialEnterpriseSchema : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // 1. Create Lookup Tables
            migrationBuilder.CreateTable(
                name: "Currencies",
                columns: table => new
                {
                    Code = table.Column<string>(type: "char(3)", fixedLength: true, maxLength: 3, nullable: false),
                    Name = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Symbol = table.Column<string>(type: "nvarchar(8)", maxLength: 8, nullable: false)
                },
                constraints: table => { table.PrimaryKey("PK_Currencies", x => x.Code); });

            migrationBuilder.CreateTable(
                name: "Countries",
                columns: table => new
                {
                    Code = table.Column<string>(type: "char(2)", fixedLength: true, maxLength: 2, nullable: false),
                    Name = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false)
                },
                constraints: table => { table.PrimaryKey("PK_Countries", x => x.Code); });

            // 2. Create Core Infrastructure Tables
            migrationBuilder.CreateTable(
                name: "ProcessedWebhooks",
                columns: table => new
                {
                    Id = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    Status = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    Payload = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ProcessedOnUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Error = table.Column<string>(type: "nvarchar(2048)", maxLength: 2048, nullable: true)
                },
                constraints: table => { table.PrimaryKey("PK_ProcessedWebhooks", x => x.Id); });

            migrationBuilder.CreateTable(
                name: "OutboxMessages",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Type = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    Content = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    OccurredOnUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ProcessedOnUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    Error = table.Column<string>(type: "nvarchar(2048)", maxLength: 2048, nullable: true)
                },
                constraints: table => { table.PrimaryKey("PK_OutboxMessages", x => x.Id); });

            migrationBuilder.CreateTable(
                name: "AuditLogs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CustomerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UserId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    Action = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    EntityName = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    EntityId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OldValues = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    NewValues = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    TimestampUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table => { table.PrimaryKey("PK_AuditLogs", x => x.Id); });

            // 3. Create Tenant & Customer Tables
            migrationBuilder.CreateTable(
                name: "Tenants",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    IsDeleted = table.Column<bool>(type: "bit", nullable: false, defaultValue: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table => { table.PrimaryKey("PK_Tenants", x => x.Id); });

            migrationBuilder.CreateTable(
                name: "Customers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    Email = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    StripeCustomerId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    IsDeleted = table.Column<bool>(type: "bit", nullable: false, defaultValue: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Customers", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Customers_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            // 4. Create Domain Tables
            migrationBuilder.CreateTable(
                name: "ServerReservations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CustomerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    IdempotencyKey = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ServerSpecCode = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    CpuCores = table.Column<int>(type: "int", nullable: false),
                    RamGb = table.Column<int>(type: "int", nullable: false),
                    Status = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    IsDeleted = table.Column<bool>(type: "bit", nullable: false, defaultValue: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table => { table.PrimaryKey("PK_ServerReservations", x => x.Id); });

            migrationBuilder.CreateTable(
                name: "Invoices",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CustomerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    StripeInvoiceId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    CurrencyCode = table.Column<string>(type: "char(3)", nullable: false),
                    Status = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    IsDeleted = table.Column<bool>(type: "bit", nullable: false, defaultValue: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Invoices", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Invoices_Currencies_CurrencyCode",
                        column: x => x.CurrencyCode,
                        principalTable: "Currencies",
                        principalColumn: "Code",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PaymentTransactions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CustomerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    InvoiceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    StripeChargeId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    IdempotencyKey = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    CurrencyCode = table.Column<string>(type: "char(3)", nullable: false),
                    Status = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    IsDeleted = table.Column<bool>(type: "bit", nullable: false, defaultValue: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PaymentTransactions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PaymentTransactions_Invoices_InvoiceId",
                        column: x => x.InvoiceId,
                        principalTable: "Invoices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PaymentTransactions_Currencies_CurrencyCode",
                        column: x => x.CurrencyCode,
                        principalTable: "Currencies",
                        principalColumn: "Code",
                        onDelete: ReferentialAction.Restrict);
                });

            // 5. Create Indexes (Filtered for Soft Delete & Performance Optimization)
            migrationBuilder.CreateIndex(
                name: "IX_Tenants_IsDeleted",
                table: "Tenants",
                column: "IsDeleted",
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_Customers_IsDeleted",
                table: "Customers",
                column: "IsDeleted",
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_Customers_TenantId_StripeCustomerId",
                table: "Customers",
                columns: new[] { "TenantId", "StripeCustomerId" },
                unique: true,
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "UK_ServerReservations_Tenant_IdempotencyKey",
                table: "ServerReservations",
                columns: new[] { "TenantId", "IdempotencyKey" },
                unique: true,
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_ServerReservations_IsDeleted",
                table: "ServerReservations",
                column: "IsDeleted",
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "UK_Invoices_Tenant_StripeInvoiceId",
                table: "Invoices",
                columns: new[] { "TenantId", "StripeInvoiceId" },
                unique: true,
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_Invoices_IsDeleted",
                table: "Invoices",
                column: "IsDeleted",
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "UK_PaymentTransactions_Tenant_IdempotencyKey",
                table: "PaymentTransactions",
                columns: new[] { "TenantId", "IdempotencyKey" },
                unique: true,
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_PaymentTransactions_IsDeleted",
                table: "PaymentTransactions",
                column: "IsDeleted",
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_OutboxMessages_Unprocessed",
                table: "OutboxMessages",
                column: "ProcessedOnUtc",
                filter: "[ProcessedOnUtc] IS NULL");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "PaymentTransactions");
            migrationBuilder.DropTable(name: "Invoices");
            migrationBuilder.DropTable(name: "ServerReservations");
            migrationBuilder.DropTable(name: "Customers");
            migrationBuilder.DropTable(name: "Tenants");
            migrationBuilder.DropTable(name: "AuditLogs");
            migrationBuilder.DropTable(name: "OutboxMessages");
            migrationBuilder.DropTable(name: "ProcessedWebhooks");
            migrationBuilder.DropTable(name: "Countries");
            migrationBuilder.DropTable(name: "Currencies");
        }
    }
}
```

```csharp
using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using EnterpriseBillingSystem.Domain;

namespace EnterpriseBillingSystem.Infrastructure.Seed
{
    public static class SeedData
    {
        public static async Task InitializeAsync(EnterpriseDbContext context)
        {
            await context.Database.EnsureCreatedAsync();

            // Seed Currencies
            if (!await context.Currencies.AnyAsync())
            {
                await context.Currencies.AddRangeAsync(
                    new Currency { Code = "USD", Name = "United States Dollar", Symbol = "$" },
                    new Currency { Code = "EUR", Name = "Euro", Symbol = "€" },
                    new Currency { Code = "GBP", Name = "British Pound Sterling", Symbol = "£" },
                    new Currency { Code = "CAD", Name = "Canadian Dollar", Symbol = "C$" },
                    new Currency { Code = "AUD", Name = "Australian Dollar", Symbol = "A$" }
                );
            }

            // Seed Countries
            if (!await context.Countries.AnyAsync())
            {
                await context.Countries.AddRangeAsync(
                    new Country { Code = "US", Name = "United States" },
                    new Country { Code = "GB", Name = "United Kingdom" },
                    new Country { Code = "DE", Name = "Germany" },
                    new Country { Code = "FR", Name = "France" },
                    new Country { Code = "CA", Name = "Canada" },
                    new Country { Code = "AU", Name = "Australia" }
                );
            }

            await context.SaveChangesAsync();
        }
    }
}
```

```sql
-- ==========================================================================================
-- EMERGENCY ROLLBACK SCRIPT (rollback.sql)
-- Target: SQL Server / Azure SQL Database
-- Description: Safely drops all tables, constraints, and indexes created in the migration.
-- ==========================================================================================

SET XACT_ABORT ON;
BEGIN TRANSACTION;

-- 1. Drop Foreign Key Constraints Safely
IF OBJECT_ID('dbo.FK_PaymentTransactions_Currencies_CurrencyCode', 'F') IS NOT NULL
    ALTER TABLE [dbo].[PaymentTransactions] DROP CONSTRAINT [FK_PaymentTransactions_Currencies_CurrencyCode];

IF OBJECT_ID('dbo.FK_PaymentTransactions_Invoices_InvoiceId', 'F') IS NOT NULL
    ALTER TABLE [dbo].[PaymentTransactions] DROP CONSTRAINT [FK_PaymentTransactions_Invoices_InvoiceId];

IF OBJECT_ID('dbo.FK_Invoices_Currencies_CurrencyCode', 'F') IS NOT NULL
    ALTER TABLE [dbo].[Invoices] DROP CONSTRAINT [FK_Invoices_Currencies_CurrencyCode];

IF OBJECT_ID('dbo.FK_Customers_Tenants_TenantId', 'F') IS NOT NULL
    ALTER TABLE [dbo].[Customers] DROP CONSTRAINT [FK_Customers_Tenants_TenantId];

-- 2. Drop Tables
IF OBJECT_ID('dbo.PaymentTransactions', 'U') IS NOT NULL
    DROP TABLE [dbo].[PaymentTransactions];

IF OBJECT_ID('dbo.Invoices', 'U') IS NOT NULL
    DROP TABLE [dbo].[Invoices];

IF OBJECT_ID('dbo.ServerReservations', 'U') IS NOT NULL
    DROP TABLE [dbo].[ServerReservations];

IF OBJECT_ID('dbo.Customers', 'U') IS NOT NULL
    DROP TABLE [dbo].[Customers];

IF OBJECT_ID('dbo.Tenants', 'U') IS NOT NULL
    DROP TABLE [dbo].[Tenants];

IF OBJECT_ID('dbo.AuditLogs', 'U') IS NOT NULL
    DROP TABLE [dbo].[AuditLogs];

IF OBJECT_ID('dbo.OutboxMessages', 'U') IS NOT NULL
    DROP TABLE [dbo].[OutboxMessages];

IF OBJECT_ID('dbo.ProcessedWebhooks', 'U') IS NOT NULL
    DROP TABLE [dbo].[ProcessedWebhooks];

IF OBJECT_ID('dbo.Countries', 'U') IS NOT NULL
    DROP TABLE [dbo].[Countries];

IF OBJECT_ID('dbo.Currencies', 'U') IS NOT NULL
    DROP TABLE [dbo].[Currencies];

-- 3. Clean up EF Migration History (Optional - adjust name if using custom history table)
IF EXISTS (SELECT * FROM sys.tables WHERE name = '__EFMigrationsHistory')
BEGIN
    DELETE FROM [dbo].[__EFMigrationsHistory] WHERE [MigrationId] = '20260919000000_InitialEnterpriseSchema';
END

COMMIT TRANSACTION;
```