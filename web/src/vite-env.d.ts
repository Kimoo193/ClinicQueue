/// <reference types="vite/client" />

interface ImportMetaEnv {
  /** Optional Sentry DSN (build-time). Error tracking is disabled when unset. */
  readonly VITE_SENTRY_DSN?: string;
}

interface ImportMeta {
  readonly env: ImportMetaEnv;
}
