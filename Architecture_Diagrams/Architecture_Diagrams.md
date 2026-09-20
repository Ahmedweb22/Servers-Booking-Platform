The architectural analysis of the Integrated Enterprise System, focusing on Automated Stripe Webhook Invoicing with Idempotency & Concurrency-Safe Quota Reservation, has been completed. The following `Architecture_Diagrams.md` document provides a comprehensive visualization of the system's structure, data models, and critical request flows, adhering to C4 Model and UML standards, and incorporating all specified defensive policies and organizational memory.

---

# Architecture_Diagrams.md

## Integrated Enterprise System: Automated Stripe Webhook Invoicing & Concurrency-Safe Quota Reservation

This document provides a comprehensive set of architectural diagrams for the Integrated Enterprise System, visualizing its structure, dependencies, data models, and key operational flows. Diagrams are generated using Mermaid syntax, adhering to C4 Model and UML standards.

---

### 1. C4 Model: Level 1 - System Context Diagram

The System Context diagram illustrates the Integrated Enterprise System within its environment, showing its interactions with users and external systems.

```mermaid
C4Context
    title System Context Diagram for Integrated Enterprise System
    Person(admin, "Admin", "System Administrator: Oversees global configuration, tenant onboarding, integration health.")
    Person(sales, "Sales", "Sales Representative: Manages client accounts, generates quotes.")
    Person(operations, "Operations", "Service Delivery Manager: Manages server allocations, monitors capacity.")
    Person(accountant, "Accountant", "Financial Controller: Manages general ledger, reconciles payments, processes refunds.")
    Person(client, "External Client", "Customer: Manages subscriptions, views resource usage via Client Portal.")

    System(integrated_system, "Integrated Enterprise System", "Automates Stripe webhook invoicing and manages concurrency-safe quota reservations.")

    System_Ext(stripe, "Stripe Gateway", "External payment processing platform for billing events.")
    System_Ext(erp, "ERP System", "Enterprise Resource Planning system for financial ledger and reconciliation.")
    System_Ext(crm, "CRM System", "Customer Relationship Management system for client accounts and sales tracking.")

    Rel(admin, integrated_system, "Manages & Monitors")
    Rel(sales, integrated_system, "Initiates Subscriptions & Tracks Payments")
    Rel(operations, integrated_system, "Monitors & Manages Quota Allocations")
    Rel(accountant, integrated_system, "Reconciles Invoices & Audits Financials")
    Rel(client, integrated_system, "Manages Subscriptions & Views Usage", "HTTPS (Client Portal)")

    Rel(stripe, integrated_system, "Sends Webhooks (Payment Success/Failure)", "HTTPS")
    Rel(integrated_system, stripe, "Initiates Payments / Refunds (API)", "HTTPS")
    Rel(integrated_system, erp, "Sends Invoice & Payment Data", "API / Message Queue")
    Rel(integrated_system, crm, "Updates Client Subscription Status", "API / Message Queue")
```

---

### 2. C4 Model: Level 2 - Container Diagram

The Container diagram zooms into the Integrated Enterprise System, showing the high-level technology containers within it and their interconnections.

```mermaid
C4Container
    title Container Diagram for Integrated Enterprise System
    System_Boundary(integrated_system_boundary, "Integrated Enterprise System") {
        Container(web_api, "Web API", ".NET 10 REST API", "Handles incoming HTTP requests, including Stripe webhooks and client portal interactions. Enforces rate limiting and JWT authentication.")
        Container(background_processor, "Outbox Processor", ".NET 10 Background Service", "Periodically processes OutboxMessages, dispatching domain/integration events.")
        Container(database, "SQL Database", "SQL Server / PostgreSQL", "Persists all application data, including ServerReservations, ProcessedWebhooks, and OutboxMessages. Enforces optimistic concurrency.")
        Container(cache, "Redis Cache", "Distributed Cache", "Used for session management, rate limiting, and caching frequently accessed data.")
    }

    System_Ext(stripe, "Stripe Gateway", "External payment processing platform.")
    System_Ext(erp, "ERP System", "Enterprise Resource Planning system.")
    System_Ext(crm, "CRM System", "Customer Relationship Management system.")

    Rel(stripe, web_api, "Sends Webhooks", "HTTPS")
    Rel(web_api, database, "Reads from and Writes to", "EF Core")
    Rel(web_api, cache, "Reads from and Writes to", "Redis Client")
    Rel(background_processor, database, "Reads from and Updates", "EF Core")
    Rel(background_processor, erp, "Sends Event Data", "API / Message Queue")
    Rel(background_processor, crm, "Sends Event Data", "API / Message Queue")
    Rel(web_api, stripe, "Initiates Payments / Refunds", "HTTPS")
```

