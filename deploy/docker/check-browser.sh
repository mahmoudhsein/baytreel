#!/usr/bin/env bash
# Fails when the worker image can't start its headless Chromium (missing browser or system library),
# which would make website syncs of JavaScript sites fail with render_unavailable.
# Runs as the image's user with every capability dropped, as Azure Container Apps does: Docker's
# defaults (DAC_OVERRIDE) would let the app user run files only root may execute.
# Usage: deploy/docker/check-browser.sh <image>
set -euo pipefail
image="$1"
docker run --rm --cap-drop ALL --security-opt no-new-privileges --entrypoint /app/.playwright/node/linux-x64/node "$image" -e "
  const { chromium } = require('/app/.playwright/package');
  chromium.launch().then(async b => { const p = await b.newPage(); await p.setContent('<p>ok</p>');
    console.log('$image: headless browser ' + b.version() + ' renders: ' + await p.textContent('p')); await b.close(); })
  .catch(e => { console.error('::error::$image: the headless browser could not start: ' + e.message); process.exit(1); });"
