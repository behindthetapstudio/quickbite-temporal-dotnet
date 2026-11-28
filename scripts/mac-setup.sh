#!/bin/bash
# QuickBite: one-time Mac setup + build. Writes everything to logs/ so Claude can read it.
cd "$(dirname "$0")/.."; mkdir -p logs; LOG=logs/setup.log; : > $LOG
exec > >(tee -a $LOG) 2>&1
echo "== $(date) | $(uname -m) | macOS $(sw_vers -productVersion)"
export DOTNET_ROOT="$HOME/.dotnet"; export PATH="$HOME/.dotnet:$HOME/.temporalio/bin:$PATH"
if ! dotnet --list-sdks 2>/dev/null | grep -q '^10\.'; then
  echo "== Installing .NET 10 SDK into ~/.dotnet"
  curl -sSL https://dot.net/v1/dotnet-install.sh -o /tmp/dotnet-install.sh && bash /tmp/dotnet-install.sh --channel 10.0
fi
if ! command -v temporal >/dev/null; then
  echo "== Installing Temporal CLI into ~/.temporalio/bin"
  curl -sSf https://temporal.download/cli.sh | sh
fi
grep -q '.temporalio/bin' ~/.zshrc 2>/dev/null || echo 'export DOTNET_ROOT="$HOME/.dotnet"; export PATH="$HOME/.dotnet:$HOME/.temporalio/bin:$PATH"' >> ~/.zshrc
echo "== Versions"; dotnet --version; temporal --version
echo "== Building"; dotnet build QuickBite.slnx -nologo -clp:NoSummary 2>&1 | tail -60
echo "== BUILD EXIT ${PIPESTATUS[0]}"
echo "== DONE"
