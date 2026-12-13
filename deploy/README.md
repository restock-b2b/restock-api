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

1. Put both repositories next to each other, `/opt/restock/restock_api` and
   `/opt/restock/restock_web` (the deploy script expects these paths). After the first deploy, CI
   replaces their contents; a `git archive` copy is enough to start.
2. In `restock_api`, `cp .env.example .env`, `chmod 600 .env`, and fill in **new** values. Never
   reuse the development ones:
   - `POSTGRES_PASSWORD`, `STORAGE_ACCESS_KEY`, `STORAGE_SECRET_KEY`, `JWT_SIGNING_KEY`: random,
     e.g. `openssl rand -hex 24`;
   - `INTEGRATIONS_ENCRYPTION_KEY`: exactly `openssl rand -base64 32`;
   - `PLATFORM_ADMIN_EMAIL`, `PLATFORM_ADMIN_PASSWORD`: the first administrator, created on first
     start;
   - `SITE_URL=https://<your domain>`;
   - `RESEND_API_KEY` and `EMAIL_FROM`: without a key, emails (registration, invitations, password
     reset) only go to the API log. To send to any address, verify the domain in Resend and use a
     sender on it. Quote values with spaces or `<>`, e.g. `EMAIL_FROM="Restock <noreply@...>"`.
3. Set up deploys (next section) and push to `master` in both repositories, or, before CI exists,
   build the two `deployed` images on the server once:

   ```sh
   docker build -t restock/api:deployed /opt/restock/restock_api
   docker build -t restock/web:deployed /opt/restock/restock_web
   ```

4. Start the API stack, then the web container, which listens on the host's loopback only. The
   database schema (`db/NN_*.sql`) is applied when the database volume is first created:

   ```sh
   cd /opt/restock/restock_api
   docker compose -f docker-compose.yml -f deploy/docker-compose.prod.yml up -d --wait
   cd ../restock_web
   docker compose -f docker-compose.yml -f deploy/docker-compose.prod.yml up -d --wait
   ```

5. Put the TLS proxy in front. With [Caddy](https://caddyserver.com), which fetches and renews the
   certificate itself and sets `X-Forwarded-For`, the whole `/etc/caddy/Caddyfile` is:

   ```
   restock.example.ge {
       encode zstd gzip
       header Strict-Transport-Security "max-age=31536000"
       reverse_proxy 127.0.0.1:5080
   }
   ```

6. Check: `https://<your domain>/health` answers `Healthy`, and the administrator can sign in.

## Deploys

Each repository has `.github/workflows/ci-cd.yml`. Every push and pull request runs the tests
(the API's against a PostgreSQL 18 service, the web app's lint, tests and build). A push to
`master` that passes then:

1. builds the image and pushes it to GitHub's registry as
   `ghcr.io/restock-b2b/restock-<api|web>:<commit>` (and `:latest`);
2. connects to the server over SSH and sends that commit's files to
   [restock-deploy.sh](restock-deploy.sh), which:
   - unpacks them in place of `/opt/restock/restock_<api|web>`, keeping `.env`, with the old copy
     left in `restock_<api|web>.previous`;
   - pulls the image and tags it `restock/<api|web>:deployed`, the only image the production
     compose files run, so manual `docker compose` commands run the deployed version too;
   - API only: applies each `db/NN_*.sql` not listed in `/opt/restock/state/applied-migrations`,
     each in one transaction, after a database dump to `/opt/restock/backups/pre-deploy-*.dump`;
   - recreates the service and waits until `/health` answers through the web container.

The server never builds. nginx in the web container looks the API up through Docker's DNS on each
request, so a redeployed API is reached at its new address without restarting the web container.

### Setting it up

On the server, as the user that runs Docker (`deploy`), logged in to the registry with a GitHub
token that can read packages (`docker login ghcr.io`):

```sh
sudo install -d -m 755 /opt/restock/bin
sudo install -m 755 /opt/restock/restock_api/deploy/restock-deploy.sh /opt/restock/bin/restock-deploy
mkdir -p /opt/restock/state /opt/restock/backups
# The schema files the database already has (all of them, on a fresh install):
ls /opt/restock/restock_api/db/[0-9][0-9]_*.sql | xargs -n1 basename > /opt/restock/state/applied-migrations
```

A key pair only for CI (`ssh-keygen -t ed25519 -N "" -f restock_ci`), whose public half goes into
`~deploy/.ssh/authorized_keys` with the script as its forced command:

```
command="/opt/restock/bin/restock-deploy",restrict ssh-ed25519 AAAA... restock-ci
```

That key cannot open a shell or forward anything; it can only run the deploy script. It can still
deploy whatever it is sent, so it is as powerful as push access to `master`. The script is owned by
root, so a deploy cannot change it; after editing `restock-deploy.sh`, install it again by hand.

In each GitHub repository, under Settings, Secrets and variables, Actions, add:

| Secret | Value |
|---|---|
| `VPS_HOST` | the server's address |
| `VPS_SSH_KEY` | the CI private key, the whole file |
| `VPS_KNOWN_HOSTS` | the output of `ssh-keyscan -p 2297 <server>` |

The organization must allow GitHub Actions to write packages (Settings, Actions, Workflow
permissions: read and write).

### Rolling back

To run an earlier commit's image again:

```sh
docker pull ghcr.io/restock-b2b/restock-api:<commit>
docker tag ghcr.io/restock-b2b/restock-api:<commit> restock/api:deployed
cd /opt/restock/restock_api
docker compose -f docker-compose.yml -f deploy/docker-compose.prod.yml up -d api
```

Images unused for a week are pruned; the registry keeps all of them. A schema file stays applied;
undo it by hand, or restore the dump taken before it (see Backups).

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

## Backups

The database is the only thing that cannot be recreated (images are in the `rustfs` volume, which
is worth copying too). A nightly dump, kept off the server:

```sh
# crontab -e
0 3 * * * docker exec restock-postgres-1 pg_dump -U postgres -Fc restock > /var/backups/restock-$(date +\%F).dump
```

Restore into an empty database with `pg_restore -U postgres -d restock --clean`.
