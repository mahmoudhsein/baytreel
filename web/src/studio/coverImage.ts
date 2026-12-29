/** What the cover's branded frame says. */
export interface CoverFrame {
  name: string
  price: string
}

/** The sizes the formats are posted in: Instagram post 4:5, Instagram story 9:16, Facebook post 1.91:1. */
export const COVER_SIZES = {
  instagram_post: { width: 1080, height: 1350 },
  instagram_story: { width: 1080, height: 1920 },
  facebook_post: { width: 1200, height: 630 },
} as const

export type CoverFormat = keyof typeof COVER_SIZES

/** Center a whole image inside a fixed-size area, without clipping. */
export function fitPhoto(imageWidth: number, imageHeight: number, width: number, height: number) {
  const scale = Math.min(width / imageWidth, height / imageHeight)
  const w = imageWidth * scale
  const h = imageHeight * scale
  return { x: (width - w) / 2, y: (height - h) / 2, width: w, height: h }
}

export interface CoverOptions {
  format?: CoverFormat
  /** The few words printed on a story image, one line per row. */
  text?: string
  rtl?: boolean
  /** Only the full photo fitted to the size, with no frame or text (the other photos of a multi-photo post). */
  plain?: boolean
}

function wrap(ctx: CanvasRenderingContext2D, text: string, maxWidth: number): string[] {
  const lines: string[] = []
  for (const row of text.split('\n')) {
    let line = ''
    for (const word of row.split(/\s+/).filter(Boolean)) {
      const next = line ? `${line} ${word}` : word
      if (line && ctx.measureText(next).width > maxWidth) {
        lines.push(line)
        line = word
      } else {
        line = next
      }
    }
    if (line) lines.push(line)
  }
  return lines
}

/** A photo the canvas can read, with its size. */
interface Photo {
  source: CanvasImageSource
  width: number
  height: number
}

/**
 * Loads a photo for drawing. The same address is already on the page in an ordinary image, and a browser may reuse that cached
 * answer, which has no CORS headers, for the CORS request and refuse it. So the bytes are fetched again (`cache: 'reload'`)
 * and decoded from memory, which never taints the canvas. Browsers without createImageBitmap load an image element instead.
 */
async function loadPhoto(url: string): Promise<Photo> {
  if (typeof createImageBitmap === 'function') {
    const response = await fetch(url, { mode: 'cors', cache: 'reload' })
    if (!response.ok) throw new Error('image')
    const bitmap = await createImageBitmap(await response.blob())
    return { source: bitmap, width: bitmap.width, height: bitmap.height }
  }
  const image = new Image()
  image.crossOrigin = 'anonymous'
  await new Promise<void>((resolve, reject) => {
    image.onload = () => resolve()
    image.onerror = () => reject(new Error('image'))
    image.src = url
  })
  return { source: image, width: image.naturalWidth, height: image.naturalHeight }
}

/**
 * Draws the cover photo (fitted to the format's size) with the agency's frame along the bottom and returns a JPEG.
 * A story also gets its key text on the picture. Null when the browser can't read the picture into a canvas (for
 * example the storage doesn't allow it), so the caller can offer the plain photo instead.
 */
export async function renderCover(
  url: string,
  frame: CoverFrame,
  color: string | null,
  options: CoverOptions = {},
): Promise<Blob | null> {
  try {
    const { width, height } = COVER_SIZES[options.format ?? 'instagram_post']
    const image = await loadPhoto(url)
    const canvas = document.createElement('canvas')
    canvas.width = width
    canvas.height = height
    const ctx = canvas.getContext('2d')
    if (!ctx) return null
    const band = Math.round(Math.min(width, height) * 0.11)
    // The full original photograph stays visible, including the agency's own lettering. Reserve a separate footer.
    const photoHeight = height - (options.plain ? 0 : band)
    ctx.fillStyle = '#18242b'
    ctx.fillRect(0, 0, width, height)
    const rect = fitPhoto(image.width, image.height, width, photoHeight)
    ctx.drawImage(image.source, rect.x, rect.y, rect.width, rect.height)
    if ('close' in image.source && typeof image.source.close === 'function') image.source.close()
    const accent = color && /^#[0-9a-f]{6}$/i.test(color) ? color : '#0f5c6e'
    const font = Math.round(band * 0.37)

    if (options.format === 'instagram_story' && options.text && !options.plain) {
      const gradient = ctx.createLinearGradient(0, height * 0.45, 0, height)
      gradient.addColorStop(0, 'rgba(0,0,0,0)')
      gradient.addColorStop(1, 'rgba(0,0,0,0.75)')
      ctx.fillStyle = gradient
      ctx.fillRect(0, height * 0.45, width, height * 0.55)
      const size = 84
      ctx.font = `700 ${size}px sans-serif`
      ctx.fillStyle = '#ffffff'
      ctx.textBaseline = 'alphabetic'
      ctx.textAlign = 'center'
      ctx.direction = options.rtl ? 'rtl' : 'ltr'
      const lines = wrap(ctx, options.text, width - 160)
      const lineHeight = size * 1.25
      let y = height - band - 90 - (lines.length - 1) * lineHeight
      for (const line of lines) {
        ctx.fillText(line, width / 2, y)
        y += lineHeight
      }
      ctx.direction = 'ltr'
    }

    if (!options.plain) {
      ctx.fillStyle = accent
      ctx.globalAlpha = 1
      ctx.fillRect(0, height - band, width, band)
      ctx.globalAlpha = 1
      ctx.fillStyle = '#ffffff'
      ctx.font = `600 ${font}px sans-serif`
      ctx.textBaseline = 'middle'
      ctx.textAlign = 'left'
      const priceSpace = Math.min(width * 0.48, ctx.measureText(frame.price).width + 24)
      ctx.fillText(frame.name, 40, height - band / 2, width - 104 - priceSpace)
      ctx.textAlign = 'right'
      ctx.fillText(frame.price, width - 40, height - band / 2, priceSpace)
    }
    return await new Promise<Blob | null>((resolve) => {
      try {
        canvas.toBlob((blob) => resolve(blob), 'image/jpeg', 0.92)
      } catch {
        resolve(null)
      }
    })
  } catch {
    return null
  }
}

/** Saves a blob or a link as a file with this name. */
export function saveAs(source: Blob | string, name: string) {
  const link = document.createElement('a')
  const temporary = typeof source === 'string' ? null : URL.createObjectURL(source)
  link.href = temporary ?? (source as string)
  link.download = name
  link.rel = 'noopener'
  link.target = '_blank'
  document.body.appendChild(link)
  link.click()
  link.remove()
  if (temporary) setTimeout(() => URL.revokeObjectURL(temporary), 10_000)
}
