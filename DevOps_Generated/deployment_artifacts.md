As a Senior DevOps & Cloud Infrastructure Engineer, I've generated the production-ready deployment artifacts for the "Automated Stripe Webhook Invoicing with Idempotency & Concurrency-Safe Quota Reservation" project. These artifacts adhere to our stringent security policies, operational standards, and leverage lessons learned from past projects.

---

### **1. Dockerfile**

This multi-stage Dockerfile builds the .NET 8 application and creates a hardened runtime image. It enforces non-root execution, a key KUBESCAPE & PROWLER standard, and prepares the container for secure deployment.

```dockerfile
# Stage 1: Build the application
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /src

# Copy csproj and restore as distinct layers to leverage Docker cache
# This improves build times on subsequent changes to source code but not dependencies.
COPY ["src/StripeWebhookInvoicing.Api/StripeWebhookInvoicing.Api.csproj", "src/StripeWebhookInvoicing.Api/"]
COPY ["src/StripeWebhookInvoicing.Core/StripeWebhookInvoicing.Core.csproj", "src/StripeWebhookInvoicing.Core/"]
# Assuming other project references (e.g., data layer) are also in 'src'
# COPY ["src/StripeWebhookInvoicing.Data/StripeWebhookInvoicing.Data.csproj", "src/StripeWebhookInvoicing.Data/"]

RUN dotnet restore "src/StripeWebhookInvoicing.Api/StripeWebhookInvoicing.Api.csproj"

# Copy all remaining source code
COPY . .

# Publish the application
WORKDIR "/src/src/StripeWebhookInvoicing.Api"
RUN dotnet publish "StripeWebhookInvoicing.Api.csproj" -c $BUILD_CONFIGURATION -o /app/publish /p:UseAppHost=false

# Stage 2: Create the runtime image
FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS final
WORKDIR /app

# KUBESCAPE & PROWLER STANDARDS: Enforce container non-root execution
# Create a non-root user and group for the application.
# This minimizes privileges and mitigates potential privilege escalation.
RUN addgroup --system appgroup && adduser --system --ingroup appgroup appuser
USER appuser

# Copy published application from build stage
COPY --from=build /app/publish .

# Expose the port the application listens on.
