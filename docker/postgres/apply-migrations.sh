#!/bin/sh
# Runs once, when the Postgres volume is created: applies db/NN_*.sql in order.
# Later migrations on an existing volume are applied by hand (see README).
set -eu
for migration in /migrations/[0-9][0-9]_*.sql; do
  echo "Applying $migration"
  psql -v ON_ERROR_STOP=1 --username "$POSTGRES_USER" --dbname "$POSTGRES_DB" -f "$migration"
done
