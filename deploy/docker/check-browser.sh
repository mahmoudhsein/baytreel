#!/usr/bin/env bash
# Fails when the worker image can't start its headless Chromium (missing browser or system library),
# which would make website syncs of JavaScript sites fail with render_unavailable.
# Usage: deploy/docker/check-browser.sh <image>
set -euo pipefail
image="$1"
docker run --rm --entrypoint /app/.playwright/node/linux-x64/node "$image" -e "
  const { chromium } = require('/app/.playwright/package');
  chromium.launch().then(async b => { const p = await b.newPage(); await p.setContent('<p>ok</p>');
    console.log('$image: headless browser ' + b.version() + ' renders: ' + await p.textContent('p')); await b.close(); })
  .catch(e => { console.error('::error::$image: the headless browser could not start: ' + e.message); process.exit(1); });"
