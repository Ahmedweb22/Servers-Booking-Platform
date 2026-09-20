# RTL & Bidirectional Styling Guidelines

**Feature:** Automated Stripe Webhook Invoicing with Idempotency & Concurrency-Safe Quota Reservation

## Directionality Rules
1. Always use logical CSS properties: `margin-inline-start`, `padding-inline-end`.
2. Use semantic `dir="rtl"` on root or container.
3. Mirror directional icons (arrows, chevrons) while keeping media controls un-mirrored.
4. Dates & times formatted via `Intl.DateTimeFormat` with client timezone.
