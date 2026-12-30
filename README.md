# SMP Solutions & Retreats Backend

ASP.NET Core 10 API with PostgreSQL persistence for SMP Solutions & Retreats.

## Implemented API

- JWT admin sign-in and current-user profile (access-token bearer flow only).
- Additive `auth_sessions` database schema for the upcoming refresh-session lifecycle; the API does not yet issue or consume refresh tokens.
- Database-backed role and permission policies for `super_admin`, `admin`, and `content_editor`.
- Public bilingual service-category and service catalogue.
- Public enquiry submission with server-side validation, consent timestamp and per-IP rate limiting.
- Protected, paginated enquiry search and status/internal-note workflow.
- Admin user listing, creation, role assignment and activation/deactivation.
- Category and service CRUD operations.
- Role listing and permission assignment.
- Content-page editing and public published-page retrieval.
- Website settings management and public settings retrieval.
- Audit-log browsing and mutation audit events.
- PostgreSQL SQL schema, Dockerfile, Compose, environment template, and .NET 10 GitHub Actions workflow.

## Run locally

1. Start PostgreSQL.
2. Apply the SQL files in numerical order:

```bash
psql "$DATABASE_URL" -f database/001_initial.sql
psql "$DATABASE_URL" -f database/002_content_and_settings.sql
psql "$DATABASE_URL" -f database/003_role_permissions.sql
psql "$DATABASE_URL" -f database/004_auth_sessions.sql
```

3. Configure environment variables (PowerShell example):

```powershell
$env:ConnectionStrings__SmpDatabase="Host=localhost;Database=smp;Username=smp_app;Password=<password>"
$env:Jwt__Issuer="smp-api"
$env:Jwt__Audience="smp-website"
$env:Jwt__SigningKey="<random-secret-at-least-32-bytes>"
$env:Cors__AllowedOrigins__0="http://localhost:3000"
$env:BootstrapAdmin__Email="admin@example.test"
$env:BootstrapAdmin__FullName="SMP Administrator"
$env:BootstrapAdmin__Password="<unique-password-at-least-12-characters>"
dotnet run --project src/Smp.Api
```

The bootstrap administrator is created only when the admin table is empty and all three bootstrap values are supplied. Remove the bootstrap password from the environment after first provisioning. Do not commit secrets.

For containers, copy `.env.example` to `.env`, set unique values, then run `docker compose up --build`.

## Routes

| Method | Route | Access |
|---|---|---|
| GET | `/health/live` | Public |
| GET | `/health/ready` | Public, database readiness |
| POST | `/api/v1/auth/login` | Public |
| GET | `/api/v1/auth/me` | Bearer token |
| GET | `/api/v1/catalog/categories` | Public |
| POST | `/api/v1/enquiries` | Public, rate-limited |
| GET/PATCH | `/api/v1/admin/enquiries` | `manage_enquiries` |
| GET/POST/PATCH | `/api/v1/admin/users` | `manage_users` |
| GET/POST/PUT/DELETE | `/api/v1/admin/categories` | `manage_service_categories` |
| GET/POST/PUT/DELETE | `/api/v1/admin/services` | `manage_services` |
| GET | `/api/v1/admin/roles` | `manage_roles` |
| PUT | `/api/v1/admin/roles/{role}/permissions` | `manage_roles` |
| PATCH | `/api/v1/admin/users/{id}/role` | `manage_roles` |
| GET | `/api/v1/admin/audit-logs` | `view_audit_logs` |
| GET/PUT | `/api/v1/admin/content/pages` | `view_content_management` |
| GET | `/api/v1/content/pages/{slug}` | Public, published pages only |
| GET | `/api/v1/admin/settings` | `manage_website_settings` |
| PUT | `/api/v1/admin/settings/{key}` | `manage_website_settings` |
| GET | `/api/v1/settings/public` | Public |

## Verification

GitHub Actions restores and builds the .NET 10 API and runs the smoke test against a disposable PostgreSQL service. The smoke test exercises readiness, catalogue data, admin sign-in/profile, enquiry submission, protected enquiry listing/status update, and anonymous access denial. Consult the latest workflow run for the authoritative result.

## Remaining integration and release gates

- Complete backend refresh-session API and security controls: hashed-token issuance, atomic rotation, replay detection, logout/revocation, and CSRF/Origin validation before enabling browser cookie refresh.
- Connect the frontend admin user, role, category, service, content, settings and audit screens to the authenticated API. The current admin UI remains preview-only and is not a server-enforced administration interface.
- Add a profile-editing endpoint and gallery/media storage if those capabilities remain in the approved product scope.
- Add transactional email delivery/outbox; no SMTP credentials or email delivery worker are configured here.
- Add formal PostgreSQL migration/versioning, broader integration/security tests and paired staging end-to-end acceptance before production.
- Restrict CORS to the deployed frontend origins, enforce HTTPS at ingress and keep secrets in a secret manager.

No production deployment or production credential setup is included.
