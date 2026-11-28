#!/bin/bash
# Starts Temporal dev server + worker + web in the background. Logs in logs/. Stop with scripts/mac-stop.sh
cd "$(dirname "$0")/.."; mkdir -p logs
export DOTNET_ROOT="$HOME/.dotnet"; export PATH="$HOME/.dotnet:$HOME/.temporalio/bin:$PATH"
nohup temporal server start-dev --db-filename logs/quickbite.db > logs/temporal.log 2>&1 & echo $! > logs/temporal.pid
sleep 5
nohup dotnet run --project src/QuickBite.Worker > logs/worker.log 2>&1 & echo $! > logs/worker.pid
nohup dotnet run --project src/QuickBite.Web > logs/web.log 2>&1 & echo $! > logs/web.pid
echo "Temporal UI : http://localhost:8233"; echo "QuickBite   : http://localhost:5190"
