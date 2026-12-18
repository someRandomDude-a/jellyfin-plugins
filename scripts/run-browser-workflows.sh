#!/bin/sh
set -eu
npm install --prefix /tmp/workflow-runner --ignore-scripts --no-audit --no-fund --loglevel=error --update-notifier=false playwright@1.66.1
export NODE_PATH=/tmp/workflow-runner/node_modules
exec node /checks/browser-workflows.cjs
