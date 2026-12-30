#!/bin/bash
# StreamVault - Run one service on the host
#
# Usage: ./scripts/run-local.sh [--print-env] <service>
#
# Loads .env, exports the secrets and localhost connection URLs under the names
# the service reads, then starts it with go run, dotnet run or cargo run.
# A variable that is already set is never overwritten.
#   --print-env   show what would be exported (secrets masked) and exit
#
# Set ENV_FILE to read a file other than the .env in the repository root.
#
# Before you start:
#   - Start the stack, then free the port: docker compose stop <service>
#   - The gateway container takes addresses from Consul, and Consul cannot reach
#     a service on the host: its check stays critical and the gateway answers 502
#     or 503. To go through the gateway, run the gateway on the host too.
#   - A gateway on the host does not use Consul, because the container names do
#     not resolve there. It reaches every service on its localhost port. When you
#     run user-service or catalog-service on the host, set
#     GATEWAY_USER_SERVICE_URL=http://localhost:8080 or
#     GATEWAY_CATALOG_SERVICE_URL=http://localhost:5100 for the gateway.
#   - Stop a host service before you start its container again. Both have the same
#     id in Consul, so the one that stops last removes the entry of the other.

set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
ENV_FILE="${ENV_FILE:-$ROOT_DIR/.env}"

# shellcheck source=scripts/lib-env.sh
source "$ROOT_DIR/scripts/lib-env.sh"

SERVICES="gateway user-service catalog-service subscription-service
streaming-service search-service recommendation-service notification-service
encoding-service"

die() {
  echo "ERROR: $*" >&2
  exit 1
}

usage() {
  echo "Usage: ./scripts/run-local.sh [--print-env] <service>"
  echo "Services:" $SERVICES
}

PRINT_ENV=0
SERVICE=

for arg in "$@"; do
  case $arg in
    --print-env) PRINT_ENV=1 ;;
    -h | --help)
      usage
      exit 0
      ;;
    -*) die "unknown option: $arg" ;;
    *)
      [[ -z $SERVICE ]] || die "give exactly one service"
      SERVICE=$arg
      ;;
  esac
done

if [[ -z $SERVICE ]]; then
  usage >&2
  exit 1
fi

[[ " $(echo $SERVICES) " == *" $SERVICE "* ]] ||
  die "unknown service '$SERVICE'. Services: $(echo $SERVICES)"
[[ -f $ENV_FILE ]] ||
  die "$ENV_FILE not found. Copy .env.example to .env and fill in the secrets."

load_env_file "$ENV_FILE"

EXPORTED=()

# set_env <name> <value> [shown]
# "shown" replaces the value in --print-env output.
set_env() {
  local name=$1 value=$2 shown=${3-$2}

  if [[ -n ${!name+x} ]]; then
    EXPORTED+=("$name=<already set, kept>")
  else
    export "$name=$value"
    EXPORTED+=("$name=$shown")
  fi
}

require() {
  [[ -n ${!1:-} ]] || die "$1 is not set. Add it to $ENV_FILE."
}

# set_secret <name> <source variable>
set_secret() {
  require "$2"
  set_env "$1" "${!2}" '****'
}

# set_rabbitmq_url <name>
set_rabbitmq_url() {
  require RABBITMQ_PASS
  local user
  user=$(url_encode "${RABBITMQ_USER:-streamvault}")
  set_env "$1" \
    "amqp://$user:$(url_encode "$RABBITMQ_PASS")@localhost:5672/%2f" \
    "amqp://$user:****@localhost:5672/%2f"
}

# set_connection_string <database>   (.NET services, Npgsql format)
set_connection_string() {
  require POSTGRES_PASSWORD
  local user=${POSTGRES_USER:-streamvault}
  # Double quotes keep characters such as ';' inside the value.
  local quote='"' doubled='""'
  local prefix="Host=localhost;Port=5432;Database=$1"
  set_env ConnectionStrings__DefaultConnection \
    "$prefix;Username=\"${user//$quote/$doubled}\";Password=\"${POSTGRES_PASSWORD//$quote/$doubled}\"" \
    "$prefix;Username=\"$user\";Password=****"
}

# TRACING_ENABLED means the same as it does for docker compose.
set_tracing() {
  if [[ -n ${TRACING_ENABLED:-} ]]; then
    set_env "$1" "$TRACING_ENABLED"
  fi
}

# set_dotnet [port]
# No port: the service takes its addresses from Kestrel:Endpoints.
set_dotnet() {
  set_env ASPNETCORE_ENVIRONMENT Development
  if [[ -n ${1:-} ]]; then
    set_env ASPNETCORE_URLS "http://localhost:$1"
  fi
  set_rabbitmq_url RabbitMQ__ConnectionString
  set_tracing OpenTelemetry__Enabled
}

# run_go <directory> <command name>
# Without cgo, as in the Dockerfiles. Then macOS needs no working C linker.
run_go() {
  set_env CGO_ENABLED 0
  WORK_DIR=$1
  COMMAND=(go run "./cmd/$2")
}

# run_dotnet <directory> <project name>
# The project directory is the working directory so appsettings.json is found.
# The launch profile is skipped because it would override the port.
run_dotnet() {
  WORK_DIR=$1/src/$2.Api
  COMMAND=(dotnet run --no-launch-profile)
}

