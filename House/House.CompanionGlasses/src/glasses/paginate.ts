import { measureTextWrap } from '@evenrealities/pretext'

// G2 cannot scroll a text container — you turn pages. Splitting Victoria's
// reply up front is cheaper and steadier than measuring on the glass, and
// `measureTextWrap` uses the same glyph widths LVGL uses on the firmware.

/** LVGL line height in the EvenHub build is fixed at 27px. */
export const LINE_HEIGHT = 27

/**
 * Firmware caps a text container's content; the simulator rejects anything
 * over 999 bytes. Stay under it with room for a multi-byte tail character.
 */
const MAX_PAGE_BYTES = 900

export interface PaginateBox {
  /** Inner width in px (container width minus padding and border). */
  width: number
  /** Inner height in px. */
  height: number
}

const encoder = new TextEncoder()

function byteLength(text: string): number {
  return encoder.encode(text).length
}

function wrappedLines(line: string, width: number): number {
  if (!line) return 1
  return Math.max(1, measureTextWrap(line, width).lineCount)
}

function fitsPage(text: string, width: number, maxLines: number): boolean {
  return wrappedLines(text, width) <= maxLines && byteLength(text) <= MAX_PAGE_BYTES
}

/** Longest prefix of `text` that still fits a page; at least one character. */
function takeFitting(text: string, width: number, maxLines: number): string {
  let low = 1
  let high = text.length
  let best = 1
  while (low <= high) {
    const mid = (low + high) >> 1
    if (fitsPage(text.slice(0, mid), width, maxLines)) {
      best = mid
      low = mid + 1
    } else {
      high = mid - 1
    }
  }
  // Never cut between the halves of a surrogate pair.
  if (best > 1 && best < text.length) {
    const code = text.charCodeAt(best - 1)
    if (code >= 0xd800 && code <= 0xdbff) best -= 1
  }
  return text.slice(0, best)
}

/**
 * Splits one over-long line into chunks that each fit a page. Breaks on words
 * where it can, and on characters where it cannot — a URL or a long unbroken
 * run would otherwise exceed the container limit and the firmware would reject
 * the whole write.
 */
function splitLine(line: string, width: number, maxLines: number): string[] {
  const chunks: string[] = []
  let current = ''

  for (const rawToken of line.split(/(\s+)/)) {
    if (fitsPage(current + rawToken, width, maxLines)) {
      current += rawToken
      continue
    }

    if (current.trim()) {
      chunks.push(current.trim())
      current = ''
    }

    let token = rawToken.replace(/^\s+/, '')
    while (token && !fitsPage(token, width, maxLines)) {
      const head = takeFitting(token, width, maxLines)
      chunks.push(head)
      token = token.slice(head.length)
    }
    current = token
  }

  if (current.trim()) chunks.push(current.trim())
  return chunks.length > 0 ? chunks : ['']
}

/**
 * Packs text into page-sized strings.
 *
 * Paging is line-based rather than paragraph-based so a reply that uses single
 * newlines for a list keeps its shape instead of collapsing into one block.
 */
export function paginate(source: string, box: PaginateBox): string[] {
  const text = (source ?? '').replace(/\r\n?/g, '\n').replace(/\n{3,}/g, '\n\n').trim()
  if (!text) return ['']

  const maxLines = Math.max(1, Math.floor(box.height / LINE_HEIGHT))
  const pages: string[] = []
  let buffer: string[] = []
  let bufferLines = 0
  let bufferBytes = 0

  const flush = () => {
    if (buffer.length === 0) return
    pages.push(buffer.join('\n'))
    buffer = []
    bufferLines = 0
    bufferBytes = 0
  }

  for (const rawLine of text.split('\n')) {
    const line = rawLine.trimEnd()
    const lines = wrappedLines(line, box.width)
    const bytes = byteLength(line) + 1

    if (lines > maxLines || bytes > MAX_PAGE_BYTES) {
      flush()
      for (const chunk of splitLine(line, box.width, maxLines)) pages.push(chunk)
      continue
    }

    if (bufferLines + lines > maxLines || bufferBytes + bytes > MAX_PAGE_BYTES) flush()

    // A leading blank line on a fresh page wastes a row of a 288px display.
    if (buffer.length === 0 && line === '') continue

    buffer.push(line)
    bufferLines += lines
    bufferBytes += bytes
  }

  flush()
  return pages.length > 0 ? pages : ['']
}
