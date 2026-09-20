An enterprise-grade, high-performance, normalized relational database schema designed to meet your strict requirements for multi-tenant isolation, optimistic concurrency, soft-delete safety, transactional outbox processing, and Stripe webhook idempotency.

---

### 1. Entity Relationship Diagram (ERD)

This diagram illustrates the normalized relational schema. All tenant-scoped entities inherit from `TenantScopedEntity` and maintain strict foreign key relationships.

```mermaid
erDiagram
    TENANT {
        Guid Id PK
        String Name
        Boolean IsDeleted
        Byte[] RowVersion
    }
    CUSTOMER {
        Guid Id PK
        Guid TenantId FK
        String Name
        String Email
        String StripeCustomerId
        Boolean IsDeleted
        Byte[] RowVersion
    }
    CURRENCY {
        String Code PK "char(3)"
        String Name
        String Symbol
    }
    COUNTRY {
        String Code PK "char(2)"
        String Name
    }
    SERVER_RESERVATION {
        Guid Id PK
        Guid TenantId FK
        Guid CustomerId FK
        Guid IdempotencyKey UK
        String ServerSpecCode
        Int CpuCores
        Int RamGb
        String Status
        Boolean IsDeleted
        Byte[] RowVersion
    }
    INVOICE {
        Guid Id PK
        Guid TenantId FK
        Guid CustomerId FK
        String StripeInvoiceId UK
        Decimal Amount "decimal(18,4)"
        String CurrencyCode FK "char(3)"
        String Status
        Boolean IsDeleted
        Byte[] RowVersion
    }
    PAYMENT_TRANSACTION {
        Guid Id PK
        Guid TenantId FK
        Guid CustomerId FK
        Guid InvoiceId FK
        String StripeChargeId UK
        Guid IdempotencyKey UK
        Decimal Amount "decimal(18,4)"
        String CurrencyCode FK "char(3)"
        String Status
        DateTime CreatedAtUtc
        Boolean IsDeleted
        Byte[] RowVersion
    }
    PROCESSED_WEBHOOK {
        String Id PK "Stripe Event ID"
        String Status
        String Payload
        DateTime ProcessedOnUtc
        String Error
    }
    OUTBOX_MESSAGE {
        Guid Id PK
        String Type
        String Content
        DateTime OccurredOnUtc
        DateTime ProcessedOnUtc
        String Error
    }
    AUDIT_LOG {
        Guid Id PK
        Guid TenantId FK
        Guid CustomerId FK
        String UserId
        String Action
        String EntityName
        Guid EntityId
        String OldValues
        String NewValues
        DateTime TimestampUtc
    }

    TENANT ||--o{ CUSTOMER : "hosts"
    CUSTOMER ||--o{ SERVER_RESERVATION : "owns"
    CUSTOMER ||--o{ INVOICE : "billed_by"
    INVOICE ||--o{ PAYMENT_TRANSACTION : "settled_by"
    CURRENCY ||--o{ INVOICE : "denominated_in"
    CURRENCY ||--o{ PAYMENT_TRANSACTION : "denominated_in"
```

---

### 2. EF Core Domain Entities & Configurations

Below is the complete C# implementation of the domain models, base classes, and Fluent API configurations.

