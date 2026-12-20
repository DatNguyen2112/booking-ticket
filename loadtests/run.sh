#!/usr/bin/env bash
# Runs the same-seat burst N times and prints one line per run.
# Usage: ./loadtests/run.sh [endpoint=naive] [runs=10] [vus=500]
# Expects the API on http://localhost:8080 (docker compose up -d).
set -euo pipefail
ENDPOINT="${1:-naive}"
RUNS="${2:-10}"
VUS="${3:-500}"
DIR="$(cd "$(dirname "$0")" && pwd)"

printf "%-4s %-10s %-10s %-8s %-8s %-10s\n" run succeeded bookings extra errors p95_ms
for i in $(seq 1 "$RUNS"); do
  out=$(docker run --rm --network host \
    -e BASE_URL=http://localhost:8080 -e ENDPOINT="$ENDPOINT" -e VUS="$VUS" \
    -v "$DIR":/scripts grafana/k6:latest run -q /scripts/double-booking.js 2>&1 || true)
  ok=$(grep -oE 'succeeded +: [0-9]+' <<<"$out" | grep -oE '[0-9]+$')
  total=$(grep -oE 'totalBookings=[0-9]+' <<<"$out" | cut -d= -f2)
  extra=$(grep -oE 'extraBookings=[0-9]+' <<<"$out" | cut -d= -f2)
  errs=$(grep -oE 'errors +: [0-9]+' <<<"$out" | grep -oE '[0-9]+$')
  p95=$(grep -oE 'p95 : [0-9.]+' <<<"$out" | grep -oE '[0-9.]+$')
  printf "%-4s %-10s %-10s %-8s %-8s %-10s\n" "$i" "$ok" "$total" "$extra" "$errs" "$p95"
  sleep 1
done
