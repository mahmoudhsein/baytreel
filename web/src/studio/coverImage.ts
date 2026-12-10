/** What the cover's branded frame says. */
export interface CoverFrame {
  name: string
  price: string
}

const SIZE = 1080

/**
 * Draws the cover photo (cropped square) with the agency's frame along the bottom and returns a JPEG.
 * Null when the browser can't read the picture into a canvas (for example the storage doesn't allow it),
 * so the caller can offer the plain photo instead.
 */
export async function renderCover(
  url: string,
  frame: CoverFrame,
  color: string | null,
): Promise<Blob | null> {
  try {
    const image = new Image()
    image.crossOrigin = 'anonymous'
    await new Promise<void>((resolve, reject) => {
      image.onload = () => resolve()
      image.onerror = () => reject(new Error('image'))
      image.src = url
    })
    const canvas = document.createElement('canvas')
    canvas.width = SIZE
    canvas.height = SIZE
    const ctx = canvas.getContext('2d')
    if (!ctx) return null
    const side = Math.min(image.naturalWidth, image.naturalHeight)
    ctx.drawImage(
      image,
      (image.naturalWidth - side) / 2,
      (image.naturalHeight - side) / 2,
      side,
      side,
      0,
      0,
      SIZE,
      SIZE,
    )
    const band = 120
    ctx.fillStyle = color && /^#[0-9a-f]{6}$/i.test(color) ? color : '#0f5c6e'
    ctx.globalAlpha = 0.92
    ctx.fillRect(0, SIZE - band, SIZE, band)
    ctx.globalAlpha = 1
    ctx.fillStyle = '#ffffff'
    ctx.font = '600 44px sans-serif'
    ctx.textBaseline = 'middle'
    ctx.textAlign = 'left'
    ctx.fillText(frame.name, 40, SIZE - band / 2)
    ctx.textAlign = 'right'
    ctx.fillText(frame.price, SIZE - 40, SIZE - band / 2)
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
