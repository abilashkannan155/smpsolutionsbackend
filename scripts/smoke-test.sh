#!/usr/bin/env bash
set -euo pipefail

export ASPNETCORE_ENVIRONMENT=Production
export ASPNETCORE_URLS=http://127.0.0.1:5080
export ConnectionStrings__SmpDatabase="Host=127.0.0.1;Port=5432;Database=smp_test;Username=smp_test;Password=smp_test_pass"
export Jwt__Issuer="smp-ci"
export Jwt__Audience="smp-ci-website"
export Jwt__SigningKey="ci-only-signing-key-with-more-than-32-bytes"
export Cors__AllowedOrigins__0="http://127.0.0.1:3000"
export AuthCookies__Secure="false"
export BootstrapAdmin__Email="ci-admin@example.test"
export BootstrapAdmin__FullName="CI Administrator"
export BootstrapAdmin__Password="Ci-Only-Strong-Password-123!"

psql "postgresql://smp_test:smp_test_pass@127.0.0.1:5432/smp_test" -v ON_ERROR_STOP=1 -f database/001_initial.sql
psql "postgresql://smp_test:smp_test_pass@127.0.0.1:5432/smp_test" -v ON_ERROR_STOP=1 -f database/002_content_and_settings.sql
psql "postgresql://smp_test:smp_test_pass@127.0.0.1:5432/smp_test" -v ON_ERROR_STOP=1 -f database/003_role_permissions.sql
psql "postgresql://smp_test:smp_test_pass@127.0.0.1:5432/smp_test" -v ON_ERROR_STOP=1 -f database/004_auth_sessions.sql
psql "postgresql://smp_test:smp_test_pass@127.0.0.1:5432/smp_test" -v ON_ERROR_STOP=1 -f database/005_gallery_permission.sql
psql "postgresql://smp_test:smp_test_pass@127.0.0.1:5432/smp_test" -v ON_ERROR_STOP=1 -f database/006_password_version.sql
psql "postgresql://smp_test:smp_test_pass@127.0.0.1:5432/smp_test" -v ON_ERROR_STOP=1 -f database/007_homepage_cms.sql

# Verify the additive session schema is installed and indexed before API tests.
session_table_count="$(psql "postgresql://smp_test:smp_test_pass@127.0.0.1:5432/smp_test" -Atc "SELECT count(*) FROM information_schema.tables WHERE table_schema = current_schema() AND table_name = 'auth_sessions';")"
test "$session_table_count" -eq 1
session_index_count="$(psql "postgresql://smp_test:smp_test_pass@127.0.0.1:5432/smp_test" -Atc "SELECT count(*) FROM pg_indexes WHERE schemaname = current_schema() AND tablename = 'auth_sessions';")"
test "$session_index_count" -ge 3

dotnet run --configuration Release --project src/Smp.Api/Smp.Api.csproj --no-build > /tmp/smp-api.log 2>&1 &
api_pid=$!
cleanup() { kill "$api_pid" 2>/dev/null || true; wait "$api_pid" 2>/dev/null || true; }
trap cleanup EXIT

request() {
  local method="$1"; local url="$2"; local data="${3-}"; local token="${4-}"
  local response_file
  response_file="$(mktemp)"
  local args=(--silent --show-error --output "$response_file" --write-out '%{http_code}' --request "$method")
  if [[ -n "$data" ]]; then args+=(--header 'Content-Type: application/json' --data "$data"); fi
  if [[ -n "$token" ]]; then args+=(--header "Authorization: Bearer $token"); fi
  local code
  if ! code="$(curl "${args[@]}" "$url")"; then
    echo "HTTP request transport failed: $method $url" >&2
    cat "$response_file" >&2 || true
    cat /tmp/smp-api.log >&2 || true
    rm -f "$response_file"
    return 1
  fi
  printf '%s' "$code" > /tmp/smp-last-http-code
  cat "$response_file"
  rm -f "$response_file"
}

expect_status() {
  local expected="$1"; local actual="$2"; local label="$3"
  if [[ "$actual" != "$expected" ]]; then
    echo "Unexpected HTTP status for $label: expected $expected, got $actual" >&2
    echo "Application log:" >&2
    cat /tmp/smp-api.log >&2 || true
    return 1
  fi
}

for attempt in $(seq 1 40); do
  code="$(curl --silent --show-error --output /dev/null --write-out '%{http_code}' http://127.0.0.1:5080/health/ready || true)"
  if [[ "$code" == "200" ]]; then break; fi
  if ! kill -0 "$api_pid" 2>/dev/null; then cat /tmp/smp-api.log; exit 1; fi
  sleep 2
