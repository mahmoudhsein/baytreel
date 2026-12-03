/**
 * Why a sync run is incomplete, as an i18n key: the API stores machine codes on the run
 * ("fatal:reader_no_links", "test_limit:25"); admins see a sentence. Codes without a sentence
 * yet fall back to the code itself.
 */
export interface ReasonMessage {
  key: string
  params?: Record<string, string | number>
}

export function syncReasonMessage(code: string): ReasonMessage {
  const testLimit = /^test_limit:(\d+)$/.exec(code)
  if (testLimit) {
    return { key: 'admin.sources.reasons.test_limit', params: { n: Number(testLimit[1]) } }
  }

  if (code.startsWith('fatal:')) {
    const fatal = code.slice('fatal:'.length)
    // The browser couldn't open the home page: the detail is a fetch code or "http_403".
    const render = /^reader_render_(.+)$/.exec(fatal)
    if (render && render[1] !== 'unavailable') {
      return { key: 'admin.sources.reasons.fatal.reader_render', params: { detail: render[1]! } }
    }

    return { key: `admin.sources.reasons.fatal.${fatal}` }
  }

  return { key: `admin.sources.reasons.${code}` }
}

/** The text to show: the sentence when there is one, otherwise the raw code. */
export function syncReasonText(
  code: string,
  t: (key: string, params: Record<string, string | number>) => string,
  te: (key: string) => boolean,
): string {
  const { key, params } = syncReasonMessage(code)
  return te(key) ? t(key, params ?? {}) : code
}