```csharp
using System;
using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace EnterpriseBillingSystem.Domain
{
    #region Base Entities

    public abstract class BaseEntity
    {
        public Guid Id { get; protected set; } = Guid.NewGuid();
        public bool IsDeleted { get; set; } = false;

        [Timestamp]
        public byte[] RowVersion { get; protected set; } = Array.Empty<byte>();
    }

    public abstract class TenantScopedEntity : BaseEntity
    {
        public Guid TenantId { get; private set; }
        public Guid CustomerId { get; private set; }

        protected TenantScopedEntity() { }

        protected TenantScopedEntity(Guid tenantId, Guid customerId)
        {
            TenantId = tenantId;
            CustomerId = customerId;
        }
    }

    #endregion

    #region Domain Models

    public class Tenant : BaseEntity
    {
        public string Name { get; set; } = string.Empty;
        public ICollection<Customer> Customers { get; set; } = new List<Customer>();
    }

    public class Customer : BaseEntity
    {
        public Guid TenantId { get; set; }
        public Tenant Tenant { get; set; } = null!;
        public string Name { get; set; } = string.Empty;
        public string Email { get; set; } = string.Empty;
        public string StripeCustomerId { get; set; } = string.Empty;
    }

    public class Currency
    {
        public string Code { get; set; } = string.Empty; // ISO 3-letter code (e.g., USD)
        public string Name { get; set; } = string.Empty;
        public string Symbol { get; set; } = string.Empty;
    }

    public class Country
    {
        public string Code { get; set; } = string.Empty; // ISO 2-letter code (e.g., US)
        public string Name { get; set; } = string.Empty;
    }

    public class ServerReservation : TenantScopedEntity
    {
        public Guid IdempotencyKey { get; private set; }
        public string ServerSpecCode { get; private set; } = string.Empty;
        public int CpuCores { get; private set; }
        public int RamGb { get; private set; }
        public string Status { get; private set; } = "Reserved"; // Reserved, Confirmed, Expired, Cancelled

        private ServerReservation() { }

        public ServerReservation(Guid tenantId, Guid customerId, Guid idempotencyKey, string serverSpecCode, int cpuCores, int ramGb)
            : base(tenantId, customerId)
        {
            IdempotencyKey = idempotencyKey;
            ServerSpecCode = serverSpecCode;
            CpuCores = cpuCores;
            RamGb = ramGb;
        }

        public void Confirm()
        {
            if (Status != "Reserved")
                throw new InvalidOperationException($"Cannot confirm reservation from state: {Status}");
            Status = "Confirmed";
        }

        public void Cancel()
        {
            if (Status != "Reserved")
                throw new InvalidOperationException($"Cannot cancel reservation from state: {Status}");
            Status = "Cancelled";
        }

        public void Expire()
        {
            if (Status != "Reserved")
                throw new InvalidOperationException($"Cannot expire reservation from state: {Status}");
            Status = "Expired";
        }

        public void UpdateSpecs(string serverSpecCode, int cpuCores, int ramGb)
        {
            if (Status != "Reserved")
                throw new InvalidOperationException("Cannot update specifications of a finalized reservation.");
            ServerSpecCode = serverSpecCode;
            CpuCores = cpuCores;
            RamGb = ramGb;
        }
    }

    public class Invoice : TenantScopedEntity
    {
        public string StripeInvoiceId { get; set; } = string.Empty;
        public decimal Amount { get; set; }
        public string CurrencyCode { get; set; } = string.Empty;
        public Currency Currency { get; set; } = null!;
        public string Status { get; set; } = "Draft"; // Draft, Open, Paid, Uncollectible, Void
    }

    public class PaymentTransaction : TenantScopedEntity
    {
        public Guid InvoiceId { get; set; }
        public Invoice Invoice { get; set; } = null!;
        public string StripeChargeId { get; set; } = string.Empty;
        public Guid IdempotencyKey { get; set; }
        public decimal Amount { get; set; }
        public string CurrencyCode { get; set; } = string.Empty;
        public Currency Currency { get; set; } = null!;
        public string Status { get; set; } = "Pending"; // Pending, Succeeded, Failed, Refunded
        public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    }

    public class ProcessedWebhook
    {
        public string Id { get; set; } = string.Empty; // Stripe Event ID (evt_xxxxxx)
        public string Status { get; set; } = "Processing"; // Processing, Processed, Failed
        public string Payload { get; set; } = string.Empty;
        public DateTime ProcessedOnUtc { get; set; } = DateTime.UtcNow;
        public string? Error { get; set; }
    }

    public class OutboxMessage
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Type { get; set; } = string.Empty;
        public string Content { get; set; } = string.Empty;
        public DateTime OccurredOnUtc { get; set; } = DateTime.UtcNow;
        public DateTime? ProcessedOnUtc { get; set; }
        public string? Error { get; set; }
    }

    public class AuditLog
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public Guid TenantId { get; set; }
        public Guid CustomerId { get; set; }
        public string UserId { get; set; } = string.Empty;
        public string Action { get; set; } = string.Empty;
        public string EntityName { get; set; } = string.Empty;
        public Guid EntityId { get; set; }
        public string OldValues { get; set; } = string.Empty;
        public string NewValues { get; set; } = string.Empty;
        public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
    }

    #endregion

    #region EF Core DbContext & Fluent API Configurations

    public class EnterpriseDbContext : DbContext
    {
        public EnterpriseDbContext(DbContextOptions<EnterpriseDbContext> options) : base(options) { }

        public DbSet<Tenant> Tenants => Set<Tenant>();
        public DbSet<Customer> Customers => Set<Customer>();
        public DbSet<Currency> Currencies => Set<Currency>();
        public DbSet<Country> Countries => Set<Country>();
        public DbSet<ServerReservation> ServerReservations => Set<ServerReservation>();
        public DbSet<Invoice> Invoices => Set<Invoice>();
        public DbSet<PaymentTransaction> PaymentTransactions => Set<PaymentTransaction>();
        public DbSet<ProcessedWebhook> ProcessedWebhooks => Set<ProcessedWebhook>();
        public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
        public DbSet<AuditLog> AuditLogs => Set<AuditLog>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            // Global Query Filters for Soft Delete
            modelBuilder.Entity<Tenant>().HasQueryFilter(t => !t.IsDeleted);
            modelBuilder.Entity<Customer>().HasQueryFilter(c => !c.IsDeleted);
            modelBuilder.Entity<ServerReservation>().HasQueryFilter(sr => !sr.IsDeleted);
            modelBuilder.Entity<Invoice>().HasQueryFilter(i => !i.IsDeleted);
            modelBuilder.Entity<PaymentTransaction>().HasQueryFilter(pt => !pt.IsDeleted);

            // Tenant Configuration
            modelBuilder.Entity<Tenant>(builder =>
            {
                builder.HasKey(t => t.Id);
                builder.Property(t => t.Name).IsRequired().HasMaxLength(256);
                builder.Property(t => t.RowVersion).IsRowVersion();
                builder.HasIndex(t => t.IsDeleted).HasDatabaseName("IX_Tenants_IsDeleted").HasFilter("[IsDeleted] = 0");
            });

            // Customer Configuration
            modelBuilder.Entity<Customer>(builder =>
            {
                builder.HasKey(c => c.Id);
                builder.Property(c => c.Name).IsRequired().HasMaxLength(256);
                builder.Property(c => c.Email).IsRequired().HasMaxLength(256);
                builder.Property(c => c.StripeCustomerId).IsRequired().HasMaxLength(128);
                builder.Property(c => c.RowVersion).IsRowVersion();
                
                builder.HasOne(c => c.Tenant)
                       .WithMany(t => t.Customers)
                       .HasForeignKey(c => c.TenantId)
                       .OnDelete(DeleteBehavior.Restrict);

                builder.HasIndex(c => c.IsDeleted).HasDatabaseName("IX_Customers_IsDeleted").HasFilter("[IsDeleted] = 0");
                builder.HasIndex(c => new { c.TenantId, c.StripeCustomerId }).IsUnique().HasFilter("[IsDeleted] = 0");
            });

            // Currency Lookup Configuration
            modelBuilder.Entity<Currency>(builder =>
            {
                builder.HasKey(c => c.Code);
                builder.Property(c => c.Code).HasMaxLength(3).IsFixedLength();
                builder.Property(c => c.Name).IsRequired().HasMaxLength(64);
                builder.Property(c => c.Symbol).IsRequired().HasMaxLength(8);
            });

            // Country Lookup Configuration
            modelBuilder.Entity<Country>(builder =>
            {
                builder.HasKey(c => c.Code);
                builder.Property(c => c.Code).HasMaxLength(2).IsFixedLength();
                builder.Property(c => c.Name).IsRequired().HasMaxLength(128);
            });

            // Server Reservation Configuration
            modelBuilder.Entity<ServerReservation>(builder =>
            {
                builder.HasKey(sr => sr.Id);
                builder.Property(sr => sr.ServerSpecCode).IsRequired().HasMaxLength(64);
                builder.Property(sr => sr.Status).IsRequired().HasMaxLength(32);
                builder.Property(sr => sr.RowVersion).IsRowVersion();

                // Unique Idempotency Key per Tenant to prevent double-spending/double-allocation
                builder.HasIndex(sr => new { sr.TenantId, sr.IdempotencyKey })
                       .IsUnique()
                       .HasDatabaseName("UK_ServerReservations_Tenant_IdempotencyKey")
                       .HasFilter("[IsDeleted] = 0");

                builder.HasIndex(sr => sr.IsDeleted).HasDatabaseName("IX_ServerReservations_IsDeleted").HasFilter("[IsDeleted] = 0");
            });

            // Invoice Configuration
            modelBuilder.Entity<Invoice>(builder =>
            {
                builder.HasKey(i => i.Id);
                builder.Property(i => i.StripeInvoiceId).IsRequired().HasMaxLength(128);
                builder.Property(i => i.Amount).HasPrecision(18, 4);
                builder.Property(i => i.Status).IsRequired().HasMaxLength(32);
                builder.Property(i => i.RowVersion).IsRowVersion();

                builder.HasOne(i => i.Currency)
                       .WithMany()
                       .HasForeignKey(i => i.CurrencyCode)
                       .OnDelete(DeleteBehavior.Restrict);

                builder.HasIndex(i => new { i.TenantId, i.StripeInvoiceId })
                       .IsUnique()
                       .HasDatabaseName("UK_Invoices_Tenant_StripeInvoiceId")
                       .HasFilter("[IsDeleted] = 0");

                builder.HasIndex(i => i.IsDeleted).HasDatabaseName("IX_Invoices_IsDeleted").HasFilter("[IsDeleted] = 0");
            });

            // Payment Transaction Configuration
            modelBuilder.Entity<PaymentTransaction>(builder =>
            {
                builder.HasKey(pt => pt.Id);
                builder.Property(pt => pt.StripeChargeId).IsRequired().HasMaxLength(128);
                builder.Property(pt => pt.Amount).HasPrecision(18, 4);
                builder.Property(pt => pt.Status).IsRequired().HasMaxLength(32);
                builder.Property(pt => pt.RowVersion).IsRowVersion();

                builder.HasOne(pt => pt.Invoice)
                       .WithMany()
                       .HasForeignKey(pt => pt.InvoiceId)
                       .OnDelete(DeleteBehavior.Restrict);

                builder.HasOne(pt => pt.Currency)
                       .WithMany()
                       .HasForeignKey(pt => pt.CurrencyCode)
                       .OnDelete(DeleteBehavior.Restrict);

                // Unique Idempotency Key to prevent double-spending
                builder.HasIndex(pt => new { pt.TenantId, pt.IdempotencyKey })
                       .IsUnique()
                       .HasDatabaseName("UK_PaymentTransactions_Tenant_IdempotencyKey")
                       .HasFilter("[IsDeleted] = 0");

                builder.HasIndex(pt => pt.IsDeleted).HasDatabaseName("IX_PaymentTransactions_IsDeleted").HasFilter("[IsDeleted] = 0");
            });

            // Processed Webhook Configuration
            modelBuilder.Entity<ProcessedWebhook>(builder =>
            {
                builder.HasKey(pw => pw.Id);
                builder.Property(pw => pw.Id).HasMaxLength(128);
                builder.Property(pw => pw.Status).IsRequired().HasMaxLength(32);
                builder.Property(pw => pw.Payload).IsRequired();
                builder.Property(pw => pw.Error).HasMaxLength(2048);
            });

            // Outbox Message Configuration
            modelBuilder.Entity<OutboxMessage>(builder =>
            {
                builder.HasKey(om => om.Id);
                builder.Property(om => om.Type).IsRequired().HasMaxLength(256);
                builder.Property(om => om.Content).IsRequired();
                builder.Property(om => om.Error).HasMaxLength(2048);

                builder.HasIndex(om => om.ProcessedOnUtc)
                       .HasDatabaseName("IX_OutboxMessages_Unprocessed")
                       .HasFilter("[ProcessedOnUtc] IS NULL");
            });

            // Audit Log Configuration
            modelBuilder.Entity<AuditLog>(builder =>
            {
                builder.HasKey(al => al.Id);
                builder.Property(al => al.UserId).IsRequired().HasMaxLength(128);
                builder.Property(al => al.Action).IsRequired().HasMaxLength(128);
                builder.Property(al => al.EntityName).IsRequired().HasMaxLength(128);
                builder.Property(al => al.OldValues).IsRequired();
                builder.Property(al => al.NewValues).IsRequired();
            });
        }
    }
    #endregion
}
```

---

### 3. EF Core Migration Scripts (Up/Down)

The following migration script is written in standard EF Core migration format, ensuring full reversibility and clean execution.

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
                    IsDeleted = table.Column<bool>(type: "bit", nullable: false