done
if [[ "${code:-}" != "200" ]]; then
  echo "API readiness failed: HTTP ${code:-no-response}. Application log:"
  cat /tmp/smp-api.log
  exit 1
fi

homepage="$(request GET http://127.0.0.1:5080/api/v1/content/pages/homepage)"
expect_status 200 "$(cat /tmp/smp-last-http-code)" "published homepage CMS document"
test "$(printf '%s' "$homepage" | jq -r '.slug')" = "homepage"
test "$(printf '%s' "$homepage" | jq -r '.contentJson | fromjson | .sections | length')" -eq 8
test "$(printf '%s' "$homepage" | jq -r '.contentJson | fromjson | .sections | map(select(.visible == true)) | length')" -eq 8
test "$(printf '%s' "$homepage" | jq -r '.contentJson | fromjson | .navigation | length')" -eq 5
test "$(printf '%s' "$homepage" | jq -r '.contentJson | fromjson | .brand.logoUrl')" = "/smp-brand.svg"
test "$(printf '%s' "$homepage" | jq -r '.contentJson | fromjson | .labels.footerServices')" = "Services"

catalogue="$(request GET http://127.0.0.1:5080/api/v1/catalog/categories)"
expect_status 200 "$(cat /tmp/smp-last-http-code)" "catalogue"
category_count="$(printf '%s' "$catalogue" | jq 'length')"
test "$category_count" -eq 10
service_count="$(printf '%s' "$catalogue" | jq '[.[].services[]] | length')"
test "$service_count" -eq 39

login="$(request POST http://127.0.0.1:5080/api/v1/auth/login '{"email":"ci-admin@example.test","password":"Ci-Only-Strong-Password-123!"}')"
expect_status 200 "$(cat /tmp/smp-last-http-code)" "login"
token="$(printf '%s' "$login" | jq -r '.accessToken')"
test -n "$token"
request GET http://127.0.0.1:5080/api/v1/auth/me "" "$token" >/dev/null
expect_status 200 "$(cat /tmp/smp-last-http-code)" "authenticated profile"

# Browser refresh-cookie lifecycle.
cookie_jar="$(mktemp)"
refresh_headers="$(mktemp)"
curl --silent --show-error --output /dev/null --dump-header "$refresh_headers" --cookie-jar "$cookie_jar" --header 'Content-Type: application/json' --header 'Origin: http://127.0.0.1:3000' --data '{"email":"ci-admin@example.test","password":"Ci-Only-Strong-Password-123!"}' http://127.0.0.1:5080/api/v1/auth/login
grep -qi '^Set-Cookie: smp_refresh=' "$refresh_headers"
grep -qi 'httponly' "$refresh_headers"
refresh_response="$(curl --silent --show-error --cookie "$cookie_jar" --cookie-jar "$cookie_jar" --header 'Origin: http://127.0.0.1:3000' --write-out '\n%{http_code}' --request POST http://127.0.0.1:5080/api/v1/auth/refresh)"
refresh_code="$(printf '%s' "$refresh_response" | tail -n1)"
expect_status 200 "$refresh_code" "refresh rotation"
rotated_access="$(printf '%s' "$refresh_response" | sed '$d' | jq -r '.accessToken')"
test -n "$rotated_access"
logout_code="$(curl --silent --show-error --output /dev/null --cookie "$cookie_jar" --cookie-jar "$cookie_jar" --header 'Origin: http://127.0.0.1:3000' --write-out '%{http_code}' --request POST http://127.0.0.1:5080/api/v1/auth/logout)"
expect_status 204 "$logout_code" "logout revocation"
after_logout="$(curl --silent --show-error --output /dev/null --cookie "$cookie_jar" --write-out '%{http_code}' --header 'Origin: http://127.0.0.1:3000' --request POST http://127.0.0.1:5080/api/v1/auth/refresh)"
expect_status 401 "$after_logout" "refresh after logout"
wrong_origin="$(curl --silent --show-error --output /dev/null --write-out '%{http_code}' --header 'Origin: https://attacker.example' --request POST http://127.0.0.1:5080/api/v1/auth/refresh)"
expect_status 403 "$wrong_origin" "refresh origin validation"
rm -f "$cookie_jar" "$refresh_headers"

