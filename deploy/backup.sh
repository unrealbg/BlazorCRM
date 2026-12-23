#!/usr/bin/env bash
# Saves the private instance: its database and its uploaded files. The demo is rebuilt from code and needs no backup.
# The result contains password hashes and cookie keys. Treat it as a secret.
# Usage: backup.sh [folder], ./backups by default
set -euo pipefail
. "$(dirname "$0")/lib.sh"

target="${1:-./backups}/$(date -u +%Y%m%dT%H%M%SZ)"
mkdir -p "$(dirname "$target")"
mkdir "$target"
trap '[ -f "$target/SHA256SUMS" ] || echo "FAILED: $target is incomplete, do not use it." >&2' EXIT

# The database first: a file that is added meanwhile is then only superfluous, not missing.
dc exec -T private-db pg_dump -U postgres -d crm --format=custom --no-owner --no-privileges > "$target/database.dump"
dc exec -T private-app tar -C /data/attachments -cf - . > "$target/files.tar"
dc exec -T private-db pg_restore --list < "$target/database.dump" > /dev/null
tar -tf - < "$target/files.tar" > /dev/null
dc images --format json private-app > "$target/image.json"
(cd "$target" && sha256sum database.dump files.tar image.json > SHA256SUMS)
echo "$target"
