# Rezerv Payment

A Singapore checkout demo using 2C2P Sandbox v4.3 and SGD. Choose a customer
and product, pay on the hosted page or use a saved card, then view the result
recorded by the API. Use synthetic customers and sandbox test cards only.

## Run locally

Install Docker Desktop with Compose v2, the .NET 8 SDK and Node.js 22 with npm.
Start Docker Desktop. Open each PowerShell terminal at the repository root.
Compose runs MySQL 8 and Redis 7.4. The API and Next.js run on the host.

### 1. Configure a new checkout of the repository

```powershell
if (!(Test-Path .env)) { Copy-Item .env.example .env }
$settings = 'backend/src/RezervPayment.API/appsettings.Development.json'
if (!(Test-Path $settings)) { Copy-Item backend/TwoC2P.example.json $settings }
```

- For a new database, set distinct random values for `MYSQL_PASSWORD` and
  `MYSQL_ROOT_PASSWORD` in `.env`. Use plain unquoted values, for example random
  hexadecimal strings. Keep existing credentials for initialized MySQL volumes.
- In the local settings file, set `TwoC2P.SecretKey` for the Singapore demo
  merchant `JT01` using the [2C2P sandbox guide](https://developer.2c2p.com/docs/sandbox).
  Keep both local files out of Git. The API also accepts `TwoC2P__SecretKey`.
- Keep `FrontendReturnUrl` at `http://localhost:3000/payment/result`.
  The example `BackendReturnUrl` points to loopback. For webhook testing,
  configure a public HTTPS callback as described under **Verify a sandbox webhook**
  before creating the order.

### 2. Start the database, cache and API in terminal A

```powershell
docker compose up -d --wait
docker compose ps
Set-Location backend
dotnet build RezervPayment.sln
dotnet run --project src/RezervPayment.API --launch-profile Local
```

The Local profile enables Development migrations. Wait for [health](http://127.0.0.1:5180/health)
to return HTTP 200 before running tests. HTTP 503 means a dependency is unavailable.
Inspect the endpoints in [Swagger UI](http://127.0.0.1:5180/swagger/index.html).
Keep terminal A running.

### 3. Start the checkout in terminal B

```powershell
Set-Location frontend
npm.cmd ci
npm.cmd run build
npm.cmd start
```

Open [Checkout](http://localhost:3000). For development, use `npm.cmd run dev`
instead of the build and start commands. Keep the same browser hostname for the return.
To stop, press Ctrl+C in each server terminal and run `docker compose stop`
from the root. Named volumes retain data.

## Architecture

| Directory | Responsibility |
| --- | --- |
| `frontend/app` | Next.js 16, React 19 and Tailwind CSS checkout, payment return handler and receipt |
| `backend/src/RezervPayment.API` | HTTP routes, validation, Swagger, dependency registration and startup |
| `backend/src/RezervPayment.Application` | Checkout orchestration, idempotency, inquiry and provider interfaces |
| `backend/src/RezervPayment.Domain` | Customers, products, transactions, cards and payment enums |
| `backend/src/RezervPayment.Infrastructure` | EF Core, MySQL, Redis, typed HTTP client and 2C2P JWT verification |
| `backend/tests` and `frontend/tests` | Unit, integration and browser checks |

```mermaid
flowchart LR
    Browser --> Next[Next.js]
    Next --> API[ASP.NET Core API]
    API --> MySQL[(MySQL)]
    API --> Redis[(Redis)]
    API -->|Token, payment, inquiry| Gateway[2C2P Sandbox]
    Browser -->|Hosted checkout or 3DS| Gateway
    Gateway -->|Browser return| Next
    Gateway -->|Signed notification via HTTPS| API
```

The API reads the application password from the root `.env` in development.
Connection overrides are `MYSQL_PASSWORD`, `ConnectionStrings__MySql` and
`ConnectionStrings__Redis`. Default ports are 3306 and 6379.

## Payment flows

| Selection | What happens |
| --- | --- |
| One-time, new payment method | The API creates a payment token without restricting the hosted payment channels. The browser follows the returned URL. |
| Recurring, new card | The API requests card payment with tokenization. Select **Save card for future payment** on 2C2P. A verified success with a token and masked number can populate the customer's saved cards. |
| Saved card | The API validates ownership, retrieves the token and requests a token-only card payment. Do Payment uses plain JSON. Code 1001 requires a redirect and inquiry on return. Code 2000 triggers immediate inquiry. |

Recurring means one checkout with the option to save a card. There is no
monthly billing job. The API takes the amount and currency from the product.
The browser submits IDs only. A browser return cannot confirm payment.

## Database

On local Development startup the API applies pending EF Core migrations.
InitialPaymentSchema creates customer, product, transaction and customer_card,
and seeds three demo customers and four SGD products once via migration.
Before running integration tests on a fresh database, start the API once.
Other environments require an explicit database update before starting the API.
Use UTC timestamps and store only provider tokens and masked card numbers.
Invoice numbers and idempotency keys have independent unique indexes.
Token uniqueness is scoped to each customer. Foreign keys restrict deletion.

### Schema and column choices

| Table | Columns | Purpose |
| --- | --- | --- |
| `customer` | `id`, `first_name`, `last_name`, `email` | Seeded identities for the checkout selector. |
| `product` | `id`, `name`, `description`, `price`, `currency`, `payment_type` | The server selects the SGD price and determines whether to request card tokenization. |
| `transaction` | `id`, `customer_id`, `product_id` | Internal primary key and foreign keys to the buyer and product. |
| `transaction` | `invoice_no`, `idempotency_key` | Unique provider reference for inquiry and a separate unique client purchase identifier for retries. |
| `transaction` | `amount`, `currency` | Price snapshot used to verify notifications even after catalog changes. Money uses DECIMAL(12,2). |
| `transaction` | `status`, `resp_code`, `resp_desc` | Live payment state and provider response used for the receipt. Only Pending rows accept status transitions. |
| `transaction` | `payment_channel`, `masked_card_no`, `provider_ref` | Provider channel, display-safe account and reference for reconciliation. |
| `transaction` | `created_at`, `paid_at` | UTC reservation time and first successful confirmation time. |
| `customer_card` | `id`, `customer_id`, `customer_token`, `masked_card_no`, `created_at` | The browser selects an ID. The server checks ownership and uses the token. Only masked digits are displayed. |

The following transaction columns extend the minimum assessment schema.

| Additional column | Why it exists |
| --- | --- |
| `customer_card_id` | Original saved-card selection, null for a new method. Detects reuse of a key with a different card. |
| `payment_token` | Server-side 2C2P payment session returned during initiation. This differs from the reusable customer token. |
| `redirect_url` | Stores the original hosted or 3DS destination for idempotent replay. Direct payments can have no redirect. |
| `checkout_status` | Snapshot of the checkout response. A null snapshot identifies an interrupted or active request. Receipt polling reads the live status. |
| `card_claimed` | A single atomic claim per invoice prevents a later conflicting token from creating a second saved card. |

Migration `ClaimInvoiceCard` starts new invoices with the flag cleared.
It marks pre-existing successful invoices as claimed because historical rows
cannot reliably identify which token was previously saved. This intentionally
blocks late card additions on those older successes. Apply the migration while
older API instances are drained. For new invoices a verified success without
a token leaves the claim available. A later success may supply a token if the
stored reference and masked account match when present. The claim and card
upsert commit together. The customer/token unique index also deduplicates
the same token across invoices.

## Checkout lookups

Try these GET requests in /swagger. The local API binds to http://127.0.0.1:5180.

| Path | Response | Redis TTL |
| --- | --- | --- |
| /api/customers | Customer IDs, names and email addresses | 10 minutes |
| /api/products | Product details, SGD prices and OneTime or Recurring | 10 minutes |
| /api/customers/1/cards | Card IDs and masked numbers only | 5 minutes |

Use a positive customer ID. A customer with no saved cards returns 200 and [].
An invalid ID returns 400 and an unknown customer returns 404.

Redis keys start with rezerv:lookup:v1:. Cache misses use projected MySQL queries.
The seeded catalog changes rarely. Card lists expire sooner to limit stale reads.
SaveChangesAsync invalidates affected keys after a successful implicit commit.
A unique marker prevents a concurrent stale read from refilling the cache.
For explicit transactions, invalidate again after commit. Direct SQL and synchronous
writes bypass this hook. If invalidation fails, a cached list may stay stale until expiry.
Read failures fall back to MySQL. Never use this cache to authorize charges or to
read transaction status. The integration suite uses the local Compose database and
temporarily adds and removes one synthetic masked card.

## 2C2P sandbox provider (v4.3)

From `backend` in a separate terminal, run the optional live check with the Local launch profile.

```powershell
dotnet run --project src/RezervPayment.API -- --sandbox-check --probe-inquiry
```

This command requests two new test tokens, prints only redirect hosts and checks
an unpaid invoice. It does not submit card details, charge a card or write to MySQL.
Code 0000 on token creation leaves the payment pending. Inquiry 2002 means the
provider has no transaction to confirm. Treat this as unconfirmed and do not
automatically resubmit a charge. The standard tests use a simulated provider.

## Checkout and callbacks

Run docker compose up -d --wait from the repository root. Start the local API
as described above to migrate the database before testing. Open /swagger.
Use a new UUID for each distinct purchase and preserve it through refresh or transport retries.

```powershell
$base = 'http://127.0.0.1:5180/api'
$key = [guid]::NewGuid().ToString()
$headers = @{ 'Idempotency-Key' = $key }
$body = @{ customerId = 1; productId = 1 } | ConvertTo-Json
$checkout = Invoke-RestMethod "$base/checkout" -Method Post -Headers $headers -ContentType application/json -Body $body
$invoice = $checkout.invoiceNo
Invoke-RestMethod "$base/transactions/$invoice"
```

Use product 3 for recurring. With a saved customerCardId, only a card belonging to
the selected customer will be used. Redirect the browser only when redirectUrl is present.
After a 3DS return call POST /api/transactions/{invoiceNo}/inquiry. The frontend
must use GET /api/transactions/{invoiceNo} to poll the database. This GET is never cached.
Use inquiry for a missing callback or an uncertain provider result. Never submit a new
purchase merely because the connection timed out. A confirmed decline allows a new UUID.

### Verify a sandbox webhook

1. Use a restricted HTTPS reverse proxy or tunnel that forwards only
   `POST /api/payments/2c2p/notification` to the API on port 5180. Keep
   Swagger, checkout, inquiry and customer routes private. Disable body logging.
2. Set `TwoC2P.BackendReturnUrl` in the local development settings to
   `https://YOUR-HOST/api/payments/2c2p/notification` or set
   `TwoC2P__BackendReturnUrl` in terminal A. Restart the API and begin a new checkout.
   Repeat this step whenever a temporary tunnel URL changes.
3. Complete a sandbox payment. Stay on the gateway confirmation screen.
   Check the proxy or API access log for a notification POST with HTTP 200.
   Query the invoice using the transaction GET in Swagger before returning to
   the store. Verify the expected final status and check that no inquiry
   occurred first. A successful receipt alone cannot establish webhook delivery.
4. Return to the store and compare the invoice and amount. Stop the tunnel
   when testing is complete. Keep secrets, tokens and full redirect URLs out of screenshots.

### Safety and limits

A Redis lease per UUID expires after 105 seconds. Only its owner can release it.
On lock contention the caller receives 409. MySQL independently enforces a unique
idempotency key and invoice. Even if Redis is unavailable or the lease expires,
only the successful insert can start a payment. The transaction is committed before
any provider call. Different purchase details with the same key return 409.
customer_card_id records the selection. checkout_status and redirect_url preserve
the original response separately from live status. payment_token stays server-side.
Treat stored redirects and tokens as sensitive. Do not log them or commit credentials.

An interrupted provider call returns Pending and never automatically repeats the charge.

### Interrupted checkout and in-progress payments

1. Retry the exact request with its original UUID. Changed customer, product or
   card selections return HTTP 409. When a snapshot exists, replay it unchanged.
2. If the snapshot is missing, the first 105 seconds are reserved for the
   original worker. Retry after that window if HTTP 409 persists.
3. Under the checkout lock, re-read the reservation. For an unresolved invoice,
   issue Payment Inquiry only. A terminal result already stored by a webhook
   is reused. A conditional write fills only a missing response snapshot.
4. If confirmation is unavailable or inquiry returns 2002, return the original
   invoice as Pending. The result page continues polling and requesting inquiry.
   A crash before provider submission may leave no provider record. In that
   case an operator must reconcile the invoice before authorizing another
   purchase. No automatic resubmission or invented redirect is safe.

Code 2001 keeps the transaction Pending during token creation, Do Payment,
verified inquiry or notification. On a direct 2001 the result page initiates
inquiry. A subsequent verified success or decline can settle the invoice.
A late 2001 cannot change a final state.

Notifications require verified signatures and matching merchant, invoice, amount and SGD.
A conditional Pending update protects final states. Card token upserts share the same
transaction and card cache invalidation happens after commit.

## Browser returns

The app proxies the checkout,
catalog and transaction endpoints to http://127.0.0.1:5180. Set REZERV_API_URL
before building if the backend is elsewhere. No merchant credentials belong in Next.js.

Use http://localhost:3000/payment/result as the local frontend return URL.
The GET/POST handler forwards only the invoice to /result. Status comes from the
backend. Pending transactions poll every three seconds with periodic inquiry.
A saved-card return also triggers inquiry. The tab keeps the active checkout key
in sessionStorage until a terminal result or a different purchase. Use one tab per
purchase. Failed payments can be retried with the same customer and product selected.

## Automated checks

Use a disposable development database with the seeded records. Start the API
once to apply migrations. Keep both servers running and install Chrome for the
browser suite. In terminal C, start at the repository root.

```powershell
dotnet test backend/RezervPayment.sln
Set-Location frontend
npm.cmd run typecheck
npm.cmd run test:browser
```

- Backend integration tests use real local MySQL and Redis. Checkout tests
  start a temporary loopback HTTP server and substitute a simulated gateway.
  The concurrency test sends ten requests with one key and checks that only
  one transaction and one payment initiation occur. Tests create and remove
  synthetic records.
- The browser suite loads the real catalog and mocks checkout, cards and
  transaction responses. It covers double submission, refresh, retry, saved-card
  selection, polling, mobile layout and the POST return. It does not charge a card.

The backend suite also simulates a restart from persisted reservations, a
missing provider record followed by confirmation, a webhook that arrived first,
concurrent conflicting tokens, a lost lease and an unreachable Redis endpoint.
Redis outage testing uses a separate loopback endpoint and leaves Compose running.

Swagger includes Problem Details examples for 400, 404, 409 and 502 where
applicable. Notification HTTP 200 and health HTTP 503 have empty bodies.

## Manual sandbox acceptance checks

Use the Singapore sandbox test accounts. Record the invoice and observed
database status for each run. Never enter a real card.

| Scenario | Expected evidence |
| --- | --- |
| Gym Day Pass, new card | A successful SGD 10 receipt with the matching invoice, payment method and masked number |
| Monthly Membership, new card | An SGD 50 checkout with a save-card option. After success, reselect the same customer and verify the saved card appears once |
| Saved card | Select the saved card for another purchase. Verify the receipt and check that another customer cannot select that card |
| Saved card + recurring | After saving a test card, select the same customer, Monthly Membership and the masked card. Submit once. Expect SGD 50, a new invoice, successful inquiry and no additional saved card. |
| Decline and retry | A failed receipt shows the reason. Return to checkout with the original selections and retry using a new invoice and key |
| 3DS, when challenged | Complete the challenge, return to the app and verify inquiry and the final database status |
| Webhook | Repeat the notification check above for both success and decline |

## Troubleshooting

| Symptom | Check |
| --- | --- |
| API unavailable | Check terminal A for startup errors and verify port 5180 is free before starting the API |
| Health returns 503 | Run `docker compose ps`. Check database credentials against the existing volume and verify Redis is healthy |
| Missing tables in tests | Start the API with the Local profile and wait for migrations to finish |
| Payment stays pending | Check the callback URL used when the order was created. Look up the original invoice before attempting any new purchase |
| Checkout returns 409 | Keep the same key and request body for a transport retry. If the conflict persists, reconcile the original invoice |

## Assumptions, trade-offs and future work

This assessment uses a shared sandbox merchant and a customer selector.
Authentication, refunds and scheduled renewals are outside the demo scope.
The customer selector is unsuitable for a public deployment.

- **Recovery operations.** Recovery runs on a same-key retry. A future worker
  could alert operators to abandoned invoices without charging customers again.
- **Reproducibility.** Run the suite against a fresh database in CI and keep
  live sandbox checks separate from simulated tests.
