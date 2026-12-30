# SMP Solutions & Retreats Backend

ASP.NET Core 10 API with PostgreSQL persistence for SMP Solutions & Retreats.

## Implemented API

- JWT admin sign-in and current-user profile.
- Role/permission policies for `super_admin`, `admin`, and `content_editor`.
- Public bilingual service-category catalogue.
- Public enquiry submission, server-side validation, consent timestamp and rate limiting.
- Protected, paginated enquiry search and status workflow with internal notes.
- Protected admin user listing, creation, and activation/deactivation.
- Audit events for enquiry and admin-account mutations.
- PostgreSQL schema, Dockerfile, Compose, and .NET 10 GitHub Actions build.

## Run locally

1. Start PostgreSQL and apply `database/001_initial.sql`.
2. Configure environment variables (PowerShell example):

```powershell
$env:ConnectionStrings__SmpDatabase="Host=localhost;Database=smp;Username=smp_app;Password=<password>"
$env:Jwt__Issuer="smp-api"; $env:Jwt__Audience="smp-website"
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
| POST | `/api/v1/auth/login` | Public |
| GET | `/api/v1/auth/me` | Bearer token |
| GET | `/api/v1/catalog/categories` | Public |
| POST | `/api/v1/enquiries` | Public, rate-limited |
| GET/PATCH | `/api/v1/admin/enquiries` | `manage_enquiries` |
| GET/POST | `/api/v1/admin/users` | `manage_users` |
| GET | `/health/live` | Public |
| GET | `/health/ready` | Database readiness |

## Verification\n\nGitHub Actions restores and builds the .NET 10 API, then runs `scripts/smoke-test.sh` against a disposable PostgreSQL 17 service. The smoke test applies the SQL schema and exercises readiness, the seeded 10-category catalogue, admin sign-in/profile, enquiry submission, protected enquiry listing/status update, and anonymous access denial.\n\n## Remaining integration/release gates

- Import all individual bilingual service offerings from the frontend catalogue; only the category seed data is included here.
- Connect the frontend enquiry form to `POST /api/v1/enquiries`; the current website still prepares a `mailto:` draft.
- Complete service/category editing and role-change endpoints, profile editing, gallery/media storage, page/content editing, settings management and audit-log browsing.
- Add transactional email delivery/outbox; no SMTP credentials or email delivery worker are configured here.
- Add PostgreSQL integration tests, schema migration/versioning, security tests and staging end-to-end tests before production.
- Restrict CORS, enforce HTTPS at ingress and keep secrets in a secret manager.
