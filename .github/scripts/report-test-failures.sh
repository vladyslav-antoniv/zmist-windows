#!/usr/bin/env bash
# Usage: report-test-failures.sh <test log>
# Turns each failed test of a `dotnet test` log into a GitHub error annotation (at most ten),
# which the public check-runs API shows without a token; job logs need one.
set -u
log="$1"
clean=$(sed -E 's/\x1B\[[0-9;?]*[A-Za-z]//g' "$log" | tr -d '\r')
encode() {
  local text="$1"
  text=${text//'%'/'%25'}
  text=${text//$'\n'/'%0A'}
  printf '%s' "$text"
}
count=0
while IFS= read -r line; do
  name=$(printf '%s' "$line" | sed -E 's/^[[:space:]]*failed[[:space:]]+//; s/[[:space:]]+\([0-9][^)]*\)[[:space:]]*$//')
  detail=$(printf '%s\n' "$clean" | grep -F -A 14 -- "$line" | tail -n +2 | head -c 3000)
  echo "::error title=$(encode "${name:0:200}")::$(encode "$detail")"
  count=$((count + 1))
  [ "$count" -ge 10 ] && break
done < <(printf '%s\n' "$clean" | grep -E '^[[:space:]]*failed ')
if [ "$count" -eq 0 ]; then
  tail_lines=$(printf '%s\n' "$clean" | grep -v '^[[:space:]]*$' | tail -n 40 | head -c 4000)
  echo "::error title=Tests failed (no test name found)::$(encode "$tail_lines")"
fi
