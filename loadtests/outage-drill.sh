#!/usr/bin/env bash
# Proves the outbox: RabbitMQ is DOWN when the payment succeeds, yet the email still arrives.
# Expects the stack from docker-compose.yml with the API on :8080 and Mailpit on :8025.
set -euo pipefail
B=${BASE_URL:-http://localhost:8080}
M=${MAILPIT_URL:-http://localhost:8025}
SECRET=${WEBHOOK_SECRET:-dev-webhook-secret-change-me}
SEAT=00000000-0000-0000-0005-000000000001   # E1, 80.00
OUTAGE_SECONDS=${OUTAGE_SECONDS:-20}
cd "$(dirname "$0")/.."

stats() { curl -s "$B/api/v1/admin/stats" | python3 -c '
import json, sys
d = json.load(sys.stdin)
print("confirmed=%s outboxPending=%s outboxPublished=%s emailsSent=%s" % (
    d["confirmedBookings"], d["outboxPending"], d["outboxPublished"], d["emailsSent"]))'; }
emails() { curl -s "$M/api/v1/messages" | python3 -c 'import json,sys;print(json.load(sys.stdin)["total"])'; }

curl -s -XPOST "$B/api/v1/admin/reset" >/dev/null
curl -s -XDELETE "$M/api/v1/messages" >/dev/null
BK=$(curl -s -XPOST "$B/api/v1/optimistic/seats/$SEAT/book" -H 'Content-Type: application/json' \
  -d '{"userId":"drill-user"}' | python3 -c 'import json,sys;print(json.load(sys.stdin)["bookingId"])')
echo "booked $BK"

echo ">>> stopping RabbitMQ"
docker compose stop rabbitmq >/dev/null

BODY="{\"bookingId\":\"$BK\",\"amount\":80.00,\"status\":\"succeeded\",\"providerReference\":\"pi_drill\"}"
SIG=$(printf '%s' "$BODY" | openssl dgst -sha256 -hmac "$SECRET" | awk '{print $2}')
CODE=$(curl -s -o /dev/null -w '%{http_code}' -XPOST "$B/api/v1/payments/callback" \
  -H 'Content-Type: application/json' -H "Idempotency-Key: pay-$BK" -H "X-Signature: $SIG" -d "$BODY")
echo "payment callback while broker is down -> HTTP $CODE"
[ "$CODE" = "200" ] || { echo "FAIL: expected 200"; docker compose start rabbitmq >/dev/null; exit 1; }
sleep 2
echo "during outage: $(stats), emails in Mailpit=$(emails)"

sleep "$OUTAGE_SECONDS"
echo ">>> starting RabbitMQ"
START=$(date +%s)
docker compose start rabbitmq >/dev/null

for _ in $(seq 1 90); do
  [ "$(emails)" -ge 1 ] && break
  sleep 1
done
echo "after recovery: $(stats), emails in Mailpit=$(emails)"
if [ "$(emails)" -ne 1 ]; then
  echo "FAIL: expected exactly 1 email, got $(emails)"
  exit 1
fi
echo "email delivered $(( $(date +%s) - START ))s after RabbitMQ was started"
