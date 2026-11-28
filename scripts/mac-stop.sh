#!/bin/bash
cd "$(dirname "$0")/.."
for p in web worker temporal; do [ -f logs/$p.pid ] && pkill -P $(cat logs/$p.pid) 2>/dev/null; [ -f logs/$p.pid ] && kill $(cat logs/$p.pid) 2>/dev/null; rm -f logs/$p.pid; done
pkill -f QuickBite.Worker 2>/dev/null; pkill -f QuickBite.Web 2>/dev/null; echo stopped
