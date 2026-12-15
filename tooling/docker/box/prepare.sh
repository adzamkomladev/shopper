#!/bin/sh
set -eu
umask 077
if [ ! -s machine-id ]; then
  tr -d '-' </proc/sys/kernel/random/uuid >machine-id
fi
# Leave the app with CREATEDB (the backup restore drill), never the cluster admin password.
psql -h postgres -U postgres -v ON_ERROR_STOP=1 -v password="$SHOPPER_DB_PASSWORD" <<'SQL'
SELECT format('CREATE ROLE shopper LOGIN CREATEDB PASSWORD %L', :'password')
WHERE NOT EXISTS (SELECT FROM pg_roles WHERE rolname='shopper') \gexec
SELECT 'CREATE DATABASE shopper OWNER shopper'
WHERE NOT EXISTS (SELECT FROM pg_database WHERE datname='shopper') \gexec
SQL
