/**
 * Where other applications send telemetry: the backend. `VITE_INGEST_URL` sets it at build time; without it, development
 * points at the local API and a deployed site at its own address (nginx forwards /api and /v1 to the backend).
 */
export const ingestUrl = (import.meta.env.VITE_INGEST_URL || (import.meta.env.DEV ? 'http://localhost:5157' : window.location.origin)).replace(/\/+$/, '')

/** The settings any OpenTelemetry agent reads. Connecting an application needs these and no code. */
export const otelEnv = (apiKey = '<YOUR_API_KEY>', serviceName = 'my-service') => `OTEL_EXPORTER_OTLP_ENDPOINT=${ingestUrl}
OTEL_EXPORTER_OTLP_PROTOCOL=http/protobuf
OTEL_EXPORTER_OTLP_HEADERS=X-API-Key=${apiKey}
OTEL_SERVICE_NAME=${serviceName}
OTEL_TRACES_EXPORTER=otlp
OTEL_METRICS_EXPORTER=otlp
OTEL_LOGS_EXPORTER=otlp
OTEL_METRIC_EXPORT_INTERVAL=10000`
