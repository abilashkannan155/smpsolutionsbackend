# SMP Solutions & Retreats Backend

ASP.NET Core 10 API with PostgreSQL persistence for the SMP Solutions & Retreats website and administration portal.

## Implemented capabilities

- JWT administrator sign-in and current-user profile.
- HttpOnly refresh-cookie sessions with hashed refresh-token persistence, rotation, replay detection, logout revocation, Origin validation and rate limiting.
- Database-backed role and permission policies for `super_admin`, `admin` and `content_editor`.
- Immediate access-token rejection when an account is deactivated, its role or role permissions change, or its password changes.
- Administrator user creation, role assignment and activation/deactivation, including protection against self-deactivation and removal of the last active Super Admin.
- Category and service CRUD.
- Public bilingual service catalogue.
- Public enquiry submission with server-side validation, consent timestamp and per-IP rate limiting.
- Protected enquiry search, status and internal-note workflow.
- Website page editing and public retrieval of published pages, including the fully CMS-driven homepage document and section configuration.
- Website settings with public/private visibility.
- Gallery metadata management and public/private publication. The gallery currently stores HTTPS image references and metadata; it does not accept binary file uploads or provide media storage.
- Translation settings management.
- Audit-log browsing and mutation audit events.
- PostgreSQL schema scripts, Docker image, Compose configuration and GitHub Actions CI.

## Configuration

Required runtime configuration:

| Variable | Purpose |
|---|---|
| `ConnectionStrings__SmpDatabase` | PostgreSQL connection string |
| `Jwt__Issuer` | JWT issuer |
| `Jwt__Audience` | JWT audience |
| `Jwt__SigningKey` | Random signing secret of at least 32 bytes |
| `Cors__AllowedOrigins__0` | Exact trusted frontend origin |
| `AuthCookies__Secure` | Set to `true` behind HTTPS; CI may use `false` locally |
| `BootstrapAdmin__Email` | Optional first administrator email |
| `BootstrapAdmin__FullName` | Optional first administrator name |
| `BootstrapAdmin__Password` | Optional one-time bootstrap password |

Do not commit secrets. Use a deployment secret manager or protected environment variables. The bootstrap administrator is created only when the admin table is empty and all bootstrap values are supplied. Remove the bootstrap password from runtime configuration after first provisioning.

## Run locally

1. Start PostgreSQL.
2. Apply all SQL files in numerical order:

```bash
psql "$DATABASE_URL" -v ON_ERROR_STOP=1 -f database/001_initial.sql
psql "$DATABASE_URL" -v ON_ERROR_STOP=1 -f database/002_content_and_settings.sql
psql "$DATABASE_URL" -v ON_ERROR_STOP=1 -f database/003_role_permissions.sql
psql "$DATABASE_URL" -v ON_ERROR_STOP=1 -f database/004_auth_sessions.sql
psql "$DATABASE_URL" -v ON_ERROR_STOP=1 -f database/005_gallery_permission.sql
psql "$DATABASE_URL" -v ON_ERROR_STOP=1 -f database/006_password_version.sql
psql "$DATABASE_URL" -v ON_ERROR_STOP=1 -f database/007_homepage_cms.sql
```

3. Configure the required variables and run:

```bash
dotnet restore src/Smp.Api/Smp.Api.csproj
dotnet run --project src/Smp.Api/Smp.Api.csproj
```

The API bootstrap seeds missing baseline permissions for built-in roles. Existing additional role permissions are retained.

## Docker Compose

Copy `.env.example` to `.env`, replace every placeholder with unique secrets, set the exact website origin and run:

```bash
docker compose up --build -d
docker compose logs -f api
```

Compose mounts migrations `001` through `007` into PostgreSQL's initialization directory. PostgreSQL runs those scripts only when the data directory is first initialized. **For an existing persistent volume, adding a new mount does not apply a migration**; apply the new SQL file manually in order against that database. Back up the database before applying production schema changes.

## Important routes

| Method | Route | Access |
|---|---|---|
| GET | `/health/live` | Public |
| GET | `/health/ready` | Public, database readiness |
| POST | `/api/v1/auth/login` | Public, rate-limited |
| POST | `/api/v1/auth/refresh` | HttpOnly cookie + trusted Origin |
| POST | `/api/v1/auth/logout` | HttpOnly cookie + trusted Origin |
| POST | `/api/v1/auth/change-password` | Authenticated |
| GET | `/api/v1/auth/me` | Authenticated |
| GET | `/api/v1/catalog/categories` | Public |
| POST | `/api/v1/enquiries` | Public, rate-limited |
| GET/PATCH | `/api/v1/admin/enquiries` | `manage_enquiries` |
| GET/POST/PATCH | `/api/v1/admin/users` | `manage_users` / `manage_roles` |
| GET/PUT | `/api/v1/admin/roles` | `manage_roles` |
| GET/POST/PUT/DELETE | `/api/v1/admin/categories` | `manage_service_categories` |
| GET/POST/PUT/DELETE | `/api/v1/admin/services` | `manage_services` |
| GET/PUT | `/api/v1/admin/gallery` | `manage_gallery` |
| GET | `/api/v1/gallery` | Public items only |
| GET/PUT | `/api/v1/admin/translations` | `view_content_management` |
| GET/PUT | `/api/v1/admin/content/pages` | `view_content_management` |
| GET | `/api/v1/content/pages/{slug}` | Public, published pages only; `/homepage` supplies the homepage document |
| GET/PUT | `/api/v1/admin/settings` | `manage_website_settings` |
| GET | `/api/v1/settings/public` | Public settings only |
| GET | `/api/v1/admin/audit-logs` | `view_audit_logs` |

## Verification

GitHub Actions builds the .NET 10 API and executes a PostgreSQL-backed smoke suite. The suite covers clean schema initialization, readiness, seeded catalogue data, authentication, refresh-cookie rotation and logout, CORS Origin rejection, public enquiry creation, protected enquiry management, role and permission changes, stale-token rejection, account deactivation, category/service management, content publication, website settings, gallery publication boundaries and password-change token invalidation.

The workflow result is the authoritative CI status. A green build alone does not replace paired browser-to-API acceptance in an isolated staging environment.

## Remaining release dependencies and boundaries

- Gallery file upload and media lifecycle are not implemented. Current gallery entries reference HTTPS-hosted images. A production upload capability requires an approved object-storage provider, credentials, lifecycle/retention policy and malware/content validation.
- Password recovery by email is not implemented. It requires a verified transactional email provider, delivery monitoring and single-use expiring reset tokens.
- Profile editing is not implemented; the current profile workspace supports identity display and password change.
- No production secrets, live email credentials, media-storage credentials or deployment target are configured in this repository.
- SQL scripts are ordered and idempotent at the individual statement level, but there is not yet a migration-history ledger or automated upgrade runner for existing environments.
- Production release still requires backup/restore rehearsal, migration validation against a copy of production data, exact CORS/HTTPS configuration, secret-manager setup, paired staging acceptance and an approved deployment window.

No production deployment or production credential activation is performed by CI.
