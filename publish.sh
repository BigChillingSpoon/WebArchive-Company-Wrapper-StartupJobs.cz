#!/usr/bin/env bash
set -euo pipefail

RID=${1:?Usage: publish.sh <rid>  (win-x64|linux-x64|osx-x64|osx-arm64)}

cd "$(dirname "$0")"

# Not single-file: Playwright ships its own Node.js driver as a folder of real files
# (see publish/<rid>/.playwright), which single-file bundling cannot resolve at runtime.
# A self-contained folder is still fully portable — zip it and copy it anywhere.
dotnet publish "StartupJobs.App/StartupJobs.App.csproj" \
  -c Release \
  -r "$RID" \
  --self-contained true \
  -p:DebugType=None \
  -o "publish/$RID"

echo "Published to publish/$RID"
