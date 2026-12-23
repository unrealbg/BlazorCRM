#!/usr/bin/env bash
# Creates new random passwords and keys for both instances. Prints none of them and never replaces existing ones.
set -euo pipefail
. "$(dirname "$0")/lib.sh"

[ ! -e "$SECRETS_DIR" ] || { echo "$SECRETS_DIR already exists. Nothing was changed." >&2; exit 1; }
mkdir -p "$SECRETS_DIR"
# The containers read these as ordinary users, whatever umask the repository was cloned with. They hold no secrets.
chmod a+rX db db/* Caddyfile Caddyfile.host-proxy

for instance in demo private; do
  app_password=$(openssl rand -hex 24)
  printf 'POSTGRES_PASSWORD=%s\nCRM_APP_PASSWORD=%s\n' "$(openssl rand -hex 24)" "$app_password" > "$SECRETS_DIR/$instance-db.env"
  {
    printf 'ConnectionStrings__DefaultConnection=Host=%s-db;Database=crm;Username=crm_app;Password=%s;Maximum Pool Size=25;GSS Encryption Mode=Disable\n' "$instance" "$app_password"
    printf 'Jwt__Key=%s\nJwt__Issuer=blazorcrm-%s\nJwt__Audience=blazorcrm-%s\n' "$(openssl rand -base64 48)" "$instance" "$instance"
  } > "$SECRETS_DIR/$instance-app.env"
  # Upper case, lower case, digit and symbol, as the password rules ask; the rest is random.
  printf 'Seed__AdminPassword=Aa1!%s\n' "$(openssl rand -hex 16)" > "$SECRETS_DIR/$instance-bootstrap.env"
done

# A new CRM has no pipeline, and deals need one. The first start adds one, with sample records that can be deleted.
echo 'Seed__DemoData=true' >> "$SECRETS_DIR/private-bootstrap.env"

echo "Wrote the secrets to $SECRETS_DIR. The first administrator's password is in private-bootstrap.env."
