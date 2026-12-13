# Running Restock on a server

One Linux server with Docker runs everything: PostgreSQL, Redis, RustFS and the API from this
repository, and the web container from `restock_web`. A TLS proxy on the host gives it HTTPS.

```
browser --HTTPS--> TLS proxy on the host (Caddy) --> web container, 127.0.0.1:5080
                                                        /         the React app
                                                        /api      -> API
                                                        /storage  -> RustFS (product images, logos)
```

Only the TLS proxy is reachable from outside. [docker-compose.prod.yml](docker-compose.prod.yml)
publishes no port of the API stack; the web container reaches the API and RustFS over the compose
network.

What changes compared with the development stack (all in the override file):

- `ASPNETCORE_ENVIRONMENT=Production`: no Swagger UI.
- The RS.ge and ERP **simulators stay on** (`Integrations__UseSimulators`): the real clients need
  vendor access (see the main README). The simulated RS.ge forgets its waybills when the API
  restarts; waybills issued before a restart can no longer change state.
- **Client addresses** come from `X-Forwarded-For` (`ForwardedHeaders__Enabled`), so per-IP rate
  limits, sessions and the audit log see the real client and not the proxy. Two proxies append to
  the header, the TLS proxy and the web container; set `PROXY_HOPS=1` if the web container is
  reached directly.
- **One public address**, `SITE_URL`: links in emails, the allowed CORS origin, and image URLs
  (`<SITE_URL>/storage/...`, served by the web container, so images load over HTTPS too).

## First installation

Needs: Docker with Compose, a domain whose DNS points at the server, and ports 80 and 443 open.

1. Check out both repositories next to each other, e.g. `/opt/restock/restock_api` and
   `/opt/restock/restock_web`.
2. In `restock_api`, `cp .env.example .env` and fill in **new** values. Never reuse the development
   ones:
   - `POSTGRES_PASSWORD`, `STORAGE_ACCESS_KEY`, `STORAGE_SECRET_KEY`, `JWT_SIGNING_KEY`: random,
     e.g. `openssl rand -base64 32`;
   - `INTEGRATIONS_ENCRYPTION_KEY`: exactly `openssl rand -base64 32`;
   - `PLATFORM_ADMIN_EMAIL`, `PLATFORM_ADMIN_PASSWORD`: the first administrator, created on first
     start;
   - `SITE_URL=https://<your domain>`;
   - `RESEND_API_KEY` and `EMAIL_FROM`: without a key, emails (registration, invitations, password
     reset) only go to the API log. To send to any address, verify the domain in Resend and use a
     sender on it.
3. Start the API stack. The database schema (`db/NN_*.sql`) is applied when the database volume is
   first created:

   ```sh
   docker compose -f docker-compose.yml -f deploy/docker-compose.prod.yml up -d --build --wait
   ```

4. Start the web container, listening on the host's loopback only:

   ```sh
   cd ../restock_web
   WEB_PORT=127.0.0.1:5080 docker compose up -d --build
   ```

5. Put the TLS proxy in front. With [Caddy](https://caddyserver.com), which fetches and renews the
   certificate itself and sets `X-Forwarded-For`, the whole `/etc/caddy/Caddyfile` is:

   ```
   restock.example.ge {
       reverse_proxy 127.0.0.1:5080
   }
   ```

6. Check: `https://<your domain>/health` answers `Healthy`, and the administrator can sign in.

## Demo data

From any machine, against the server's API, with the administrator's credentials:

```powershell
$env:API_URL = "https://<your domain>"; $env:RESTOCK_SEED_PASSWORD = "…"
$env:RESTOCK_ADMIN_EMAIL = "…"; $env:RESTOCK_ADMIN_PASSWORD = "…"
npm run seed -- --yes            # in restock_web
```

Then, on the server, spread the demo orders over three months:

```sh
docker exec -i restock-postgres-1 psql -U postgres -d restock -v ON_ERROR_STOP=1 < ../restock_web/scripts/spread-seed-dates.sql
```

## Updates

```sh
git pull                                                        # in both repositories
docker compose -f docker-compose.yml -f deploy/docker-compose.prod.yml up -d --build --wait
(cd ../restock_web && WEB_PORT=127.0.0.1:5080 docker compose up -d --build)
```

A new schema file `db/NN_*.sql` is **not** applied to an existing database; apply it by hand
before starting the new API:

```sh
docker exec -i restock-postgres-1 psql -U postgres -d restock -v ON_ERROR_STOP=1 < db/NN_name.sql
```

## Backups

The database is the only thing that cannot be recreated (images are in the `rustfs` volume, which
is worth copying too). A nightly dump, kept off the server:

```sh
# crontab -e
0 3 * * * docker exec restock-postgres-1 pg_dump -U postgres -Fc restock > /var/backups/restock-$(date +\%F).dump
```

Restore into an empty database with `pg_restore -U postgres -d restock --clean`.
