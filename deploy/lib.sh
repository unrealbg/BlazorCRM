# Shared by the scripts in this folder. ENV_FILE selects another stack, .env by default.
cd "$(dirname "$0")"
umask 077
ENV_FILE=${ENV_FILE:-.env}
[ -f "$ENV_FILE" ] || { echo "$ENV_FILE is missing: copy .env.example and fill it in." >&2; exit 1; }
# compose.yaml, or the files that COMPOSE_FILE names in the settings file.
dc() { docker compose --env-file "$ENV_FILE" "$@"; }
SECRETS_DIR=$(sed -n 's/^SECRETS_DIR=//p' "$ENV_FILE" | tr -d '"\r')
SECRETS_DIR=${SECRETS_DIR:-./secrets}