enquiry="$(request POST http://127.0.0.1:5080/api/v1/enquiries '{"name":"CI Smoke Test","email":"ci@example.test","phone":"9847158598","categorySlug":"insurance-services","preferredContactMethod":"phone","message":"Please contact me about the service.","consent":true}')"
expect_status 201 "$(cat /tmp/smp-last-http-code)" "public enquiry"
enquiry_id="$(printf '%s' "$enquiry" | jq -r '.enquiryId')"
test -n "$enquiry_id"

admin_list="$(request GET http://127.0.0.1:5080/api/v1/admin/enquiries "" "$token")"
expect_status 200 "$(cat /tmp/smp-last-http-code)" "admin enquiry list"
test "$(printf '%s' "$admin_list" | jq '.total')" -eq 1

request PATCH "http://127.0.0.1:5080/api/v1/admin/enquiries/$enquiry_id" '{"status":"in_progress","internalNotes":"CI verified workflow"}' "$token" >/dev/null
expect_status 200 "$(cat /tmp/smp-last-http-code)" "admin enquiry update"

request GET http://127.0.0.1:5080/api/v1/admin/enquiries >/dev/null
expect_status 401 "$(cat /tmp/smp-last-http-code)" "anonymous admin denial"

echo "API startup and request log:"
cat /tmp/smp-api.log

echo "SMP backend smoke tests passed: ready, 10 seeded categories, login, profile, public enquiry, protected list/update, and anonymous denial."

# Category, service, role and audit administration workflows.
roles="$(request GET http://127.0.0.1:5080/api/v1/admin/roles/ "" "$token")"
expect_status 200 "$(cat /tmp/smp-last-http-code)" "role catalogue"
test "$(printf '%s' "$roles" | jq 'length')" -eq 3
updated_role="$(request PUT http://127.0.0.1:5080/api/v1/admin/roles/content_editor/permissions '{"permissions":["view_content_management","view_audit_logs"]}' "$token")"
expect_status 200 "$(cat /tmp/smp-last-http-code)" "role permissions update"
test "$(printf '%s' "$updated_role" | jq '.permissions | length')" -eq 2
roles_after="$(request GET http://127.0.0.1:5080/api/v1/admin/roles/ "" "$token")"
expect_status 200 "$(cat /tmp/smp-last-http-code)" "role permissions persisted"
test "$(printf '%s' "$roles_after" | jq '[.[] | select(.role == "content_editor")][0].permissions | length')" -eq 2

# Role isolation and stale-token invalidation.
created_editor="$(request POST http://127.0.0.1:5080/api/v1/admin/users/ '{"fullName":"CI Content Editor","email":"ci-editor@example.test","password":"Ci-Editor-Strong-Password-123!","role":"content_editor"}' "$token")"
expect_status 201 "$(cat /tmp/smp-last-http-code)" "content editor creation"
editor_login="$(request POST http://127.0.0.1:5080/api/v1/auth/login '{"email":"ci-editor@example.test","password":"Ci-Editor-Strong-Password-123!"}')"
expect_status 200 "$(cat /tmp/smp-last-http-code)" "content editor login"
editor_token="$(printf '%s' "$editor_login" | jq -r '.accessToken')"
test -n "$editor_token"
request GET http://127.0.0.1:5080/api/v1/admin/roles/ "" "$editor_token" >/dev/null
expect_status 403 "$(cat /tmp/smp-last-http-code)" "content editor role administration denial"
request GET http://127.0.0.1:5080/api/v1/admin/audit-logs "" "$editor_token" >/dev/null
expect_status 200 "$(cat /tmp/smp-last-http-code)" "content editor permitted audit log access"
request PUT http://127.0.0.1:5080/api/v1/admin/roles/content_editor/permissions '{"permissions":["view_content_management"]}' "$token" >/dev/null
expect_status 200 "$(cat /tmp/smp-last-http-code)" "content editor permission revocation"
request GET http://127.0.0.1:5080/api/v1/admin/audit-logs "" "$editor_token" >/dev/null
expect_status 401 "$(cat /tmp/smp-last-http-code)" "stale token invalidation after permission change"
editor_relogin="$(request POST http://127.0.0.1:5080/api/v1/auth/login '{"email":"ci-editor@example.test","password":"Ci-Editor-Strong-Password-123!"}')"
expect_status 200 "$(cat /tmp/smp-last-http-code)" "content editor relogin after permission change"
editor_new_token="$(printf '%s' "$editor_relogin" | jq -r '.accessToken')"
request GET http://127.0.0.1:5080/api/v1/admin/audit-logs "" "$editor_new_token" >/dev/null
expect_status 403 "$(cat /tmp/smp-last-http-code)" "revoked permission denied after relogin"