---

### 3. C4 Model: Level 3 - Component Diagram (Process Stripe Webhook)

This Component diagram details the internal structure of the Web API container, focusing on the components involved in processing a Stripe webhook event.

```mermaid
C4Component
    title Component Diagram: Process Stripe Webhook
    Container_Boundary(web_api_boundary, "Web API (.NET 10 REST API)") {
        Component(stripe_controller, "StripeWebhookController", "ASP.NET Core Controller", "Receives Stripe webhooks, verifies signature, and dispatches commands.")
        Component(tenant_context_middleware, "TenantContextMiddleware", "ASP.NET Core Middleware", "Extracts TenantId/CustomerId from JWT and binds to request scope.")
        Component(global_exception_handler, "GlobalExceptionHandlerMiddleware", "ASP.NET Core Middleware", "Catches and handles exceptions, translating to appropriate HTTP responses.")
        Component(mediatr, "MediatR", "In-Process Mediator", "Dispatches commands and queries to their respective handlers.")
        Component(validation_behavior, "ValidationBehavior", "MediatR Pipeline Behavior", "Validates incoming commands using FluentValidation.")
        Component(logging_behavior, "LoggingBehavior", "MediatR Pipeline Behavior", "Logs command/query execution.")
        Component(process_webhook_command, "ProcessStripeWebhookCommand", "Application Layer Command", "DTO representing the intent to process a Stripe webhook.")
        Component(process_webhook_handler, "ProcessStripeWebhookCommandHandler", "Application Layer Handler", "Handles the command, orchestrating domain logic and persistence.")
        Component(stripe_verifier, "StripeSignatureVerifier", "Infrastructure Service", "Verifies the authenticity of Stripe webhook signatures.")
        Component(app_dbcontext, "ApplicationDbContext", "EF Core DbContext", "Manages database interactions and unit of work.")
        Component(server_reservation_agg, "ServerReservation Aggregate", "Domain Layer Aggregate Root", "Represents a server quota reservation, enforcing business rules.")
        Component(processed_webhook_entity, "ProcessedWebhook Entity", "Domain Layer Entity", "Records processed webhooks for idempotency.")
        Component(outbox_message_entity, "OutboxMessage Entity", "Infrastructure Layer Entity", "Stores domain/integration events for transactional outbox pattern.")
    }

    Rel(stripe_controller, tenant_context_middleware, "Uses (via pipeline)")
    Rel(stripe_controller, global_exception_handler, "Uses (via pipeline)")
    Rel(stripe_controller, stripe_verifier, "Verifies webhook signature")
    Rel(stripe_controller, mediatr, "Sends ProcessStripeWebhookCommand")
    Rel(mediatr, logging_behavior, "Executes (pipeline)")
    Rel(logging_behavior, validation_behavior, "Executes (pipeline)")
    Rel(validation_behavior, process_webhook_handler, "Invokes if valid")
    Rel(process_webhook_handler, app_dbcontext, "Interacts with (reads/writes)")
    Rel(app_dbcontext, server_reservation_agg, "Persists / Loads")
    Rel(app_dbcontext, processed_webhook_entity, "Persists / Loads (for idempotency)")
    Rel(app_dbcontext, outbox_message_entity, "Persists (transactionally)")
```

---

### 4. Entity-Relationship Diagram (ERD)

This ERD visualizes the key entities, their attributes, primary keys, and relationships, including optimistic concurrency tokens.

```mermaid
erDiagram
    ServerReservation {
        Guid Id PK "Unique identifier for the reservation"
        Guid IdempotencyKey "Key for ensuring command idempotency"
        string ServerSpecCode "Code for the server specification"
        int CpuCores "Number of CPU cores reserved"
        int RamGb "Amount of RAM in GB reserved"
        string Status "Current status of the reservation (e.g., Reserved, Provisioned)"
        Guid TenantId "Identifier for the owning tenant (BOLA/IDOR protection)"
        Guid CustomerId "Identifier for the owning customer (BOLA/IDOR protection)"
        byte[] RowVersion "Optimistic concurrency token (Timestamp)"
    }

    OutboxMessage {
        Guid Id PK "Unique identifier for the outbox message"
        string Type "Type of the domain/integration event"
        string Content "Serialized event payload"
        DateTime OccurredOnUtc "Timestamp when the event occurred"
        DateTime? ProcessedOnUtc "Timestamp when the event was processed by background service"
        string? Error "Error message if processing failed"
    }

    ProcessedWebhook {
        Guid Id PK "Unique identifier for the processed webhook record"
        string WebhookId "Unique ID from Stripe webhook payload (for idempotency)"
        string EventType "Type of Stripe event (e.g., 'invoice.paid')"
        string Payload "Full JSON payload of the webhook"
        DateTime ProcessedOnUtc "Timestamp when the webhook was successfully processed"
    }

    ServerReservation ||--o{ OutboxMessage : "generates"
    ProcessedWebhook ||--|{ ServerReservation : "triggers creation/update of"
```

