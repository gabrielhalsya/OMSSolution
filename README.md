# Order Management System (OMS) Enterprise Solution

A production-ready prototype solution for an **Order Management System (OMS)** architected with **.NET 8/10, C#, ASP.NET Core REST API, Blazor Interactive Server, Tailwind CSS, PostgreSQL, and Redis**.

This system is engineered specifically to eliminate **inventory race conditions, double-submission anomalies, and state machine integrity violations** under high concurrent write loads.

---

## 1. Architectural Decision Record (ADR)

### ADR 1: Database Engine — PostgreSQL
* **Decision**: Adopt PostgreSQL 16 as the primary relational database with `Npgsql.EntityFrameworkCore.PostgreSQL`.
* **Justification**:
  1. **Row-Level Locking**: Native support for `SELECT ... FOR UPDATE` row-level pessimistic locks.
  2. **Storage-Level Atomic Operations**: High-throughput atomic conditional SQL updates (`UPDATE ... WHERE "StockQuantity" >= @qty`) executed with ACID guarantees.
  3. **Optimistic Concurrency via `xmin`**: PostgreSQL automatically tracks transaction IDs per row in the hidden `xmin` system column. EF Core maps this column via `.IsRowVersion()`, providing zero-overhead optimistic concurrency control without manual timestamp/version increment triggers.

### ADR 2: Distributed Cache & Locking — Redis & RedLock
* **Decision**: Deploy Redis 7 paired with `StackExchange.Redis` and `RedLock.net`.
* **Justification**:
  1. **Sub-Millisecond Idempotency Store**: Redis serves as a fast key-value store caching request state (`Processing`, `Completed`, `Failed`) and serialized RFC 7807 payloads with configurable TTLs (e.g., 24 hours).
  2. **Distributed Mutual Exclusion (RedLock Algorithm)**: Guarantees that simultaneous requests with the exact same `Idempotency-Key` arriving at distinct API worker nodes within the same millisecond are serialized or rejected immediately.

### ADR 3: Solution Architecture — Clean Architecture
* **Decision**: Decompose the system into four concentric Clean Architecture layers:
  * `Oms.Domain`: Enterprise entities (`Order`, `Product`, `User`), domain exceptions, state machine transition rules, repository interfaces. Zero external infrastructure dependencies.
  * `Oms.Application`: Use cases, CQRS services, DTOs, FluentValidation validators, idempotency & lock abstractions.
  * `Oms.Infrastructure`: EF Core `OmsDbContext`, PostgreSQL repositories, RedLock distributed locking, Redis caching, BCrypt hashing, JWT token generation.
  * `Oms.Api`: REST controllers, Serilog structured logging, `X-Correlation-ID` middleware, RFC 7807 global exception handling, Swagger OpenAPI with JWT Bearer auth.

### ADR 4: Frontend Framework — Blazor Web App & Tailwind CSS RCL
* **Decision**: Blazor Interactive Server consuming a standalone **Razor Class Library (RCL)** `Oms.UI.Components` styled exclusively with **Tailwind CSS** (zero Bootstrap).
* **Justification**:
  * Clean component reuse: `DataTable<T>`, `ModalDialog`, `StatusChip`, `StockIndicator`, `ActionButton`, `AlertBadge`.
  * Type-safe C# data binding across the entire stack.
  * Role-Based Access Control (RBAC) enforced seamlessly in the UI via `<AuthorizeView Roles="Admin">` and cascading authentication state.

---

## 2. High-Concurrency & Idempotency Strategies

```
                            [ Incoming Client Request ]
                                         │
                                [ Correlation ID ]
                                         │
                          ┌──────────────┴──────────────┐
                          │  Idempotency-Key Present?   │
                          └──────────────┬──────────────┘
                                         │ Yes
                      [ Try Acquire Redis Distributed Lock ]
                                         │
                 ┌───────────────────────┴───────────────────────┐
                 │ Lock Acquired?                                │
                 ├───────────────────────────────┬───────────────┤
                 │ No (Concurrent In-Flight)     │ Yes
                 ▼                               ▼
     [ 409 Conflict: Processing ]    [ Check Redis Idempotency Store ]
                                                 │
                                 ┌───────────────┴───────────────┐
                                 │ Already Completed?            │
                                 ├───────────────┬───────────────┤
                                 │ Yes           │ No
                                 ▼               ▼
                       [ Return Cached 201 ] [ Begin DB Transaction ]
                                                         │
                                             [ Atomic Stock Deduction ]
                                                         │
                                             [ Save Order & Commit ]
                                                         │
                                             [ Save Result to Redis ]
                                                         │
                                             [ Release RedLock ]
                                                         │
                                                [ Return 201 Created ]
```

