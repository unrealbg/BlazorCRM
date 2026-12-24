# API

All /api routes except /api/auth are protected and use CORS policy "maui" and fixed-window rate limiting (60 requests per minute and user; excess requests get 429). Use `Authorization: Bearer <accessToken>` for protected routes.

## Auth

- POST /api/auth/login — issue JWT + refresh token
- POST /api/auth/refresh — rotate refresh token
- POST /api/auth/logout — end the session of the presented token, with its refresh token

Example: login (JWT)

```bash
curl -X POST https://localhost:7125/api/auth/login \
  -H "Content-Type: application/json" \
  -d '{
    "userName": "admin@local",
    "password": "<admin-password>"
  }'
```

Response:

```json
{
  "accessToken": "eyJhbGciOi...",
  "refreshToken": "6cfd...",
  "expiresAtUtc": "2026-01-01T12:00:00Z"
}
```

Example: refresh

```bash
curl -X POST https://localhost:7125/api/auth/refresh \
  -H "Content-Type: application/json" \
  -d '{"refreshToken": "<refreshToken>"}'
```

Example: logout

```bash
curl -X POST https://localhost:7125/api/auth/logout \
  -H "Authorization: Bearer <accessToken>" \
  -H "Content-Type: application/json" \
  -d '{"refreshToken": "<refreshToken>"}'
```

## Companies

- GET /api/companies — search/filter/sort/pagination
- POST /api/companies — create
- PUT /api/companies/{id} — update
- DELETE /api/companies/{id} — delete
- GET /api/companies/industries — distinct industries

### Paging and sorting

All list/search endpoints and services use a shared paging model:

- Request: `page` (1-based), `pageSize` (max 200, clamped), `sortBy`, `sortDir` (`asc`/`desc`), `search` (optional)
- Response: `items`, `totalCount`, `page`, `pageSize`

Deterministic ordering is enforced by appending `Id` as a tie-breaker to every sort.

Supported sort keys (defaults shown):

- Companies: `Name` (asc), `Industry`, `CreatedAtUtc`
- Contacts: `LastName` (asc), `FirstName`, `Email`, `CreatedAtUtc`
- Deals: `Title` (asc), `Amount`, `Probability`, `CloseDate`, `CreatedAtUtc`
- Activities: `DueAt` (desc), `Status`, `Type`, `CreatedAtUtc`
- Tasks: `DueAt` (asc), `Priority`, `Status`, `Title`, `CreatedAtUtc`

Example: list companies with filter/sort/paging

```bash
curl "https://localhost:7125/api/companies?search=soft&industry=SaaS&sortBy=Name&sortDir=asc&page=1&pageSize=10" \
  -H "Authorization: Bearer <accessToken>"
```

Response:

```json
{
  "items": [
    {
      "id": "...",
      "name": "Acme",
      "industry": "SaaS"
    }
  ],
  "totalCount": 1,
  "page": 1,
  "pageSize": 10
}
```

Example: create company

```bash
curl -X POST https://localhost:7125/api/companies \
  -H "Authorization: Bearer <accessToken>" \
  -H "Content-Type: application/json" \
  -d '{
    "name": "Contoso",
    "industry": "Manufacturing",
    "tags": ["partner","priority"]
  }'
```

Response: `"<new-company-guid>"`

Example: update company

```bash
curl -X PUT https://localhost:7125/api/companies/<id> \
  -H "Authorization: Bearer <accessToken>" \
  -H "Content-Type: application/json" \
  -d '{
    "id": "<id>",
    "name": "Contoso Ltd",
    "industry": "Manufacturing",
    "tags": ["partner"]
  }'
```

## Contacts

- POST /api/contacts, PUT /api/contacts/{id}, DELETE /api/contacts/{id}

## Deals

- POST /api/deals, PUT /api/deals/{id}, DELETE /api/deals/{id}

## Activities

- POST /api/activities, PUT /api/activities/{id}, DELETE /api/activities/{id}

## Tasks

- POST /api/tasks, PUT /api/tasks/{id}, DELETE /api/tasks/{id}

## Attachments

- GET /attachments/{id} — download attachment (tenant members with the `Attachments.Read` permission)

Example: download attachment

```bash
curl -L "https://localhost:7125/attachments/<id>" \
  -H "Authorization: Bearer <accessToken>" -o file.bin
```

## Health

- GET /health/live, GET /health/ready

## Form login (web)

- POST /auth/login — Cookie sign-in for Blazor UI form
- POST /auth/demo — starts a read-only visit; exists only on the host of the public demo
- POST /auth/sandbox — starts a temporary workspace, or a new one with `fresh=1`; only there and only with `Demo:Sandbox:Enabled`
