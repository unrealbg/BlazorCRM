# Deployment with Docker Compose and Caddy

One server, one image, two instances:

| | Public demo | Private CRM |
| --- | --- | --- |
| Address | `https://demo.<your domain>` | `https://team.<your domain>` |
| Containers | `demo-app`, `demo-db` | `private-app`, `private-db` |
| Way in | **Try demo** button, no account. Read-only, or a temporary workspace per visitor with `DEMO_SANDBOX=true` | Password, and only from `PRIVATE_ALLOWED_IPS` |
| Data | Invented, rebuilt from code | Yours, needs a backup |

They have separate databases, volumes, networks, passwords, signing keys and cookie keys, and fixed limits for memory, CPU and
processes. Only Caddy is in both networks and has open ports (TCP 80 and 443). The applications and databases have no
way out to the Internet. All containers run as ordinary users, without capabilities, on a read-only file system.

## Before the first public start

1. **Replace every password and key that was ever published in this repository or its history**, everywhere it was used.
   Deleting the file is not enough. `init.sh` creates new ones for this deployment and reuses none.
2. Point both host names to the server with **A records only**. The ports listen on IPv4. Behind Docker, IPv6 visitors
   would all have the same address, which breaks the limits per address and `PRIVATE_ALLOWED_IPS`.
