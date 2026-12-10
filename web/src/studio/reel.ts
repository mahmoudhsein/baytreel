import {
  BufferTarget,
  CanvasSource,
  Mp4OutputFormat,
  Output,
  QUALITY_HIGH,
  getFirstEncodableVideoCodec,
} from 'mediabunny'

/** One frame of the reel: a photo, the words on it and how long it stays. */
export interface ReelFrameInput {
  url: string
  text: string
  seconds: number
}

export interface ReelOptions {
  /** Arabic text runs right to left. */
  rtl: boolean
  /** Called after each frame with the share done (0 to 1). */
  onProgress?: (done: number) => void
}

/** The browser can't make video (no WebCodecs); a newer browser can. */
export class ReelUnsupportedError extends Error {}

/** The photos couldn't be read into the picture, usually because storage doesn't allow it (CORS). */
export class ReelPhotosError extends Error {}

export const WIDTH = 1080
export const HEIGHT = 1920
const FPS = 30
const ZOOM = 0.08
const FADE_SECONDS = 0.35

/** True when this browser can encode video. */
export function canMakeReel(): boolean {
  return typeof VideoEncoder !== 'undefined' && typeof document !== 'undefined'
}

async function loadPhoto(url: string): Promise<ImageBitmap> {
  try {
    const response = await fetch(url, { mode: 'cors', cache: 'reload', credentials: 'omit' })
    if (!response.ok) throw new Error('photo')
    return await createImageBitmap(await response.blob())
  } catch {
    throw new ReelPhotosError('photo')
  }
}

/** Words per line, so a caption fits the frame's width. */
function wrap(ctx: CanvasRenderingContext2D, text: string, width: number): string[] {
  const lines: string[] = []
  let line = ''
  for (const word of text.split(/\s+/).filter(Boolean)) {
    const next = line ? `${line} ${word}` : word
    if (line && ctx.measureText(next).width > width) {
      lines.push(line)
      line = word
    } else {
      line = next
    }
  }
  if (line) lines.push(line)
  return lines.slice(0, 4)
}

/**
 * Makes the reel as an MP4 inside the browser (nothing is sent to a server): each photo fills the 9:16
 * picture, drifts in slowly and carries its words on a dark band.
 */
export async function renderReel(frames: ReelFrameInput[], options: ReelOptions): Promise<Blob> {
  if (!canMakeReel()) throw new ReelUnsupportedError('webcodecs')
  const codec = await getFirstEncodableVideoCodec(['avc', 'vp9', 'av1'], {
    width: WIDTH,
    height: HEIGHT,
  })
  if (!codec) throw new ReelUnsupportedError('codec')

  const photos: ImageBitmap[] = []
  for (const frame of frames) photos.push(await loadPhoto(frame.url))

  const canvas = document.createElement('canvas')
  canvas.width = WIDTH
  canvas.height = HEIGHT
  const ctx = canvas.getContext('2d')
  if (!ctx) throw new ReelUnsupportedError('canvas')

  const output = new Output({ format: new Mp4OutputFormat(), target: new BufferTarget() })
  const source = new CanvasSource(canvas, { codec, quality: QUALITY_HIGH })
  output.addVideoTrack(source, { frameRate: FPS })
  await output.start()

  const total = frames.reduce((sum, f) => sum + Math.round(f.seconds * FPS), 0)
  let written = 0
  let clock = 0
  for (const [index, frame] of frames.entries()) {
    const photo = photos[index]!
    const count = Math.round(frame.seconds * FPS)
    for (let i = 0; i < count; i++) {
      const seconds = i / FPS
      draw(ctx, photo, frame.text, options.rtl, i / count, seconds, frame.seconds)
      await source.add(clock, 1 / FPS)
      clock += 1 / FPS
      written++
      options.onProgress?.(written / total)
    }
  }
  for (const photo of photos) photo.close()
  await output.finalize()
  const buffer = (output.target as BufferTarget).buffer
  if (!buffer) throw new ReelUnsupportedError('empty')
  return new Blob([buffer], { type: 'video/mp4' })
}

function draw(
  ctx: CanvasRenderingContext2D,
  photo: ImageBitmap,
  text: string,
  rtl: boolean,
  progress: number,
  seconds: number,
  length: number,
) {
  ctx.fillStyle = '#000'
  ctx.fillRect(0, 0, WIDTH, HEIGHT)
  // Fill the 9:16 picture, drifting in a little over the frame's time.
  const zoom = 1 + ZOOM * progress
  const scale = Math.max(WIDTH / photo.width, HEIGHT / photo.height) * zoom
  const w = photo.width * scale
  const h = photo.height * scale
  ctx.globalAlpha = Math.min(1, seconds / FADE_SECONDS, (length - seconds) / FADE_SECONDS + 0.3)
  ctx.drawImage(photo, (WIDTH - w) / 2, (HEIGHT - h) / 2, w, h)
  ctx.globalAlpha = 1
  if (!text.trim()) return

  ctx.font = '700 72px sans-serif'
  ctx.direction = rtl ? 'rtl' : 'ltr'
  ctx.textAlign = 'center'
  ctx.textBaseline = 'middle'
  const lines = wrap(ctx, text, WIDTH - 160)
  const lineHeight = 96
  const band = lines.length * lineHeight + 80
  const top = HEIGHT - 260 - band
  const gradient = ctx.createLinearGradient(0, top - 120, 0, top + band)
  gradient.addColorStop(0, 'rgba(0,0,0,0)')
  gradient.addColorStop(1, 'rgba(0,0,0,0.72)')
  ctx.fillStyle = gradient
  ctx.fillRect(0, top - 120, WIDTH, band + 120)
  ctx.globalAlpha = Math.min(1, Math.max(0, (seconds - 0.2) / FADE_SECONDS))
  ctx.fillStyle = '#fff'
  lines.forEach((line, i) => ctx.fillText(line, WIDTH / 2, top + 40 + lineHeight * (i + 0.5)))
  ctx.globalAlpha = 1
}