**Note on ERD Relationships:**
*   `ServerReservation ||--o{ OutboxMessage`: A `ServerReservation` operation (e.g., creation or update) can generate one or more `OutboxMessage`s (e.g., `ServerQuotaProvisionedEvent`). This is a conceptual "generates" relationship, not a direct foreign key in the database, as `OutboxMessage` is a generic event store.
*   `ProcessedWebhook ||--|{ ServerReservation`: A `ProcessedWebhook` (specifically, a successful payment webhook) triggers the creation or update of a `ServerReservation`. This is a conceptual "triggers" relationship, indicating a causal link rather than a direct database FK. The `IdempotencyKey` on `ServerReservation` is crucial here for handling retries.

---

### 5. Request Lifecycle Sequence Flow: Stripe Webhook Processing

This sequence diagram illustrates the end-to-end flow for processing a Stripe webhook, from its arrival to the final database persistence, including critical architectural components and defensive measures.

```mermaid
sequenceDiagram
    actor StripeGateway as Stripe Gateway
    participant Client as Webhook Receiver Service (API)
    participant RateLimiter as Rate Limiter
    participant JWTAuth as JWT Auth Middleware
    participant TenantContext as Tenant Context Middleware
    participant Controller as StripeWebhookController
    participant MediatR as MediatR
    participant Validation as FluentValidation (via Behavior)
    participant Handler as ProcessStripeWebhookCommandHandler
    participant EFCore as EF Core DbContext
    participant SQLDB as SQL Database

    StripeGateway->>Client: POST /api/v1/webhooks/stripe (Stripe Event Payload)
    Client->>RateLimiter: Check rate limit for IP/Tenant
    RateLimiter-->>Client: Allow / Deny (HTTP 429 if denied)
    Client->>JWTAuth: Authenticate & Authorize (if applicable, though webhooks often use shared secret)
    JWTAuth-->>Client: Valid Token (or HTTP 401/403)
    Client->>TenantContext: Resolve TenantId/CustomerId from JWT/Headers
    TenantContext-->>Client: TenantContext bound to request scope
    Client->>Controller: Invoke ProcessStripeWebhook endpoint
    Controller->>Controller: Verify Stripe Signature (StripeSignatureVerifier)
    Controller->>MediatR: Send ProcessStripeWebhookCommand(payload)
    MediatR->>Validation: Validate ProcessStripeWebhookCommand
    Validation-->>MediatR: Validation Result (HTTP 400 if invalid)
    MediatR->>Handler: Handle ProcessStripeWebhookCommand
    Handler->>EFCore: Begin Transaction
    Handler->>EFCore: Query ProcessedWebhook by WebhookId (Idempotency Check)
    EFCore->>SQLDB: SELECT * FROM ProcessedWebhooks WHERE WebhookId = @id
    SQLDB-->>EFCore: Existing Webhook / NULL
    alt Webhook Already Processed
        Handler-->>MediatR: Return success (idempotent skip)
    else New Webhook
        Handler->>Handler: Create/Update ServerReservation Aggregate (with IdempotencyKey)
        Handler->>EFCore: Add/Update ServerReservation (ensuring RowVersion for concurrency)
        Handler->>EFCore: Add ProcessedWebhook entity
        Handler->>EFCore: Add OutboxMessage(s) (e.g., ServerQuotaProvisionedEvent)
        EFCore->>SQLDB: INSERT/UPDATE ServerReservations, ProcessedWebhooks, OutboxMessages (Atomic Transaction)
        SQLDB-->>EFCore: Transaction Commit (or DbUpdateConcurrencyException -> HTTP 409)
        EFCore-->>Handler: Success
    end
    Handler-->>MediatR: Command Handled Successfully
    MediatR-->>Controller: Command Execution Complete
    Controller-->>Client: HTTP 200 OK
    Client-->>StripeGateway: HTTP 200 OK (acknowledges webhook receipt)

    Note over SQLDB: Optimistic Concurrency (RowVersion) prevents lost updates on ServerReservation.
    Note over Handler: Idempotent Aggregate with Transactional Outbox ensures atomic state changes and event persistence.
    Note over TenantContext, Handler: BOLA/IDOR protection via TenantId/CustomerId filtering in repository queries.
```