### Scenario A: Concurrent Stock Deduction (Never Drops Below 0)
* **Problem**: 20 customers attempt to buy 10 units simultaneously from an inventory of only 15 units.
* **Mechanism**:
  1. We execute an atomic SQL conditional decrement directly against PostgreSQL:
     ```sql
     UPDATE "Products"
     SET "StockQuantity" = "StockQuantity" - @qty, "UpdatedAtUtc" = @now
     WHERE "Id" = @id AND "StockQuantity" >= @qty;
     ```
  2. If the update statement returns `0 rows affected`, the stock is insufficient or the product was not found.
  3. Product IDs are always sorted beforehand to prevent database deadlocks across multi-item orders.
  4. Any previously deducted items in a multi-item batch are automatically compensated if any subsequent item fails.
* **Guarantee**: Stock never drops below 0 under any level of parallel concurrency.

### Scenario B: Concurrent Order Status Update (Optimistic Concurrency)
* **Problem**: Two administrators view an order in `Pending` status. Admin A clicks "Confirm" at the same instant Admin B clicks "Cancel".
* **Mechanism**:
  1. EF Core entity maps PostgreSQL's native `xmin` system column to `uint Version` using `.IsRowVersion()`.
  2. The first transaction succeeds and changes the row's `xmin` transaction ID in PostgreSQL.
  3. The second transaction attempts to commit with the stale `xmin` token, triggering `DbUpdateConcurrencyException`.
  4. The API middleware catches the concurrency failure and returns an **RFC 7807 409 Conflict**, preventing contradictory status updates.

### Scenario C: Idempotent Order Creation Under Race Conditions
* **Problem**: A network lag causes a client or payment gateway to send duplicate POST requests with the identical `Idempotency-Key` at the exact same millisecond.
* **Mechanism**:
  1. The API acquires a distributed lock via RedLock.net keyed on `lock:order:idempotency:{key}`.
  2. The duplicate request cannot acquire the lock while the first is in progress and immediately receives a **409 Conflict** (`IDEMPOTENCY_CONFLICT`).
  3. Once the first request completes, its serialized response is stored in Redis with a 24-hour TTL.
  4. Subsequent duplicate requests find the completed record and return the cached `OrderResponseDto` with HTTP 201/200 without deducting inventory stock a second time.

---

## 3. Identification & Mitigation of Additional Race Conditions

### Race Condition 1: Concurrent "Cancel" vs. "Ship" (State Transition Collision)
* **Vulnerability**: An order is in `Confirmed` status. The customer triggers `POST /api/orders/{id}/cancel` while an admin simultaneously triggers `PATCH /api/orders/{id}/status` to `Shipped`. If both requests read `Confirmed` and commit simultaneously without concurrency tokens, the warehouse ships the goods while the customer's payment and stock are refunded!
* **Mitigation**:
  1. The order state machine enforces that `Shipped` orders cannot be cancelled (`CanTransitionTo(Cancelled)` returns `false`).
  2. When both operations execute concurrently, both update the `Order` entity within their respective database transactions.
  3. Because both orders carry the same optimistic concurrency token (`xmin`), only one transaction commits. The losing transaction throws `DbUpdateConcurrencyException`, triggering an immediate rollback of the inventory refund or status change.

### Race Condition 2: Double Inventory Refund during Duplicate Cancellation Attempts
* **Vulnerability**: A user rapidly double-clicks the "Cancel Order" button or network retries re-issue cancellation. In an unhardened system, both requests read `Pending`, execute `product.RestoreStock(quantity)`, and increase product stock twice.
* **Mitigation**:
  1. In `Order.Cancel()`, the state transition strictly checks `Status != OrderStatus.Pending && Status != OrderStatus.Confirmed`.
  2. When the first request executes, it sets the status to `Cancelled` and saves the order.
  3. The second cancellation attempt encounters `Status == OrderStatus.Cancelled`, causing `CanTransitionTo(Cancelled)` to evaluate to `false` and throwing `InvalidOrderStateTransitionException` (422 Unprocessable Entity) before any stock restoration can occur.
  4. If both cancel requests arrive inside the same millisecond window, the database optimistic concurrency token (`xmin`) rejects the second transaction with a 409 Conflict, rolling back any inventory restoration.

---

## 4. State Machine Transition Table

| Current Status | Allowed Target Statuses | Terminal? | Notes |
| :--- | :--- | :---: | :--- |
| **Pending** | `Confirmed`, `Cancelled` | No | Initial state upon creation. Stock is deducted immediately. |
| **Confirmed** | `Shipped`, `Cancelled` | No | Stock restored if cancelled. |
| **Shipped** | `Delivered` | No | Order is in transit. Cancellation is strictly prohibited. |
| **Delivered** | *None* | **Yes** | Fulfillment complete. Status is immutable. |
| **Cancelled** | *None* | **Yes** | Order revoked. Inventory restored. Status is immutable. |

---

## 5. Pre-Seeded Accounts & Test Credentials

The database seeds automatically on startup with the following accounts:

| Role | Email | Password | Purpose |
| :--- | :--- | :--- | :--- |
| **Administrator** | `admin@oms.com` | `Admin123!` | Access to Admin Dashboard, State Machine Patching, Stock Controls |
| **Customer** | `customer@oms.com` | `Customer123!` | Access to Storefront, Cart, Checkout, and Order History |

