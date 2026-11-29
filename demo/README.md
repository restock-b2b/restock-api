# Demonstrating the API

A script for a 15–20 minute live demo. It follows one order through the whole platform, from a
distributor's first sign-up to the shop's last payment, then shows how the API protects itself.
There is no frontend yet, so the demo talks to the API directly. Every request is prepared in
[`restock-demo.http`](restock-demo.http); during the demo you click **Send Request** and explain
the response.

## Before the day

1. **Install the REST Client extension** for VS Code (`humao.rest-client`). Opening the repository
   suggests it. Visual Studio 2022+ and JetBrains Rider can run `.http` files too.
2. **Start the demo stack.** It is the normal stack in its own compose project
   (`restock-demo`), with an empty database, so it never touches your development data:

   ```powershell
   docker compose -p restock-demo -f docker-compose.yml -f demo/docker-compose.demo.yml up -d --build --wait
   ```

   | What                  | Where                                                  |
   |-----------------------|--------------------------------------------------------|
   | API                   | http://localhost:8081                                  |
   | Swagger UI            | http://localhost:8081/swagger                          |
   | Platform administrator| `admin@restock.demo` / `Demo-Admin-Pass-1`             |
   | Demo companies        | password `Demo-Pass-2026` (see the `.http` file)       |

   In this stack, email is written to the API log instead of being sent, and RS.ge is served by
   the simulator. Access tokens last 60 minutes instead of 15, so they don't expire mid-demo.
3. **Rehearse once, end to end**, then reset. The companies can only register once, so **reset
   before every run**:

   ```powershell
   docker compose -p restock-demo -f docker-compose.yml -f demo/docker-compose.demo.yml down -v
   docker compose -p restock-demo -f docker-compose.yml -f demo/docker-compose.demo.yml up -d --wait
   ```

   Wait until http://localhost:8081/health answers `Healthy` (about 10 seconds after `up`).

## On the day, five minutes before

- Reset the stack (above) and open `/health`.
- Open in tabs: `restock-demo.http`, Swagger UI, and a terminal for the log:
  `docker logs -f restock-demo-api-1`.
- Make the editor font larger; REST Client opens each response beside the requests.

## The script

Each part lists what to send and what to point at. The numbers in bold are what the response
shows on a fresh stack.

### 0. Introduction (1 min, Swagger UI)

Open http://localhost:8081/swagger. Point at:

- **120 endpoints in 18 groups**, each with a description, its parameters, and every possible
  response. All of it is generated from the code's documentation comments, so it stays current.
- Errors are uniform everywhere: RFC 7807 problem details with a stable `code`.

Then send **0.1**: `/health` checks the API, PostgreSQL and Redis.

### 1. A distributor joins (2 min)

| Step | Point at |
|------|----------|
| 1.1 register | **202 Accepted**: the company exists but is *pending*. In the log terminal, show the confirmation email with its link. |
| 1.2–1.3 | The administrator's approval queue: **Kartli Wholesale, status pending**. |
| 1.4 approve | The company becomes *active*. Nobody trades before a platform admin has checked them. |
| 1.5 login | The short-lived `accessToken` (a signed JWT) and `user`: roles and the **resolved permissions** the frontend uses to decide what to show. In the response headers, `Set-Cookie`: the refresh token is `HttpOnly; Secure; SameSite=Strict`, so page scripts can't read it and other sites can't send it. |

### 2. The distributor sets up a catalog (3 min)

| Step | Point at |
|------|----------|
| 2.1 category | Georgian name, automatic Latin slug: **"სასმელები" → `sasmelebi`**. |
| 2.3 product | Sold in cases of 12, minimum order 12. |
| 2.4 import | Bulk import as from Excel: **1 created, 1 failed**, with all three problems of the bad row listed by field. One bad row doesn't stop the rest. |
| 2.6 price tiers | Quantity breaks: **1.90 / 1.85 from 120 / 1.78 from 600** GEL. |
| 2.7 stock | **1,000** on hand, low-stock warning at 100. |
| 2.8 RS.ge | The distributor's RS.ge service user; credentials are encrypted at rest and never returned. |

### 3. A shop joins and partners (2 min)

| Step | Point at |
|------|----------|
| 3.4 catalog | **Empty**: a shop sees only distributors it has a partnership with. |
| 3.5 distributors | Kartli Wholesale, `partnershipStatus: null`. The shop asks to trade. |
| 3.6 approve | The distributor decides the terms for *this* shop: **5% discount, 30 days to pay, 5,000 GEL credit**. Every shop can have different terms. |

### 4. The shop orders (4 min)