case $SERVICE in
  gateway)
    set_secret GATEWAY_JWT_SECRET JWT_SECRET
    # 8080 belongs to a user-service running on the host.
    set_env GATEWAY_SERVER_PORT 8081
    set_env GATEWAY_USER_SERVICE_URL http://localhost:5001
    set_env GATEWAY_CATALOG_SERVICE_URL http://localhost:5002
    set_env GATEWAY_STREAMING_SERVICE_URL http://localhost:5003
    set_env GATEWAY_ENCODING_SERVICE_URL http://localhost:5004
    set_env GATEWAY_SEARCH_SERVICE_URL http://localhost:5005
    set_env GATEWAY_RECOMMENDATION_SERVICE_URL http://localhost:5006
    set_env GATEWAY_SUBSCRIPTION_SERVICE_URL http://localhost:5007
    set_env GATEWAY_NOTIFICATION_SERVICE_URL http://localhost:5008
    set_tracing GATEWAY_OTEL_ENABLED
    run_go gateway gateway
    ;;
  user-service)
    set_secret Jwt__Secret JWT_SECRET
    set_connection_string streamvault_users
    # Same as docker-compose.override.yml: seed the demo accounts.
    set_env Seed__DemoUsers true
    set_secret Seed__DemoPassword SEED_DEMO_PASSWORD
    set_env Kestrel__Endpoints__Http__Url http://localhost:8080
    set_env Kestrel__Endpoints__Grpc__Url http://localhost:50056
    set_dotnet
    run_dotnet services/user-service UserService
    ;;
  catalog-service)
    set_dotnet 5100
    run_dotnet services/catalog-service CatalogService
    ;;
  subscription-service)
    set_connection_string streamvault_subscriptions
    set_dotnet 5007
    run_dotnet services/subscription-service SubscriptionService
    ;;
  streaming-service)
    set_secret STREAMING_MINIO_ACCESS_KEY MINIO_ACCESS_KEY
    set_secret STREAMING_MINIO_SECRET_KEY MINIO_SECRET_KEY
    set_rabbitmq_url STREAMING_RABBITMQ_URL
    set_tracing STREAMING_OTEL_ENABLED
    run_go services/streaming-service streaming
    ;;
  search-service)
    set_rabbitmq_url SEARCH_RABBITMQ_URL
    set_tracing SEARCH_OTEL_ENABLED
    run_go services/search-service search
    ;;
  recommendation-service)
    require POSTGRES_PASSWORD
    pg_user=$(url_encode "${POSTGRES_USER:-streamvault}")
    pg_target="localhost:5432/streamvault_recommendations"
    set_env RECOMMENDATION_POSTGRES_URL \
      "postgres://$pg_user:$(url_encode "$POSTGRES_PASSWORD")@$pg_target" \
      "postgres://$pg_user:****@$pg_target"
    set_rabbitmq_url RECOMMENDATION_RABBITMQ_URL
    set_tracing RECOMMENDATION_OTEL_ENABLED
    run_go services/recommendation-service recommendation
    ;;
  notification-service)
    set_secret NOTIFICATION_JWT_SECRET JWT_SECRET
    set_rabbitmq_url NOTIFICATION_RABBITMQ_URL
    set_tracing NOTIFICATION_OTEL_ENABLED
    run_go services/notification-service notification
    ;;
  encoding-service)
    set_secret ENCODING_MINIO__ACCESS_KEY MINIO_ACCESS_KEY
    set_secret ENCODING_MINIO__SECRET_KEY MINIO_SECRET_KEY
    set_rabbitmq_url ENCODING_RABBITMQ__URL
    # config.toml holds the Linux container paths; use the ones on PATH.
    set_env ENCODING_ENCODING__FFMPEG_PATH ffmpeg
    set_env ENCODING_ENCODING__FFPROBE_PATH ffprobe
    if [[ -n ${ENCODING_MAX_CONCURRENT_JOBS:-} ]]; then
      set_env ENCODING_ENCODING__MAX_CONCURRENT_JOBS "$ENCODING_MAX_CONCURRENT_JOBS"
    fi
    set_tracing ENCODING_TELEMETRY__ENABLED
    WORK_DIR=services/encoding-service
    COMMAND=(cargo run)
    ;;
esac

if [[ $PRINT_ENV -eq 1 ]]; then
  printf '%s\n' "${EXPORTED[@]}"
  echo "# in $WORK_DIR: ${COMMAND[*]}"
  exit 0
fi

command -v "${COMMAND[0]}" >/dev/null || die "'${COMMAND[0]}' is not installed or not on PATH."

if [[ $SERVICE == encoding-service ]]; then
  command -v protoc >/dev/null || die "'protoc' is not installed or not on PATH."
  # build.rs reads the protos from the service directory (git-ignored there,
  # and copied the same way by the Docker build). -p keeps the timestamps so
  # an unchanged proto does not trigger a rebuild.
  mkdir -p "$ROOT_DIR/$WORK_DIR/proto"
  cp -rp "$ROOT_DIR/proto/." "$ROOT_DIR/$WORK_DIR/proto/"

  for tool in "${ENCODING_ENCODING__FFMPEG_PATH}" "${ENCODING_ENCODING__FFPROBE_PATH}"; do
    command -v "$tool" >/dev/null || die "'$tool' not found. Install FFmpeg and add it to PATH."
  done
fi

cd "$ROOT_DIR/$WORK_DIR"
exec "${COMMAND[@]}"
