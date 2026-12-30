#!/bin/bash
# StreamVault - republish the catalog to the recommendation service
#
# Catalog events published before the payload fix ended up in the dead-letter
# queue, so recommendation has no content_features for that content. This reads
# every movie and series from the catalog API and sends a catalog.content.created
# event for each one to the recommendation.catalog queue only. Notifications are
# not sent: nothing goes through the catalog.events exchange. It is safe to run
# again. Search is filled separately by scripts/seed-search-index.sh.
#
# The old messages stay in streamvault.dead-letters; this script does not touch
# that queue. To look at them without removing any:
#
#   curl -u "$RABBITMQ_USER:$RABBITMQ_PASS" -H 'Content-Type: application/json' \
#     -d '{"count":100,"ackmode":"ack_requeue_true","encoding":"auto"}' \
#     http://localhost:15672/api/queues/%2f/streamvault.dead-letters/get
#
# The x-death header of each message names the queue it came from. Messages from
# search.catalog-sync, recommendation.catalog and notification.content are old
# catalog events and are not worth replaying. Look into anything else first,
# because emptying the queue removes every message in it:
#
#   curl -u "$RABBITMQ_USER:$RABBITMQ_PASS" -X DELETE \
#     http://localhost:15672/api/queues/%2f/streamvault.dead-letters/contents
#
# Needs curl, jq and RABBITMQ_PASS in the environment or in .env.

# lib-env.sh needs bash, also when started with "sh".
[ -n "$BASH_VERSION" ] || exec bash "$0" "$@"

set -e

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
# shellcheck source=scripts/lib-env.sh
source "$ROOT_DIR/scripts/lib-env.sh"
load_env_file "${ENV_FILE:-$ROOT_DIR/.env}"

CATALOG_URL="${CATALOG_URL:-http://localhost:5002}"
RABBITMQ_URL="${RABBITMQ_URL:-http://localhost:15672}"
RABBITMQ_USER="${RABBITMQ_USER:-streamvault}"
RABBITMQ_PASS="${RABBITMQ_PASS:?set RABBITMQ_PASS in the environment or in .env}"
QUEUE="recommendation.catalog"
PAGE_SIZE=100

PUBLISHED=0
FAILED=0

# Sets NEW_ID to a random UUID. uuidgen is missing from Git Bash, and a
# subshell of an old bash would repeat the same RANDOM values.
new_id() {
  printf -v NEW_ID '%04x%04x-%04x-4%03x-%04x-%04x%04x%04x' \
    $RANDOM $RANDOM $RANDOM $((RANDOM % 4096)) $((RANDOM % 16384 + 32768)) \
    $RANDOM $RANDOM $RANDOM
}

new_id
CORRELATION_ID=$NEW_ID

# publish <event data as JSON>
publish() {
  local id request response routed
  new_id
  id=$NEW_ID

  request=$(printf '%s' "$1" | jq -c \
    --arg id "$id" \
    --arg timestamp "$(date -u +%Y-%m-%dT%H:%M:%SZ)" \
    --arg correlationId "$CORRELATION_ID" \
    --arg queue "$QUEUE" \
    '{
      properties: {content_type: "application/json", delivery_mode: 2, message_id: $id},
      routing_key: $queue,
      payload_encoding: "string",
      payload: ({
        eventId: $id,
        eventType: "catalog.content.created",
        timestamp: $timestamp,
        source: "catalog-service",
        correlationId: $correlationId,
        data: .
      } | tojson)
    }')

  # The body goes through stdin so that non-ASCII text arrives unchanged.
  response=$(printf '%s' "$request" | curl -sf -u "$RABBITMQ_USER:$RABBITMQ_PASS" \
    -H "Content-Type: application/json" --data-binary @- \
    "$RABBITMQ_URL/api/exchanges/%2f/amq.default/publish") || response=""
  routed=$(printf '%s' "$response" | jq -r '.routed' | tr -d '\r')

  if [ "$routed" = "true" ]; then
    PUBLISHED=$((PUBLISHED + 1))
  else
    FAILED=$((FAILED + 1))
    echo "Failed to publish $(printf '%s' "$1" | jq -r '.contentId')" >&2
  fi
}

# republish <content type> <catalog path>
republish() {
  local content_type=$1 path=$2 page=1 total_pages response items item

  while true; do
    response=$(curl -sf "$CATALOG_URL$path?page=$page&pageSize=$PAGE_SIZE") || {
      echo "Failed to fetch $content_type page $page" >&2
      FAILED=$((FAILED + 1))
      return
    }

    items=$(printf '%s' "$response" | jq -c --arg contentType "$content_type" '.items[] | {
      contentId: .id,
      contentType: $contentType,
      title: .title,
      originalTitle: (.originalTitle // ""),
      description: (.description // ""),
      genres: (.genres // []),
      tags: (.tags // []),
      castNames: [(.cast // [])[].name],
      director: (.director // .creator // ""),
      creator: (.creator // ""),
      releaseYear: (.releaseYear // 0),
      maturityRating: (.maturityRating // ""),
      thumbnailUrl: (.thumbnailUrl // ""),
      bannerUrl: (.bannerUrl // ""),
      durationSeconds: ((.durationMinutes // 0) * 60)
    }')

    while IFS= read -r item; do
      [ -n "$item" ] && publish "$item"
    done <<< "$items"

    total_pages=$(printf '%s' "$response" | jq -r '.totalPages // 1' | tr -d '\r')
    if [ "$page" -ge "$total_pages" ]; then
      break
    fi
    page=$((page + 1))
  done
}

republish movie /api/catalog/movies
republish series /api/catalog/series

echo "Published: $PUBLISHED, failed: $FAILED"
[ "$FAILED" -eq 0 ]
