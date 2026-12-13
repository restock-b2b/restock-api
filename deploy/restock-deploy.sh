#!/bin/sh
# Deploys one commit of restock_api or restock_web on the server. GitHub Actions runs it over SSH
# after building and pushing that commit's image to GHCR (.github/workflows/ci-cd.yml in each
# repository).
#
# Installed as /opt/restock/bin/restock-deploy (owned by root, so a deploy cannot rewrite it) and
# set as the forced command of the CI key in ~deploy/.ssh/authorized_keys:
#
#   command="/opt/restock/bin/restock-deploy",restrict ssh-ed25519 AAAA... restock-ci
#
# so that key runs this script and nothing else, whatever command the client asks for. The client's
# command names what to deploy; stdin carries the repository at that commit (git archive):
#
#   git archive HEAD | ssh -p 2297 deploy@<server> "api <40-character commit sha>"
#
# The key still deploys whatever it is given, and the compose files it sends run with Docker's
# rights; it is as powerful as push access to master, so keep it only in the repositories' secrets.
#
# Steps:
#   1. Unpack the files next to the current copy and carry .env over.
#   2. Pull the commit's image and tag it restock/<api|web>:deployed, the tag the production compose
#      files run, so a manual `docker compose up` later runs the same image.
#   3. Swap the folders; the old copy stays in restock_<target>.previous.
#   4. API only: apply db/NN_*.sql files not applied yet, after dumping the database.
#   5. Recreate the service and wait until https://<site>/health answers through the web container.
#
# Rolling back to an earlier commit's image, by hand:
#   docker tag ghcr.io/restock-b2b/restock-api:<sha> restock/api:deployed
#   docker compose -f docker-compose.yml -f deploy/docker-compose.prod.yml up -d api
# (a schema file already applied stays applied; restore a dump from /opt/restock/backups if needed).
set -eu

ROOT=/opt/restock
STATE=$ROOT/state
BACKUPS=$ROOT/backups
REGISTRY=ghcr.io/restock-b2b
MAX_ARCHIVE_BYTES=104857600   # 100 MB; the repositories are a few MB

fail() { echo "deploy: $*" >&2; exit 1; }

# --- What to deploy. No globbing: the command line comes from the client.
set -f
# shellcheck disable=SC2086
set -- ${SSH_ORIGINAL_COMMAND:-}
set +f
[ $# -eq 2 ] || { echo "usage: <api|web> <40-character commit sha>, archive on stdin" >&2; exit 64; }
target=$1
sha=$2
case $target in
    api|web) ;;
    *) echo "deploy: unknown target '$target'" >&2; exit 64 ;;
esac
printf '%s\n' "$sha" | grep -Eqx '[0-9a-f]{40}' || { echo "deploy: not a commit sha: '$sha'" >&2; exit 64; }

dir=$ROOT/restock_$target
image=$REGISTRY/restock-$target:$sha
compose_files="-f docker-compose.yml -f deploy/docker-compose.prod.yml"

mkdir -p "$STATE" "$BACKUPS"
# One deploy at a time: both repositories may push at once, and they share the server.
exec 9>"$STATE/deploy.lock"
flock 9
echo "deploy: $target at $sha"

# --- 1. Unpack.
incoming=$(mktemp -d "$ROOT/.incoming-$target.XXXXXX")
trap 'rm -rf "$incoming"' EXIT
head -c "$MAX_ARCHIVE_BYTES" | tar -x -C "$incoming"
[ -f "$incoming/docker-compose.yml" ] && [ -f "$incoming/deploy/docker-compose.prod.yml" ] \
    || fail "the archive has no docker-compose.yml and deploy/docker-compose.prod.yml"
chmod 755 "$incoming"
if [ -f "$dir/.env" ]; then
    cp -p "$dir/.env" "$incoming/.env"
fi

# --- 2. Image. Pulled before anything changes, so a missing image leaves the site as it was.
docker pull --quiet "$image" >/dev/null || fail "cannot pull $image (was it pushed? is deploy logged in to ghcr.io?)"
docker tag "$image" "restock/$target:deployed"

# --- 3. Swap.
rm -rf "$dir.previous"
if [ -d "$dir" ]; then
    mv "$dir" "$dir.previous"
fi
mv "$incoming" "$dir"
cd "$dir"

# --- 4. Schema (API only). The postgres image applies db/ only when its volume is created; this
# list records what is in the database since, one file name per line.
if [ "$target" = api ]; then
    applied=$STATE/applied-migrations
    [ -f "$applied" ] || fail "$applied is missing; list the db/NN_*.sql files already in the database there"
    dumped=
    for file in db/[0-9][0-9]_*.sql; do
        name=$(basename "$file")
        grep -qx "$name" "$applied" && continue
        if [ -z "$dumped" ]; then
            dump=$BACKUPS/pre-deploy-$(date +%Y%m%d-%H%M%S).dump
            echo "deploy: dumping the database to $dump"
            # shellcheck disable=SC2086
            docker compose $compose_files exec -T postgres pg_dump -U postgres -Fc restock > "$dump"
            dumped=yes
        fi
        echo "deploy: applying $name"
        # -1: the whole file in one transaction, so a failing file changes nothing.
        # shellcheck disable=SC2086
        docker compose $compose_files exec -T postgres \
            psql -U postgres -d restock -v ON_ERROR_STOP=1 -1 -q < "$file" \
            || fail "$name failed and was rolled back; the old $target is still running"
        echo "$name" >> "$applied"
    done
fi

# --- 5. Restart and check.
# shellcheck disable=SC2086
docker compose $compose_files up -d --no-build --wait "$target"
for _ in $(seq 30); do
    if curl -fsS -o /dev/null http://127.0.0.1:5080/health; then
        # Unused images older than a week go; recent ones stay for a quick rollback.
        docker image prune -af --filter "until=168h" >/dev/null 2>&1 || true
        echo "deploy: $target at $sha is live"
        exit 0
    fi
    sleep 2
done
fail "$target started, but /health did not answer within a minute: docker compose logs $target"