editor_id="$(printf '%s' "$created_editor" | jq -r '.id')"
request PATCH "http://127.0.0.1:5080/api/v1/admin/users/$editor_id/status" '{"isActive":false}' "$token" >/dev/null
expect_status 200 "$(cat /tmp/smp-last-http-code)" "content editor deactivation"
request GET http://127.0.0.1:5080/api/v1/auth/me "" "$editor_new_token" >/dev/null
expect_status 401 "$(cat /tmp/smp-last-http-code)" "inactive account token invalidation"




forbidden_role="$(request PUT http://127.0.0.1:5080/api/v1/admin/roles/content_editor/permissions '{"permissions":["manage_roles"]}' "$token")"
expect_status 400 "$(cat /tmp/smp-last-http-code)" "restricted role permission denial"

empty_role="$(request PUT http://127.0.0.1:5080/api/v1/admin/roles/content_editor/permissions '{"permissions":[]}' "$token")"
expect_status 400 "$(cat /tmp/smp-last-http-code)" "empty role permission denial"


category_list="$(request GET http://127.0.0.1:5080/api/v1/admin/categories/ "" "$token")"
expect_status 200 "$(cat /tmp/smp-last-http-code)" "admin category list"
test "$(printf '%s' "$category_list" | jq 'length')" -eq 10

new_category="$(request POST http://127.0.0.1:5080/api/v1/admin/categories/ '{"slug":"ci-test-category","nameEn":"CI Test Category","nameMl":"സിഐ പരീക്ഷണ വിഭാഗം","summaryEn":"Created by automated integration tests.","summaryMl":"ഓട്ടോമേറ്റഡ് പരിശോധനയ്ക്കായി സൃഷ്ടിച്ചത്.","isPublished":true,"sortOrder":999}' "$token")"
expect_status 201 "$(cat /tmp/smp-last-http-code)" "category create"
category_id="$(printf '%s' "$new_category" | jq -r '.id')"
test -n "$category_id"

new_service="$(request POST http://127.0.0.1:5080/api/v1/admin/services/ "{\"categoryId\":\"$category_id\",\"slug\":\"ci-test-service\",\"nameEn\":\"CI Test Service\",\"nameMl\":\"സിഐ പരീക്ഷണ സേവനം\",\"isPublished\":true,\"sortOrder\":1}" "$token")"
expect_status 201 "$(cat /tmp/smp-last-http-code)" "service create"
service_id="$(printf '%s' "$new_service" | jq -r '.id')"
test -n "$service_id"

updated_category="$(request PUT "http://127.0.0.1:5080/api/v1/admin/categories/$category_id" '{"slug":"ci-test-category","nameEn":"CI Test Category Updated","nameMl":"സിഐ പരീക്ഷണ വിഭാഗം പുതുക്കി","summaryEn":"Updated by automated integration tests.","summaryMl":"ഓട്ടോമേറ്റഡ് പരിശോധനയിലൂടെ പുതുക്കിയത്.","isPublished":true,"sortOrder":998}' "$token")"
expect_status 200 "$(cat /tmp/smp-last-http-code)" "category update"

audit="$(request GET "http://127.0.0.1:5080/api/v1/admin/audit-logs?action=category.created" "" "$token")"
expect_status 200 "$(cat /tmp/smp-last-http-code)" "audit log list"
test "$(printf '%s' "$audit" | jq '.total')" -ge 1

request GET http://127.0.0.1:5080/api/v1/admin/categories/ >/dev/null
expect_status 401 "$(cat /tmp/smp-last-http-code)" "anonymous category denial"

# Content pages and website settings.
page="$(request PUT http://127.0.0.1:5080/api/v1/admin/content/pages/ci-home '{"title":"CI Home Page","contentJson":"{\"hero\":{\"heading\":\"Welcome to SMP\"}}","isPublished":true}' "$token")"
expect_status 200 "$(cat /tmp/smp-last-http-code)" "content page save"
public_page="$(request GET http://127.0.0.1:5080/api/v1/content/pages/ci-home)"
expect_status 200 "$(cat /tmp/smp-last-http-code)" "public content page"
test "$(printf '%s' "$public_page" | jq -r '.title')" = "CI Home Page"

request PUT http://127.0.0.1:5080/api/v1/admin/settings/site.brand '{"valueJson":"{\"companyName\":\"SMP Solutions & Retreats\"}","isPublic":true}' "$token" >/dev/null
expect_status 200 "$(cat /tmp/smp-last-http-code)" "website setting save"
public_settings="$(request GET http://127.0.0.1:5080/api/v1/settings/public)"
expect_status 200 "$(cat /tmp/smp-last-http-code)" "public settings"
test "$(printf '%s' "$public_settings" | jq '[.[] | select(.key == "site.brand")] | length')" -eq 1

