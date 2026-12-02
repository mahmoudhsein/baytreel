#!/usr/bin/env bash
# Fails when an image lacks a shared framework its app needs, e.g. a worker built on the plain
# .NET runtime image while it references ASP.NET Core ("You must install or update .NET").
# Usage: deploy/docker/check-runtime.sh <image> <App.dll>
set -euo pipefail
image="$1"
app="${2%.dll}"

config=$(docker run --rm --entrypoint cat "$image" "/app/$app.runtimeconfig.json")
runtimes=$(docker run --rm --entrypoint dotnet "$image" --list-runtimes)
needed=$(echo "$config" | grep -o '"name": *"[^"]*"' | sed 's/.*"\([^"]*\)"$/\1/')

status=0
for framework in $needed; do
  if echo "$runtimes" | grep -q "^$framework "; then
    echo "$image: $framework present"
  else
    echo "::error::$image: $app needs the $framework shared framework, which the image doesn't have."
    status=1
  fi
done
exit $status
