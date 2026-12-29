#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/.." && pwd)"
cd "$REPO_ROOT"

if [ -n "${TEST_SQLSERVER_CONNECTION_STRING:-}" ]; then
  echo "Using preconfigured TEST_SQLSERVER_CONNECTION_STRING..."
  exec dotnet run --project Tests/HospitalManagement.Tests/HospitalManagement.Tests.csproj < /dev/null
fi

RUNTIME=""
if command -v docker >/dev/null 2>&1 && docker info >/dev/null 2>&1; then
  RUNTIME="docker"
elif command -v podman >/dev/null 2>&1; then
  RUNTIME="podman"
else
  echo "Error: Neither running Docker nor Podman found, and TEST_SQLSERVER_CONNECTION_STRING is unset." >&2
  exit 1
fi

SA_PASSWORD="${MSSQL_SA_PASSWORD:-SqlVerify#2026!Strong}"
HOST_PORT="${MSSQL_TEST_PORT:-14339}"
CONTAINER_NAME="qlbenhvien-mssql-test-$$"
IMAGE="${MSSQL_IMAGE:-mcr.microsoft.com/mssql/server:2022-latest}"
PLATFORM_ARGS=()

if [ "$(uname -m)" = "arm64" ] || [ "$(uname -m)" = "aarch64" ]; then
  PLATFORM_ARGS=(--platform linux/amd64)
fi

cleanup() {
  "$RUNTIME" rm -f "$CONTAINER_NAME" >/dev/null 2>&1 || true
}
trap cleanup EXIT

echo "Starting temporary SQL Server container ($CONTAINER_NAME) via $RUNTIME on 127.0.0.1:$HOST_PORT..."
"$RUNTIME" run -d \
  "${PLATFORM_ARGS[@]}" \
  --name "$CONTAINER_NAME" \
  -p "127.0.0.1:${HOST_PORT}:1433" \
  -e ACCEPT_EULA=Y \
  -e MSSQL_PID=Developer \
  -e "MSSQL_SA_PASSWORD=${SA_PASSWORD}" \
  "$IMAGE" >/dev/null

echo "Waiting for SQL Server engine readiness..."
READY=0
for _ in $(seq 1 60); do
  if "$RUNTIME" logs "$CONTAINER_NAME" 2>&1 | grep -q "SQL Server is now ready for client connections"; then
    READY=1
    break
  fi
  sleep 2
done

if [ "$READY" -ne 1 ]; then
  echo "Error: SQL Server container failed to become ready within 120s." >&2
  "$RUNTIME" logs "$CONTAINER_NAME" >&2 || true
  exit 1
fi

# Give system database recovery a brief moment to settle after listener readiness.
sleep 3

export TEST_SQLSERVER_CONNECTION_STRING="Server=127.0.0.1,${HOST_PORT};Database=master;User Id=sa;Password=${SA_PASSWORD};TrustServerCertificate=True;MultipleActiveResultSets=True"
dotnet run --project Tests/HospitalManagement.Tests/HospitalManagement.Tests.csproj < /dev/null
