# Event samples

One file per event, named after its `eventType`. Producers and consumers test against the same file, so a field that is renamed on one side breaks a test instead of losing messages.

- Every event uses the envelope from rule 3.4: `eventId`, `eventType`, `timestamp`, `source`, `correlationId`, `data`.
- A producer test checks that its payload has the same field names and JSON types as the sample. Values are examples.
- `catalog.content.updated.json` holds every optional field. A real event carries `contentId`, `contentType`, `updatedAt` and only the fields that changed.
- The `data` of `encoding.job.*` events is snake_case, as it was before the envelope.
- Fields can be added. Removing one or changing its type breaks consumers (rule 3.4).

Routing keys are shorter than `eventType` and stay as they are: see `infrastructure/rabbitmq/definitions.json`.
