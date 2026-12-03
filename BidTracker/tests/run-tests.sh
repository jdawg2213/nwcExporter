#!/usr/bin/env bash
# Runs Bid Tracker end to end against the fake BuildingConnected API and sample SmartBid exports.
# Needs pwsh (PowerShell 7), python3 and curl.
set -euo pipefail
PWSH="${PWSH:-pwsh}"      # powershell on Windows tests Windows PowerShell 5.1
PYTHON="${PYTHON:-python3}"
here="$(cd "$(dirname "$0")" && pwd)"
export TRACKER_TEST_DIR="${TRACKER_TEST_DIR:-$(mktemp -d)}"
echo "Test folder: $TRACKER_TEST_DIR"
"$PYTHON" "$here/fake_bc.py" 9901 & server=$!
trap 'kill $server 2>/dev/null || true' EXIT
for i in $(seq 1 30); do curl -s --noproxy '*' -o /dev/null http://127.0.0.1:9901/_step?n=1 && break; sleep 0.3; done

"$PYTHON" "$here/make_smartbid_samples.py" "$TRACKER_TEST_DIR/sb" 1
echo "== login";    "$PWSH" -NoProfile -ExecutionPolicy Bypass -File "$here/harness.ps1" login
echo "== projects"; "$PWSH" -NoProfile -ExecutionPolicy Bypass -File "$here/harness.ps1" projects
echo "== sync 1";   "$PWSH" -NoProfile -ExecutionPolicy Bypass -File "$here/harness.ps1" sync
cp "$TRACKER_TEST_DIR/local/BidTracker/data/latest.json" "$TRACKER_TEST_DIR/latest-1.json"

curl -s --noproxy '*' http://127.0.0.1:9901/_step?n=2 >/dev/null
"$PYTHON" "$here/make_smartbid_samples.py" "$TRACKER_TEST_DIR/sb" 2
echo "== expire";   "$PWSH" -NoProfile -ExecutionPolicy Bypass -File "$here/harness.ps1" expire
echo "== sync 2";   "$PWSH" -NoProfile -ExecutionPolicy Bypass -File "$here/harness.ps1" sync

"$PYTHON" "$here/check_results.py" "$TRACKER_TEST_DIR"
