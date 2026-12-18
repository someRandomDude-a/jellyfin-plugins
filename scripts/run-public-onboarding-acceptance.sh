#!/bin/sh
set -eu
npm install --prefix /tmp/theme-runner --no-audit --no-fund --loglevel=error --update-notifier=false playwright@1.66.1
export NODE_PATH=/tmp/theme-runner/node_modules
exec node /checks/public-onboarding-acceptance.cjs