# Gallery metadata CRUD and publication boundary.
invalid_gallery="$(request PUT http://127.0.0.1:5080/api/v1/admin/gallery/ '{"itemsJson":"[{\"id\":\"bad\",\"title\":\"Bad\",\"imageUrl\":\"http://example.test/a.jpg\",\"altText\":\"Alt\",\"sortOrder\":0}]","isPublic":true}' "$token")"
expect_status 400 "$(cat /tmp/smp-last-http-code)" "gallery rejects non-HTTPS image URLs"
gallery_payload='[{"id":"ci-gallery-1","title":"CI Gallery Image","imageUrl":"https://images.example.test/smp-ci.jpg","altText":"A sample SMP retreat image","caption":"CI gallery item","sortOrder":1}]'
gallery_saved="$(request PUT http://127.0.0.1:5080/api/v1/admin/gallery/ "{\"itemsJson\":$(printf '%s' "$gallery_payload" | jq -Rs .),\"isPublic\":true}" "$token")"
expect_status 200 "$(cat /tmp/smp-last-http-code)" "gallery save"
gallery_admin="$(request GET http://127.0.0.1:5080/api/v1/admin/gallery/ "" "$token")"
expect_status 200 "$(cat /tmp/smp-last-http-code)" "admin gallery read"
test "$(printf '%s' "$gallery_admin" | jq -r '.itemsJson | fromjson | length')" -eq 1
gallery_public="$(request GET http://127.0.0.1:5080/api/v1/gallery)"
expect_status 200 "$(cat /tmp/smp-last-http-code)" "public gallery read"
test "$(printf '%s' "$gallery_public" | jq -r '.itemsJson | fromjson | length')" -eq 1
request PUT http://127.0.0.1:5080/api/v1/admin/gallery/ '{"itemsJson":"[]","isPublic":false}' "$token" >/dev/null
expect_status 200 "$(cat /tmp/smp-last-http-code)" "gallery unpublish"
gallery_private="$(request GET http://127.0.0.1:5080/api/v1/gallery)"
expect_status 200 "$(cat /tmp/smp-last-http-code)" "private gallery public endpoint"
test "$(printf '%s' "$gallery_private" | jq -r '.itemsJson | fromjson | length')" -eq 0

# Translation management persistence and public exposure.
translation_payload='{"en":{"site.title":"SMP Solutions & Retreats"},"ml":{"site.title":"എസ്.എം.പി സൊല്യൂഷൻസ്"}}'
translation_saved="$(request PUT http://127.0.0.1:5080/api/v1/admin/translations/ "{\"valueJson\":$(printf '%s' "$translation_payload" | jq -Rs .),\"isPublic\":true}" "$token")"
expect_status 200 "$(cat /tmp/smp-last-http-code)" "translation save"
translation_loaded="$(request GET http://127.0.0.1:5080/api/v1/admin/translations/ "" "$token")"
expect_status 200 "$(cat /tmp/smp-last-http-code)" "translation admin read"
test "$(printf '%s' "$translation_loaded" | jq -r '.valueJson | fromjson | .en["site.title"]')" = "SMP Solutions & Retreats"

# Password change must revoke refresh sessions and invalidate already-issued access tokens.
new_password="${BootstrapAdmin__Password}-Changed-456A"
password_change="$(request POST http://127.0.0.1:5080/api/v1/auth/change-password "{\"currentPassword\":\"$BootstrapAdmin__Password\",\"newPassword\":\"$new_password\"}" "$token")"
expect_status 200 "$(cat /tmp/smp-last-http-code)" "authenticated password change"
request GET http://127.0.0.1:5080/api/v1/auth/me "" "$token" >/dev/null
expect_status 401 "$(cat /tmp/smp-last-http-code)" "old access token rejected after password change"
new_login="$(request POST http://127.0.0.1:5080/api/v1/auth/login "{\"email\":\"$BootstrapAdmin__Email\",\"password\":\"$new_password\"}")"
expect_status 200 "$(cat /tmp/smp-last-http-code)" "login with changed password"
new_token="$(printf '%s' "$new_login" | jq -r '.accessToken')"
test -n "$new_token"
request GET http://127.0.0.1:5080/api/v1/auth/me "" "$new_token" >/dev/null
expect_status 200 "$(cat /tmp/smp-last-http-code)" "new access token accepted after password change"
