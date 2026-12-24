#!/usr/bin/env bash
# Restores a backup into the private instance of a NEW stack. It refuses a database that already has tables.
# Everyone has to sign in again: a backup may contain sessions that were ended after it was made.
# Usage: ENV_FILE=restore.env restore.sh <backup folder>
set -euo pipefail
backup=$(cd "${1:?name the backup folder}" && pwd)
. "$(dirname "$0")/lib.sh"

(cd "$backup" && sha256sum --check --quiet SHA256SUMS)
existing=$(dc ps --all --quiet private-app)
[ -z "$existing" ] || { echo "private-app exists in this stack. Restore into a new one." >&2; exit 1; }

dc up --detach --wait private-db
sql() { dc exec -T private-db psql -v ON_ERROR_STOP=1 -U postgres -d crm -qAt "$@"; }
tables=$(sql -c "SELECT count(*) FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace WHERE n.nspname = 'public'")
[ "$tables" = 0 ] \
  || { echo "The database is not empty. Nothing was changed." >&2; exit 1; }
files=$(dc run --rm --no-deps -T --entrypoint ls private-app -A /data/attachments)
[ -z "$files" ] \
  || { echo "The folder for uploads is not empty. Nothing was changed." >&2; exit 1; }

dc exec -T private-db pg_restore -U postgres -d crm --role=crm_app --no-owner --no-privileges --single-transaction --exit-on-error < "$backup/database.dump"
sql -c 'DELETE FROM "RefreshTokens"' -c 'DELETE FROM "UserSessions"'
dc run --rm --no-deps -T --entrypoint tar private-app -C /data/attachments -xf - < "$backup/files.tar"
echo "Restored. Start the stack with the image version of the backup, or migrate it first."
