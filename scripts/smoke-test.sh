#!/usr/bin/env bash
set -euo pipefail

export ASPNETCORE_ENVIRONMENT=Production
export ASPNETCORE_URLS=http://127.0.0.1:5080
export ConnectionStrings__SmpDatabase="Host=127.0.0.1;Port=5432;Database=smp_test;Username=smp_test;Password=smp_test_pass"
export Jwt__Issuer="smp-ci"
export Jwt__Audience="smp-ci-website"
export Jwt__SigningKey="ci-only-signing-key-with-more-than-32-bytes"
export Cors__AllowedOrigins__0="http://127.0.0.1:3000"
export BootstrapAdmin__Email="ci-admin@example.test"
export BootstrapAdmin__FullName="CI Administrator"
export BootstrapAdmin__Password="Ci-Only-Strong-Password-123!"

psql "postgresql://smp_test:smp_test_pass@127.0.0.1:5432/smp_test" -v ON_ERROR_STOP=1 -f database/001_initial.sql

dotnet run --configuration Release --project src/Smp.Api/Smp.Api.csproj --no-build > /tmp/smp-api.log 2>&1 &
api_pid=$!
cleanup() { kill "$api_pid" 2>/dev/null || true; wait "$api_pid" 2>/dev/null || true; }
trap cleanup EXIT

for attempt in $(seq 1 40); do
  if curl --silent --fail http://127.0.0.1:5080/health/ready >/dev/null; then break; fi
  if ! kill -0 "$api_pid" 2>/dev/null; then cat /tmp/smp-api.log; exit 1; fi
  sleep 2
done
if ! curl --fail --silent http://127.0.0.1:5080/health/ready >/dev/null; then
  echo "API readiness failed. Application log:"
  cat /tmp/smp-api.log
  exit 1
fi

catalogue=$(curl --fail --silent http://127.0.0.1:5080/api/v1/catalog/categories)
category_count=$(printf '%s' "$catalogue" | jq 'length')
test "$category_count" -eq 10

login=$(curl --fail --silent -H 'Content-Type: application/json' \
  -d '{"email":"ci-admin@example.test","password":"Ci-Only-Strong-Password-123!"}' \
  http://127.0.0.1:5080/api/v1/auth/login)
token=$(printf '%s' "$login" | jq -r '.accessToken')
test -n "$token"
curl --fail --silent -H "Authorization: Bearer $token" http://127.0.0.1:5080/api/v1/auth/me >/dev/null

enquiry=$(curl --fail --silent -H 'Content-Type: application/json' \
  -d '{"name":"CI Smoke Test","email":"ci@example.test","phone":"9847158598","categorySlug":"insurance-services","preferredContactMethod":"phone","message":"Please contact me about the service.","consent":true}' \
  http://127.0.0.1:5080/api/v1/enquiries)
enquiry_id=$(printf '%s' "$enquiry" | jq -r '.enquiryId')
test -n "$enquiry_id"

admin_list=$(curl --fail --silent -H "Authorization: Bearer $token" http://127.0.0.1:5080/api/v1/admin/enquiries)
test "$(printf '%s' "$admin_list" | jq '.total')" -eq 1

curl --fail --silent -X PATCH -H 'Content-Type: application/json' -H "Authorization: Bearer $token" \
  -d '{"status":"in_progress","internalNotes":"CI verified workflow"}' \
  "http://127.0.0.1:5080/api/v1/admin/enquiries/$enquiry_id" >/dev/null

unauthorized_code=$(curl --silent --output /dev/null --write-out '%{http_code}' http://127.0.0.1:5080/api/v1/admin/enquiries)
test "$unauthorized_code" = "401"

echo "API startup and request log:"
cat /tmp/smp-api.log
echo "SMP backend smoke tests passed: ready, 10 seeded categories, login, profile, public enquiry, protected list/update, and anonymous denial."
