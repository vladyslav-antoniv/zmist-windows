#!/usr/bin/env bash
# Usage: report-test-failures.sh <test log>
# Turns the failed tests of a `dotnet test` log into one GitHub error annotation, which the
# check-runs API shows without a token (job logs need one).
set -u
log="$1"
report=$(grep -n -A 12 -E '^\s*failed ' "$log" | head -c 60000)
if [ -z "$report" ]; then
  report=$(grep -n -B 2 -A 6 -E 'error |Error ' "$log" | head -c 60000)
fi
report=${report//'%'/'%25'}
report=${report//$'\r'/'%0D'}
report=${report//$'\n'/'%0A'}
echo "::error title=Test failures::${report}"