| Step | Point at |
|------|----------|
| 4.1 search | Georgian full-text search by word prefix (`მინერ`). **listPrice 1.90, yourPrice 1.805**: the shop's own discount is already applied. |
| 4.2 product | All three tiers, with the shop's price for each. |
| 4.3 quote | 588 bottles reach the 120+ tier: **1.85 − 5% = net 1,033.41 + 18% VAT 186.01 = 1,219.42 GEL**. All money is exact decimal arithmetic, sent as strings. |
| 4.4 too few | **400 `cart.invalid_quantity`**: "The minimum order … is 12." |
| 4.6 checkout | **201, order RS-2026-000001, status placed, total 1,219.42**. Then **send 4.6 again**: same order number, no second order. That's the `Idempotency-Key`: a shop on bad mobile internet that retries never orders twice. |
| 4.7 stock | **588 reserved, 412 available**: the stock is held for the order but hasn't left yet. |
| 4.8 notifications | **"New order RS-2026-000001 from Vake Corner Market LLC"**, written in the same database transaction as the order, so it can't be lost or sent for an order that failed. |

What to say about checkout: in one transaction it locks the stock rows, picks a warehouse that
can supply everything, re-prices every line, checks the credit limit, and reserves the stock. Two
shops racing for the last bottles can't both get them; an integration test proves it.

### 5. Delivery and payment (4 min)

| Step | Point at |
|------|----------|
| 5.1 | The shop tries to confirm its own order: **403**. Only the seller can. |
| 5.2 confirm | Status *confirmed*. Each response lists `availableActions`, so a frontend knows which buttons to show. |
| 5.3–5.4 waybill | An RS.ge waybill: created, then activated. RS.ge assigns the **official waybill number**. Every exchange with RS.ge is stored with the waybill. |
| 5.5 shipped | The bottles leave the warehouse: **on hand 412, reserved 0**. |
| 5.6 delivered | **`dueDate` = today + 30 days**, from the shop's payment terms. |
| 5.7–5.9 payments | 500 → *partially_paid*; 5,000 → **409 "more than the 719.42 GEL still owed"**; 719.42 → *paid*. |
| 5.10 history | Every step, who made it, with notes. |
| 5.12 report | Sales per Georgian business day. |
| 5.13 audit | Every change: what, who, from which IP. |

### 6. Security (3 min)

| Step | Point at |
|------|----------|
| 6.1 | No token: **401**. |
| 6.2 | Bad input: **400 with every problem at once**, by field. |
| 6.3 | The shop asks for the distributor's product record: **404**. To another company, the data simply doesn't exist; the API doesn't even confirm it's there. Every query is scoped to the caller's company. |
| 6.4 | The shop's signed-in devices. |
| 6.5–6.6 | Sign out everywhere, then reuse the old token: **401 immediately**, not when it would have expired. |
| 6.7 | Send repeatedly: after the budget of 10 credential requests per minute, **429 Too Many Requests**. Passwords are hashed with BCrypt, and an account locks for 15 minutes after 5 wrong passwords. |

### 7. Close: quality and capacity (1–2 min, optional)

- **Tests**: `dotnet test` runs 92 unit and 83 integration tests, the integration tests against
  a real PostgreSQL. Architecture rules are tests too: they fail if a layer references one it
  must not.
- **Load test**: [loadtest/README.md](../loadtest/README.md). Show
  `loadtest/results/shoppers-report.html` if you ran it, and the capacity found on limited
  hardware.

## Questions you may get

| Question | Where the answer is |
|----------|---------------------|
| Two shops order the last stock at once? | Row locks in checkout; test `Two_shops_racing_for_the_last_stock_cannot_both_get_it`. |
| What if the network drops during checkout? | The Idempotency-Key (4.6 sent twice). |
| Why is RS.ge simulated? | The real SOAP client needs test access from RS.ge (stage 5). The simulator follows the real lifecycle, so everything around it is built and tested. See *Simulators* in the main README. |
| How do you stop one company seeing another's data? | Every query filters by the company in the token; 6.3. |
| What does a stolen refresh token give an attacker? | Refresh tokens rotate on every use; replaying an old one revokes the whole session. |
| How does it scale? | Stateless API, so more instances behind a load balancer; Redis caches the catalog per shop. Measured numbers in the load test. |
| Why no repository layer / MediatR? | "Architecture" in the main README. |

## If something goes wrong

| Symptom | Fix |
|---------|-----|
| 409 `auth.email_taken` on 1.1 or 3.1 | The stack wasn't reset. Reset it, or continue from 1.2: the companies exist. |
| 401 on a step that worked before | The token is from an earlier run or a reset. Re-send the login steps (1.2, 1.5, 3.3). |
| 429 on a login | The per-minute credential budget is spent (6.7, or many rehearsals). Wait one minute. |
| Connection refused | The API is still starting; wait for `/health`. |
| Anything else | `docker logs restock-demo-api-1`. Unexpected errors are logged there; the `traceId` in the response identifies the request. |
