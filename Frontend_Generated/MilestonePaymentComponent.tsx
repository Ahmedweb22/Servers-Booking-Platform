As a Senior Frontend & Customer Experience Engineer, I will design and implement the "Server Quota Reservation" feature, adhering to all specified standards, policies, and defensive lessons learned. My focus will be on creating a robust, secure, and user-friendly booking wizard for customers to reserve server resources.

---

## Server Quota Reservation Wizard: Frontend Design & Implementation Plan

### 1. Feature Overview

The "Server Quota Reservation" wizard will allow customers to select server specifications (CPU cores, RAM, server spec code) and submit a request to reserve these resources. The frontend will ensure a smooth user experience, robust error handling, and strict adherence to security protocols, including idempotency and concurrency safety.

### 2. User Interface (UI) & User Experience (UX)

*   **Reservation Form:** A clear, intuitive form with:
    *   Dropdown/radio buttons for `ServerSpecCode` (e.g., "Standard Small", "High CPU").
    *   Number inputs or sliders for `CpuCores` and `RamGb`, with clear min/max values and validation messages.
    *   A prominent "Reserve Server" or "Book Quota" submit button.
*   **Loading Indicators:**
    *   The submit button will transform into a spinner (e.g., "Reserving...") and be disabled immediately upon click.
    *   A general loading spinner or skeleton loader might be shown for initial data fetching (if any, e.g., available server specs).
*   **Toast Notifications:** A global toast notification system will display:
    *   **Success:** "Server reserved successfully! Your reservation ID is [ID]."
    *   **Error:** Specific, actionable messages for API failures (e.g., "Invalid input: CPU Cores must be between 1 and 64.", "Access Denied.", "An unexpected error occurred.").
    *   **Rate Limit:** "Too many requests. Please wait {Retry-After} seconds before trying again."
    *   **Concurrency Conflict:** "A conflict occurred. Your changes could not be saved. Please reload the page and try again."
*   **Inline Form Validation:** Real-time feedback for input errors (e.g., required fields, out-of-range values) before submission.
*   **Post-Submission:** Display the `ServerReservationDto` details (ID, status, specs) to the user upon successful reservation.

### 3. State Management (Conceptual, e.g., React/Vue/Angular)

```typescript
interface ReservationFormData {
    serverSpecCode: string;
    cpuCores: number;
    ramGb: number;
}

interface FormErrors {
    serverSpecCode?: string;
    cpuCores?: string;
    ramGb?: string;
}

interface ToastMessage {
    id: string;
    message: string;
    type: 'success' | 'error' | 'info';
    duration?: number;
}

// Component State
const [formData, setFormData] = useState<ReservationFormData>({
    serverSpecCode: '',
    cpuCores: 1,
    ramGb: 1,
});
const [formErrors, setFormErrors] = useState<FormErrors>({});
const [isSubmitting, setIsSubmitting] = useState<boolean>(false); // Controls button/input disabled state
const [lastReservation, setLastReservation] = useState<ServerReservationDto | null>(null);
const [toasts, setToasts] = useState<ToastMessage[]>([]); // For managing toast notifications
```

### 4. Core Logic & Event Handling

#### 4.1. Form Submission (`handleSubmit` function)

This function will orchestrate the entire submission process, adhering to all specified standards.

1.  **Client-Side Validation:**
    *   Immediately validate `formData` against business rules (e.g., `cpuCores` between 1-64, `ramGb` between 1-256, `serverSpecCode` is selected).
    *   If validation fails, update `formErrors` state, display inline error messages, and show an "error" toast. Stop execution.

2.  **Rapid-Click & Double-Submit Defense:**
    *   Set `isSubmitting = true` immediately. This will disable the submit button and all form inputs (`disabled={isSubmitting}`).
    *   Display a loading spinner on the button.
    *   **Debounce:** Implement a 300ms debounce. If the user clicks again within this window, the previous timer is cleared, and a new one starts. This prevents accidental rapid submissions.

3.  **Idempotency Key Generation:**
    *   Generate a cryptographically secure UUID (e.g., `crypto.randomUUID()` in browsers, or `uuid` library) for the `X-Idempotency-Key` header. This key is unique per submission attempt.

