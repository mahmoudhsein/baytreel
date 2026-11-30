/// <reference types="vite/client" />

interface ImportMetaEnv {
  /** API origin when it differs from the web app's origin (production). Empty in development. */
  readonly VITE_API_BASE_URL?: string
}

interface ImportMeta {
  readonly env: ImportMetaEnv
}
