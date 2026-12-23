# Deployment with Docker Compose and Caddy

One server, one image, two instances:

| | Public demo | Private CRM |
| --- | --- | --- |
| Address | `https://demo.<your domain>` | `https://team.<your domain>` |
| Containers | `demo-app`, `demo-db` | `private-app`, `private-db` |
| Way in | **Try demo** button, no account, read-only | Password, and only from `PRIVATE_ALLOWED_IPS` |
| Data | Invented, rebuilt from code | Yours, needs a backup |

They have separate databases, volumes, networks, passwords, signing keys and cookie keys, and fixed limits for memory, CPU and
processes. Only Caddy is in both networks and has open ports (TCP 80 and 443). The applications and databases have no
way out to the Internet. All containers run as ordinary users, without capabilities, on a read-only file system.

## Before the first public start

1. **Replace every password and key that was ever published in this repository or its history**, everywhere it was used.
   Deleting the file is not enough. `init.sh` creates new ones for this deployment and reuses none.
2. Point both host names to the server with **A records only**. The ports listen on IPv4. Behind Docker, IPv6 visitors
   would all have the same address, which breaks the limits per address and `PRIVATE_ALLOWED_IPS`.
3. Ports 80 and 443 must be free. This package does not support a second proxy in front of Caddy: all visitors
   would again have the same address.
4. Clone with the usual `umask 022`: the containers read `Caddyfile` and `db/` as ordinary users. `init.sh` corrects this once, `git pull` does not.
5. Docker Engine 25 and Compose 2.24 or later, `bash` and `openssl`; about 2 GB of free memory and 5 GB of disk.

## First start

Everything below runs on the server, in a clone of this repository.

```bash
export TAG=$(git rev-parse --short=12 HEAD)
docker build -f deploy/Dockerfile --target app -t blazorcrm-app:$TAG .
docker build -f deploy/Dockerfile --target proxy -t blazorcrm-proxy:$TAG .

cd deploy
cp .env.example .env      # fill in; IMAGE_TAG is the value of $TAG
./init.sh                 # creates ./secrets, prints no secret

docker compose run --rm demo-app --migrate
docker compose run --rm private-app --migrate
docker compose up -d --wait
```

Then:

1. Read the password in `secrets/private-bootstrap.env`, put it in your password manager and sign in as `PRIVATE_ADMIN_EMAIL`.
   There is no page for changing the password, so keep the generated one.
2. Remove the first-start settings from the server and from the containers:

   ```bash
   rm secrets/demo-bootstrap.env secrets/private-bootstrap.env
   docker compose up -d --wait
   ```

   The demo's administrator exists only because the application requires one. It has no host to sign in at; nobody needs its password.

The private CRM starts with sample records, because a new one has no pipeline and there is no page to create one. Delete the
records you do not want; they do not come back.

## Check

```bash
docker compose ps          # five services, all healthy
curl -s -o /dev/null -w "%{http_code}\n" https://demo.<your domain>/welcome   # 200
curl -s -o /dev/null -w "%{http_code}\n" https://team.<your domain>/login     # 200 from an allowed address, 403 from any other
```

Health checks run inside the containers. `/health/*` answers 404 from outside, because it asks the database and has no limit.

## Update

```bash
./backup.sh                                   # prints the folder of the backup
git pull                                      # then build both images with the new tag, as above
# set IMAGE_TAG in .env to the new tag; note the old one
docker compose run --rm demo-app --migrate
docker compose run --rm private-app --migrate
docker compose up -d --wait
```

The base images are pinned by digest and get no fixes by themselves. Update the digests in `Dockerfile` and `compose.yaml` about once a month.

## Roll back

- **The update had no new migration:** set `IMAGE_TAG` back to the old tag and run `docker compose up -d --wait`. Keep the images of the last version for this.
- **The update had a migration:** the old version may not work with the new schema. Restore the backup from before the update into a new stack, as below, with the old `IMAGE_TAG`. Changes made after that backup are lost.

## Backup and restore

`./backup.sh [folder]` saves the private database and the uploaded files while the application runs. The folder contains password
hashes and unencrypted cookie keys: treat it as a secret, and keep an encrypted copy outside this server. A daily run:

```cron
15 3 * * * cd /opt/blazorcrm/deploy && ./backup.sh /var/backups/blazorcrm >> /var/log/blazorcrm-backup.log 2>&1
```

Old backups are not deleted. A restore never writes into an existing stack; it fills a new one with its own volumes, so the old one stays as it is:

```bash
cp .env restore.env
# Change in restore.env: COMPOSE_PROJECT_NAME, SECRETS_DIR, DEMO_FRONT_NET, PRIVATE_FRONT_NET, HTTP_PORT, HTTPS_PORT,
# BIND_ADDRESS=127.0.0.1, CADDY_TLS=internal, and IMAGE_TAG if the backup is from another version.
export ENV_FILE=restore.env
./init.sh
rm <new secrets folder>/private-bootstrap.env   # the administrator comes from the backup
./restore.sh /var/backups/blazorcrm/<time>
docker compose --env-file restore.env run --rm demo-app --migrate
docker compose --env-file restore.env run --rm private-app --migrate   # only when the image is newer than the backup
docker compose --env-file restore.env up -d --wait
```

The new stack is now reachable only on the server itself. Check it, for example through an SSH tunnel. Then switch over:

```bash
unset ENV_FILE
docker compose down        # the old stack; never with -v
# set BIND_ADDRESS, HTTP_PORT, HTTPS_PORT and CADDY_TLS in restore.env to the values from .env
mv .env old.env && mv restore.env .env    # the daily backup and all other commands now use the new stack
docker compose up -d --wait
```

To go back, run `docker compose down`, swap the two files again and start. Everyone signs in again after a restore: a backup may contain sessions that were ended after it was made.

## Limits and switches

| Setting in `.env` | Effect |
| --- | --- |
| `PRIVATE_ALLOWED_IPS` | Who reaches the private host at all. `0.0.0.0/0` opens it; then only the sign-in page protects it (10 attempts per minute and address, lockout after five wrong passwords). |
| `DEMO_REQUESTS_PER_MINUTE` | Requests to the demo per address, 300. |
| `DEMO_OPEN_PAGES_PER_ADDRESS`, `DEMO_OPEN_PAGES` | Open demo pages for one address (20) and for everyone (100). The next page shows its content and a message, but is not interactive. |

- Caddy serves both hosts, so it is the one thing a visitor of the demo can still overload. Its connections are capped and idle ones
  close after 30 seconds, but someone who keeps opening thousands can make the private host slow or unreachable meanwhile. Against that, limit the connections per
  address to port 443 in the firewall of the hosting provider, or in the `DOCKER-USER` chain (Docker bypasses `ufw`).
- Switch the demo off: `docker compose stop demo-app demo-db`. The private CRM does not notice.
- Run one container per service. Limits, notifications and caches live in the memory of the process.
- `docker compose down -v` deletes all data.

## Rehearse on your own computer

Use a separate `COMPOSE_PROJECT_NAME`, `BASE_DOMAIN=crm.test`, `CADDY_TLS=internal`, `BIND_ADDRESS=127.0.0.1`, `PRIVATE_ALLOWED_IPS="0.0.0.0/0"` and free
ports. Add `127.0.0.1 demo.crm.test team.crm.test` to the hosts file, and expect a certificate warning.

[ops.md](../ops.md) describes the settings of the application itself.