4.  **API Call Preparation:**
    *   Construct the `CreateReservationRequest` payload: `{ serverSpecCode, cpuCores, ramGb }`.
    *   Retrieve `TenantId`, `CustomerId`, and `UserId` from the authenticated user's context (e.g., JWT claims, secure session storage). These are **critical** for multi-tenancy and authorization.
    *   Prepare HTTP headers:
        *   `Content-Type: application/json`
        *   `X-Tenant-ID`: [Retrieved Tenant ID]
        *   `X-Customer-ID`: [Retrieved Customer ID]
        *   `X-User-ID`: [Retrieved User ID]
        *   `X-Idempotency-Key`: [Generated UUID]

5.  **Execute API Request:**
    *   Send a `POST` request to the reservation endpoint (e.g., `/api/reservations`).

6.  **Response Handling:**

    *   **Success (HTTP 200/201):**
        *   Parse `ServerReservationDto` from the response.
        *   Set `lastReservation` state.
        *   Show "success" toast: "Server reserved successfully! Your reservation ID is {reservation.Id}."
        *   Clear the form fields.
        *   Set `isSubmitting = false`.

    *   **Rate Limit (HTTP 429):**
        *   Extract `Retry-After` header value.
        *   Show "error" toast: "Too many requests. Please wait {Retry-After} seconds before trying again."
        *   Set `isSubmitting = false`.

    *   **Concurrency Conflict (HTTP 409):**
        *   Show "error" toast: "A conflict occurred. Your changes could not be saved. Please reload the page and try again." (This handles `DbUpdateConcurrencyException` as per organizational memory).
        *   Set `isSubmitting = false`.

    *   **Authentication/Authorization (HTTP 401/403):**
        *   Show "error" toast: "Authentication failed or access denied. Please log in again."
        *   If 401, redirect the user to the login page.
        *   Set `isSubmitting = false`.

    *   **Bad Request (HTTP 400):**
        *   Parse error details from the response body.
        *   Show "error" toast with specific message (e.g., "Invalid input: Server specification is required.").
        *   Optionally, map API errors back to `formErrors` for inline display.
        *   Set `isSubmitting = false`.

    *   **Other Errors (HTTP 5xx, Network Errors):**
        *   Show generic "error" toast: "An unexpected error occurred. Please try again later."
        *   Log the error to a client-side error tracking service.
        *   Set `isSubmitting = false`.

7.  **`finally` Block:**
    *   Ensure `isSubmitting` is always reset to `false` to re-enable the button and inputs, regardless of success or failure.
    *   Clear the debounce timeout reference.

#### 4.2. Toast Notification System (`showToast` function)

```typescript
// Function to add a toast message
const showToast = (message: string, type: 'success' | 'error' | 'info', duration = 5000) => {
    const id = crypto.randomUUID();
    setToasts((prev) => [...prev, { id, message, type, duration }]);
    setTimeout(() => {
        setToasts((prev) => prev.filter((toast) => toast.id !== id));
    }, duration);
};
```

### 5. Security & Defensive Measures

1.  **Strict Authentication & Authorization (Standard 1, Policy):**
    *   **Client-Side:** Frontend will retrieve `TenantId`, `CustomerId`, `UserId` from a secure, authenticated context (e.g., `HttpOnly` cookie containing a JWT, or an in-memory token from an OIDC flow). **Never** store sensitive tokens in `localStorage`.
    *   **API Requests:** These IDs will be sent as `X-Tenant-ID`, `X-Customer-ID`, `X-User-ID` HTTP headers with *every* API request.
    *   **Server-Side Enforcement:** Rely entirely on the backend to enforce authorization (e.g., `TenantScopedEntity` and `[CRITICAL] (red_team): BOLA / IDOR Exploit Vector` policy). The frontend will *never* attempt to guess or bypass server-side access controls.
    *   **No Admin Data:** The client-side code will not contain any administrative data, internal secrets, or UI elements for admin operations unless explicitly authorized and served by the backend for a specific user role.

2.  **Rapid-Click & Double-Submit Defense (Standard 2, Policy):**
    *   