---

## 6. How to Run the Solution

### Option A: Using Docker Compose (Recommended)
Orchestrates PostgreSQL, Redis, REST API, and Blazor Web App in containers.

```bash
# Navigate to the solution folder
cd OmsSolution

# Build and start all 4 services
docker-compose up --build
```

#### Running Endpoints:
* **Swagger / REST API**: [http://localhost:5000/swagger](http://localhost:5000/swagger)
* **Blazor UI Web App**: [http://localhost:5001](http://localhost:5001)
* **PostgreSQL Database**: `localhost:5432` (`oms_db` / `postgres` / `postgres`)
* **Redis Cache**: `localhost:6379`

---

### Option B: Running Locally via .NET CLI

Ensure .NET 8 or .NET 10 SDK is installed.

```bash
# Navigate to OmsSolution root
cd OmsSolution

# 1. Start background PostgreSQL & Redis (e.g. via Docker)
docker run -d --name oms-postgres -p 5432:5432 -e POSTGRES_DB=oms_db -e POSTGRES_PASSWORD=postgres postgres:16-alpine
docker run -d --name oms-redis -p 6379:6379 redis:7-alpine

# 2. Run the REST API (Terminal 1)
dotnet run --project src/Oms.Api

# 3. Run the Blazor Web App (Terminal 2)
dotnet run --project src/Oms.UI.Web
```

---

### Option C: Running the Automated Test Suite

The test suite contains 17 automated tests, including the **mandatory 15-thread parallel concurrency test** using `Task.WhenAll`.

```bash
cd OmsSolution
dotnet test tests/Oms.Tests --logger "console;verbosity=detailed"
```

#### Test Suite Breakdown:
1. `ScenarioA_ParallelOrders_ExactlyOneSucceeds_StockNeverNegative`:
   * Simulates 15 parallel threads ordering 10 units each from initial stock = 15.
   * Asserts exactly 1 succeeds (201 Created), remaining 14 fail (422 Insufficient Stock), and ending stock equals 5 (never negative).
2. `ScenarioC_DualRequestsWithSameIdempotencyKey_ReturnsSameOrder_NoDoubleDeduction`:
   * Dual requests with matching `Idempotency-Key` headers return identical Order ID with stock deducted only once.
3. `CreateOrder_WithoutIdempotencyKey_Returns400BadRequest`:
   * Enforces mandatory `Idempotency-Key` header requirement.
4. `DomainStateMachine_ValidatesTransitionsStrictly`:
   * Evaluates all legal and illegal permutations across order states.
5. `Api_InvalidStatusTransition_Returns422UnprocessableEntity`:
   * Asserts illegal jump (e.g., `Pending` directly to `Delivered`) produces RFC 7807 422 error with code `INVALID_STATE_TRANSITION`.
6. `CancelOrder_RestoresInventoryStock_AndRejectsDoubleCancellation`:
   * Verifies automatic stock restoration and rejection of double-cancellation attempts.

---

## 7. REST API Endpoints Specification

| Method | Endpoint | Authorization | Description |
| :--- | :--- | :--- | :--- |
| `POST` | `/api/auth/register` | Anonymous | Register a new User (Admin or Customer) |
| `POST` | `/api/auth/login` | Anonymous | Authenticate and obtain JWT Bearer Token |
| `GET` | `/api/auth/me` | Bearer | Inspect current user token claims |
| `GET` | `/api/products` | Anonymous | List product catalog with live stock counts |
| `GET` | `/api/products/{id}` | Anonymous | Retrieve single product details |
| `POST` | `/api/products` | Admin | Create a new product |
| `PUT` | `/api/products/{id}/stock` | Admin | Adjust product inventory stock |
| `POST` | `/api/orders` | Customer / Admin | Place order with `Idempotency-Key` header |
| `GET` | `/api/orders/{id}` | Customer / Admin | Get order details (Customer isolated) |
| `GET` | `/api/orders` | Customer / Admin | Paginated list with status & date filters |
| `PATCH`| `/api/orders/{id}/status` | Admin | Advance order status strictly per state machine |
| `POST` | `/api/orders/{id}/cancel` | Customer / Admin | Cancel order and automatically restore inventory |

---

## 8. Frontend Pages & Workflows

1. **Customer Storefront (`/`)**: Product catalog grid with live inventory badges, unit prices, and "Add to Cart" controls.
2. **Checkout (`/cart`)**: Interactive cart review, automatic `Idempotency-Key` generation, shipping destination input, and atomic order placement.
3. **My Orders (`/my-orders`)**: Historical and active order tracking with line items and customer self-cancellation.
4. **Admin Orders Dashboard (`/admin/orders`)**: State machine transition buttons (Confirm, Ship, Deliver, Cancel) with visual concurrency tokens.
5. **Admin Inventory (`/admin/inventory`)**: Product stock adjustment modal with real-time feedback.
6. **Authentication (`/login`, `/register`)**: Quick demo credential buttons (`⚡ Admin User`, `⚡ Customer User`).
