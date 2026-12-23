#!/bin/sh
# Runs once, when the database is created. The application owns its database but is not a superuser.
set -eu
: "${CRM_APP_PASSWORD:?}"
psql -v ON_ERROR_STOP=1 --username postgres --dbname crm <<'SQL'
\getenv password CRM_APP_PASSWORD
CREATE ROLE crm_app LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE PASSWORD :'password';
ALTER DATABASE crm OWNER TO crm_app;
ALTER SCHEMA public OWNER TO crm_app;
REVOKE CONNECT ON DATABASE crm, postgres FROM PUBLIC;
SQL
