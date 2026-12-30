# SMP paired staging acceptance

## Purpose

This checklist is the release gate for the frontend and backend deployed together against an isolated PostgreSQL staging database. Repository CI is necessary but does not replace this real browser-to-API acceptance.

## Required staging configuration

- [ ] Frontend staging URL and API staging URL are known and use HTTPS.
- [ ] API `Cors:AllowedOrigins` contains only the exact frontend staging origin.
- [ ] PostgreSQL staging database is isolated from production and has a verified backup.
- [ ] SQL migrations `001_initial.sql` through `006_password_version.sql` are applied in order.
- [ ] JWT issuer, audience and signing key are unique staging values; signing key is at least 32 bytes.
- [ ] `AuthCookies:Secure=true`; cookie domain/path and SameSite behaviour match the deployed topology.
- [ ] Bootstrap credentials are provisioned through a secret manager, used once and removed from runtime configuration.
- [ ] No production credentials, customer records or real enquiry data are used in staging.

## Paired workflow acceptance

Use dedicated staging test accounts for Super Admin, Admin and Content Editor. Record the build SHA, tester, timestamp and evidence for each case.

### Authentication and sessions

- [ ] Login returns an access token and sets an HttpOnly refresh cookie.
- [ ] Refresh rotates the cookie; reuse of a consumed token is rejected and revokes its session family.
- [ ] Logout revokes the refresh session and clears the cookie.
- [ ] Requests from an untrusted Origin cannot refresh or log out a session.
- [ ] Password change verifies the current password, applies the password policy and invalidates old access and refresh tokens.
- [ ] Deactivated accounts, changed roles and changed role permissions invalidate old access tokens.
- [ ] Inactive accounts cannot log in or refresh.
- [ ] Rate limits return HTTP 429 after the configured threshold.

### Roles and user administration

- [ ] Super Admin can list, create, search and filter administrator accounts.
- [ ] Super Admin can change a user's role and activate/deactivate accounts.
- [ ] Role changes revoke the target user's active refresh sessions.
- [ ] Admin and Content Editor cannot access user or role administration without the relevant permission.
- [ ] Admin-managed roles cannot receive user, role or website-settings administration permissions.
- [ ] The last active Super Admin cannot be deactivated or downgraded.
- [ ] An administrator cannot deactivate or downgrade their own account.

### Website administration

- [ ] Categories: list, create, edit and publish/unpublish.
- [ ] Services: list, create, edit and publish/unpublish; category relationships persist.
- [ ] Enquiries: public submit, authenticated search/list, status update and internal notes.
- [ ] Gallery: add/edit/remove metadata, HTTPS URL validation, ordering and public/private publication.
- [ ] Pages: edit JSON content, save and verify published public content.
- [ ] Translations: save the translation object and verify persisted values.
- [ ] Settings: create/update JSON values and verify public/private visibility.
- [ ] Audit log: verify each supported mutation is recorded and visibility follows role permissions.
- [ ] Public endpoints do not expose private settings, unpublished pages or private gallery entries.

## Data and operational checks

- [ ] Repeat the core workflows after an API restart and confirm persisted data remains.
- [ ] Verify the API readiness endpoint fails when PostgreSQL is unavailable and recovers when it returns.
- [ ] Inspect application logs for unhandled exceptions, secret leakage, PII leakage and failed database operations.
- [ ] Confirm request IDs/correlation IDs allow an operator to trace failed requests.
- [ ] Confirm PostgreSQL backup and restore on an isolated test database.
- [ ] Confirm schema migration behaviour for both a clean database and a copy of the existing staging schema.

## Release decision

A release is accepted only when all applicable checkboxes above pass and the evidence is attached to the release record. A skipped item must have an owner, reason and explicit risk acceptance. Do not mark the release ready while an authentication, permission, data-integrity or public/private exposure check is failing.

## Known scope boundaries

- Gallery currently stores validated HTTPS image references and metadata. Binary upload/storage, malware scanning and media lifecycle management require an approved storage provider and credentials.
- Password recovery by email requires a configured transactional email provider and a reviewed single-use reset-token workflow.
- No staging deployment or production credential activation is performed by repository CI.
