# Load testing

Measures how many people the API serves at once on a fixed amount of hardware. It uses
[k6](https://k6.io), run from its Docker image, so nothing needs to be installed.

## What it does

1. **A separate, resource-limited stack.** `docker-compose.loadtest.yml` starts the normal stack
   as its own compose project (`restock-load`), with empty volumes and CPU and memory limits. It
   never touches the development database. The defaults model one small server:

   | Service  | CPUs | Memory | Override with                          |
   |----------|------|--------|----------------------------------------|
   | API      | 1    | 512 MB | `LOAD_API_CPUS`, `LOAD_API_MEMORY`     |
   | Postgres | 1    | 1 GB   | `LOAD_DB_CPUS`, `LOAD_DB_MEMORY`       |
   | Redis    | 0.25 | 256 MB | `LOAD_REDIS_CPUS`, `LOAD_REDIS_MEMORY` |
   | RustFS   | 0.25 | 256 MB | `LOAD_RUSTFS_CPUS`, `LOAD_RUSTFS_MEMORY` |

   The stack runs as `Production`. It does not send email, and it lifts the per-IP rate limits,
   because k6 sends everything from one address.

2. **Seeding through the public API.** `setup()` in `restock.js` creates one distributor with
   200 priced and stocked products, and 200 approved retailers. Each retailer has a partnership
   and a delivery address. On the default limits this takes a few minutes, mostly password hashing.

3. **One scenario per load level.** Each level runs a fixed number of *shoppers* (virtual users)
   for two minutes. A shopper repeats a visit like a real buyer's, pausing about 3 seconds
   (1.5–4.5 s) between actions:

   | Step                                   | Share of visits |
   |----------------------------------------|-----------------|
   | Catalog page, catalog search, product  | every visit     |
   | Add to cart, view cart                 | 1 in 2          |
   | Checkout                               | 1 in 6          |
   | Order list                             | every visit     |

   Shoppers beyond the 200 retailers share accounts, like colleagues of one shop working at the
   same time. A checkout that finds the shared cart already ordered gets 409. That answer is
   correct, so it does not count as an error; the `checkout_conflicts` counter reports it instead.

4. **Targets per level.** A level **passes** when its 95th-percentile response time is under
   500 ms and fewer than 1% of its requests fail. The summary marks each level ✓ or ✗. The
   highest level that passes is the answer to "how many concurrent users".

## Run it

PowerShell, from the repository root:

```powershell
$compose = "-p restock-load -f docker-compose.yml -f loadtest/docker-compose.loadtest.yml".Split(" ")
docker compose @compose up -d --build --wait

New-Item -ItemType Directory -Force loadtest/results | Out-Null
docker run --rm -t --network restock-load_default -v "${PWD}\loadtest:/scripts" `
  -e K6_WEB_DASHBOARD=true -e K6_WEB_DASHBOARD_EXPORT=/scripts/results/report.html `
  grafana/k6 run /scripts/restock.js

docker compose @compose down -v          # removes the load-test data too
```

`-t` gives k6 a terminal, so its progress bars update in place instead of being printed again
every second. Setup takes a few minutes; its bar reads `setup()` until the first level starts.

Open `loadtest/results/report.html` for response times, throughput and errors over time.

k6 prints its exact per-level summary in the terminal at the end of the run; the command saves
only `report.html`. To get the per-level table back from a report later, or from another
machine's report:

```powershell
python loadtest/summarize_report.py loadtest/results/report.html
# without Python installed:
docker run --rm -v "${PWD}\loadtest:/l" python:3.13-alpine python /l/summarize_report.py /l/results/report.html
```

The report keeps 10-second snapshots rather than every request, so the script's percentiles are
close to, but not exactly, the ones in k6's summary. While a
test runs, `docker stats` shows which container runs out of CPU first.

### Settings

Pass with `-e NAME=value` on `docker run`:

| Variable        | Default                  | Meaning                                             |
|-----------------|--------------------------|-----------------------------------------------------|
| `MODE`          | `shoppers`               | `logins` measures sign-ins per second instead       |
| `LEVELS`        | `100,200,400,600,800,1000` | Shoppers per level (logins per second in `logins`)  |
| `STEP_SECONDS`  | `120`                    | Duration of each level                              |
| `THINK_SECONDS` | `3`                      | Mean pause between a shopper's actions              |
| `P95_MS`        | `500`                    | Response-time target for a level to pass            |
| `RETAILERS`     | `200`                    | Retailer accounts seeded                            |
| `PRODUCTS`      | `200`                    | Products seeded                                     |

`MODE=logins` runs logins at a fixed rate per level (default 2, 4, 8 and 16 per second). It
passes a level when the 95th percentile is under 1 s and every login could be started on time.
Sign-in is measured separately because BCrypt (work factor 12) is deliberately slow and uses a
full CPU core per login. A rush of sign-ins, such as every shop opening at 9:00, therefore
loads the API differently from browsing.

## Reading the result

- **Concurrent users are not total users.** A shopper here is someone actively clicking, every
  3 seconds on average. Most registered users of a B2B platform are idle at any moment, so the
  number of registered shops supported is many times the concurrent figure.
- **Requests per second** (`http_reqs` per level) is the hardware-independent figure. Divide it
  by the per-user request rate of a different usage pattern to estimate users for that pattern.
- **Results depend on the host.** CPU limits cap the share of a core, but not the speed of the
  core. Compare runs made on the same machine.

## Results

Run on 2026-11-15 with the default limits (API 1 CPU / 512 MB, PostgreSQL 1 CPU / 1 GB) on a
16-core Windows 11 host. Each level ran for 2 minutes. No request failed at any level.

| Shoppers | Requests/s | Median  | p95    | API CPU | DB CPU | Target met |
|---------:|-----------:|--------:|-------:|--------:|-------:|:----------:|
| 100      | 34         | 6 ms    | 16 ms  | 19%     | 9%     | ✓ |
| 200      | 67         | 6 ms    | 14 ms  | 27%     | 16%    | ✓ |
| 400      | 134        | 6 ms    | 15 ms  | 55%     | 30%    | ✓ |
| 600      | 200        | 6 ms    | 51 ms  | 77%     | 44%    | ✓ |
| 800      | 267        | 7 ms    | 58 ms  | 93%     | 63%    | ✓ |
| 1000     | 332        | 24 ms   | 154 ms | 98%     | 89%    | ✓ |

- **Capacity.** About **1,000 concurrent active shoppers** on two CPUs, within the targets. CPU
  use grows in proportion to load up to about 800 shoppers. At 1,000, both containers are at
  their limit and requests start to queue: the median rises from 6 to 24 ms. Beyond that,
  response times would grow quickly. The API saturates first, so a second API instance or a
  second core is the first thing to add.
- **Memory is not a constraint.** The API stayed under 260 MB of its 512 MB, and the database
  under 500 MB of its 1 GB.
- **Caching works.** The catalog is answered from Redis most of the time: catalog requests have a
  median of 5–7 ms, and the database's CPU stays below the API's.
- **The slowest 1%** of requests (p99) take 0.1–1.2 s. The worst value is at the first level, which
  starts on a freshly started API with empty caches, so it is most likely warm-up; at 1,000 it is
  queueing. This was not traced further, and it does not affect the targets.
- **409 on checkout** happened 453 times. Every one is expected: above 200 shoppers, several
  share a retailer account, and a colleague's checkout had already ordered the shared cart.

The measurement also exposed a mistake in the test itself, now fixed: a level once started all
its shoppers in the same millisecond. That measured a burst of hundreds of simultaneous
cache misses, which real traffic never sends. Shoppers now arrive over the first seconds.