3. Ports 80 and 443 must be free. If another Caddy already uses them, see [Behind another proxy](#behind-another-proxy).
4. Clone with the usual `umask 022`: the containers read `Caddyfile` and `db/` as ordinary users. `init.sh` corrects this once, `git pull` does not.
5. Docker Engine 25 and Compose 2.24 or later, `bash` and `openssl`; about 2 GB of free memory and 5 GB of disk.

## First start

Everything below runs on the server, in a clone of this repository.

```bash
export TAG=$(git rev-parse --short=12 HEAD)
docker build -f deploy/Dockerfile --target app -t blazorcrm-app:$TAG .
docker build -f deploy/Dockerfile --target proxy -t blazorcrm-proxy:$TAG .
docker build -f deploy/Dockerfile --target postgres -t blazorcrm-postgres:17.12-1 .   # the tag that compose.yaml names
# scan the three images, see Update: the packages are those of the day of the build

cd deploy
cp .env.example .env      # fill in; IMAGE_TAG is the value of $TAG; DEMO_SANDBOX=true for the interactive demo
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

## Behind another proxy

For a server where a Caddy of its own already owns ports 80 and 443. Set in `.env`, before the first start:

```bash
COMPOSE_FILE=compose.yaml:compose.host-proxy.yaml
HTTP_PORT=18080          # any free port; it listens on 127.0.0.1 only
CADDY_TLS=internal       # unused, the other proxy has the certificates
```

Add to the Caddyfile of the server, then reload it:

```caddyfile
demo.<your domain>, team.<your domain> {
	reverse_proxy 127.0.0.1:18080
}
```

- The proxy must run on the server itself, not in a container of another Docker network, and must pass on the host name. Caddy does so by default.
- It is the only one that may name the address of a visitor: requests from the server reach the package from the gateway `172.30.83.1` (`EDGE_NET`), and `X-Forwarded-For` counts from there only. Of several addresses the last one counts, which is the one the proxy added itself. Without it `PRIVATE_ALLOWED_IPS` refuses everyone.
- If a CDN stands in front of that proxy, configure its `trusted_proxies` there. Otherwise all visitors have the address of the CDN.
- Requests without `X-Forwarded-Proto: https` get 400. Whoever has an account on the server can call the port directly and invent an address; the sign-in page is then the barrier.
- Check from outside that a foreign address gets 403 on the private host before you use it.

This was rehearsed with a second Caddy on Docker Desktop, not on a real server.

## Demo only

For a server that shows the public demo and nothing else, behind the Caddy it already has. `compose.demo.yaml` is complete by itself: it
has no private service, database, volume, network, host name or secret. Do not combine it with the other Compose files.

```bash
cp .env.demo.example .env      # fill in IMAGE_TAG and BASE_DOMAIN; crm + example.org gives https://crm.example.org
./init.sh demo                 # creates the secrets of the demo only
docker compose run --rm demo-app --migrate
docker compose up -d --wait
rm secrets/demo-bootstrap.env && docker compose up -d --wait
```

The site in the Caddyfile of the server needs nothing but `reverse_proxy 127.0.0.1:18083`; what [Behind another proxy](#behind-another-proxy) says about
addresses and CDNs holds here too. Differences from the two instances above:

- `/auth/login` and `/api/auth/*` answer 404, as do unknown host names: nobody signs in to the demo with a password.
- The proxy container sends with a TTL of 1: its packets reach the server and this project and are not forwarded any further. So it has no way to the
  Internet, and an ordinary container of another project cannot connect to it and pretend to be the proxy of the server. This is a default, not a barrier
  against a proxy that was taken over: such a process could set another TTL. Local users and containers in the network of the host can use the port and
  invent the address of a visitor. The application and the database are in internal networks and have no way out at all.
- Limits together: 1.75 processors and 1 GB. Under load the containers yield to others, and they are the first to end when the memory of the server runs out.
- There is nothing to back up. `docker compose down` stops it, `docker compose down -v` also deletes its data.

`compose.yaml` always brings a demo of its own. To add the private instance later, replace this project with that one instead of running both.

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
git pull                                      # then build app and proxy with the new tag, as above; postgres only if compose.yaml names a new one
# set IMAGE_TAG in .env to the new tag; note the old one
docker compose run --rm demo-app --migrate
docker compose run --rm private-app --migrate
docker compose up -d --wait
```

The base images are pinned by digest and get no fixes by themselves. Update the digests in `Dockerfile` about once a month, raise the minimum package
versions beside them, build with `--pull --no-cache` (a cached layer brings no new fixes), and scan all three images before `up`. For a new database
image also raise its tag in `compose.yaml` and here (`17.12-2`), so that the previous one stays available:

```bash
docker run --rm -v /var/run/docker.sock:/var/run/docker.sock ghcr.io/aquasecurity/trivy:0.76.2@sha256:8f6bb947dbc528902e11f2f5be52f7b519f6a39d5d148f41166f2040499768fb image --severity HIGH,CRITICAL blazorcrm-app:$TAG
docker run --rm -v /var/run/docker.sock:/var/run/docker.sock ghcr.io/aquasecurity/trivy:0.76.2@sha256:8f6bb947dbc528902e11f2f5be52f7b519f6a39d5d148f41166f2040499768fb image --severity HIGH,CRITICAL blazorcrm-proxy:$TAG
docker run --rm -v /var/run/docker.sock:/var/run/docker.sock ghcr.io/aquasecurity/trivy:0.76.2@sha256:8f6bb947dbc528902e11f2f5be52f7b519f6a39d5d148f41166f2040499768fb image --severity HIGH,CRITICAL blazorcrm-postgres:17.12-1
```

Caddy is built here from its own release 2.11.9, because the official binary of that release contains Go modules with known vulnerabilities. `caddy/go.mod`
and `caddy/go.sum` fix the modules. When a newer official image scans clean, use its digest, delete the stage `caddy-build` and the folder `caddy`, and
put `setcap -r /usr/bin/caddy` back in place of the copied binary: the official file has a capability that these containers do not allow.

The database image is the official one with three fixed packages and without `gosu`. When a newer official image scans clean, name it in `compose.yaml`,
delete `pull_policy: never` below it and the stage `postgres`. Stay on PostgreSQL 17 with Alpine: another major version cannot read the volumes, and Debian sorts text differently.

## Roll back

- **Only the database image is at fault:** the official image reads the same volumes. Pull it, name it in `.env`, and start; the data stays:

  ```bash
  docker pull postgres:17.12-alpine@sha256:84962f84a57fd2e6333de040999ad81cb6497e10bbf428579955fec06c5db325
  echo 'DB_IMAGE=postgres:17.12-alpine@sha256:84962f84a57fd2e6333de040999ad81cb6497e10bbf428579955fec06c5db325' >> .env
  docker compose up -d --wait
  ```

  This brings back the known vulnerabilities of that image, and it stays until you delete the line `DB_IMAGE`: do so as soon as a corrected image is built.
  `docker compose images` shows what really runs. The setting is also in every copy of `.env`, so a restore on another server needs the same `docker pull`.
  Requests that meet a connection from before the change can fail once with an error 500.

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
# Change in restore.env: COMPOSE_PROJECT_NAME, SECRETS_DIR, DEMO_FRONT_NET, PRIVATE_FRONT_NET, EDGE_NET if it is set, HTTP_PORT, HTTPS_PORT,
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
| `DEMO_SANDBOX` | `true` gives each demo visitor a temporary workspace that can be changed. `false`, the default, leaves the demo read-only and deletes all workspaces at the next start. The private instance has it off, whatever `.env` says. |
| `DEMO_SANDBOX_MINUTES`, `DEMO_SANDBOX_MAX`, `DEMO_SANDBOX_MAX_PER_ADDRESS`, `DEMO_SANDBOX_STARTS_PER_HOUR` | Lifetime (60), open workspaces in total (20) and for one address (5), new ones per hour and address (10). |
| `DEMO_REQUESTS_PER_MINUTE` | Requests to the demo per address, 300. |
| `DEMO_OPEN_PAGES_PER_ADDRESS`, `DEMO_OPEN_PAGES` | Open demo pages for one address (20) and for everyone (100). The next page shows its content and a message, but is not interactive. |

- Caddy serves both hosts, so it is the one thing a visitor of the demo can still overload. Its connections are capped and idle ones
  close after 30 seconds, but someone who keeps opening thousands can make the private host slow or unreachable meanwhile. Against that, limit the connections per
  address to port 443 in the firewall of the hosting provider, or in the `DOCKER-USER` chain (Docker bypasses `ufw`).
- Four addresses can take all 20 workspaces for up to an hour. Behind another proxy that accepts IPv6, every /64 network counts as one address, so a single customer can do it. Other visitors then get the read-only tour.
- 20 full workspaces hold at most 200 MB of files and 10,000 records.
- Switch the demo off: `docker compose stop demo-app demo-db`. The private CRM does not notice.
- Run one container per service. Limits, notifications and caches live in the memory of the process.
- `docker compose down -v` deletes all data.

## Rehearse on your own computer

Use a separate `COMPOSE_PROJECT_NAME`, `BASE_DOMAIN=crm.test`, `CADDY_TLS=internal`, `BIND_ADDRESS=127.0.0.1`, `PRIVATE_ALLOWED_IPS="0.0.0.0/0"` and free
ports. Add `127.0.0.1 demo.crm.test team.crm.test` to the hosts file, and expect a certificate warning.

[ops.md](../ops.md) describes the settings of the application itself.
