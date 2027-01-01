import {
  CreateStartUpPageContainer,
  TextContainerProperty,
  TextContainerUpgrade,
  type EvenAppBridge,
} from '@evenrealities/even_hub_sdk'
import { paginate } from './paginate.ts'

// 576x288 monochrome green. The body takes the top 240px and a one-line strip
// along the bottom carries state and the page counter.
const BODY = { id: 1, name: 'body', x: 0, y: 0, w: 576, h: 240, pad: 4, border: 0 }
const STATUS = { id: 2, name: 'status', x: 0, y: 250, w: 576, h: 30, pad: 4, border: 0 }

const BODY_BOX = {
  width: BODY.w - 2 * (BODY.pad + BODY.border),
  height: BODY.h - 2 * (BODY.pad + BODY.border),
}

/** BLE render queue cannot keep up with per-token writes. */
const RENDER_DEBOUNCE_MS = 120

/**
 * Owns the two text containers and serializes every write to them.
 *
 * Writes are debounced and coalesced: a fast-streaming reply or a fast-tapping
 * reader would otherwise queue overlapping upgrades that race on the glasses.
 */
export class GlassesDisplay {
  private readonly bridge: EvenAppBridge
  private pages: string[] = ['']
  private pageIndex = 0
  private statusText = ''
  private lastBodyWritten: string | null = null
  private lastStatusWritten: string | null = null
  private renderTimer: ReturnType<typeof setTimeout> | null = null
  private writing: Promise<unknown> = Promise.resolve()

  constructor(bridge: EvenAppBridge) {
    this.bridge = bridge
  }

  /** @returns the host's `StartUpPageCreateResult` (0 = success). */
  async createPage(body: string, status: string): Promise<number> {
    this.pages = paginate(body, BODY_BOX)
    this.pageIndex = 0
    this.statusText = status
    this.lastBodyWritten = this.currentPage
    this.lastStatusWritten = status

    return this.bridge.createStartUpPageContainer(
      new CreateStartUpPageContainer({
        containerTotalNum: 2,
        textObject: [
          new TextContainerProperty({
            xPosition: BODY.x,
            yPosition: BODY.y,
            width: BODY.w,
            height: BODY.h,
            borderWidth: BODY.border,
            paddingLength: BODY.pad,
            containerID: BODY.id,
            containerName: BODY.name,
            content: this.currentPage,
            isEventCapture: 1,
          }),
          new TextContainerProperty({
            xPosition: STATUS.x,
            yPosition: STATUS.y,
            width: STATUS.w,
            height: STATUS.h,
            borderWidth: STATUS.border,
            paddingLength: STATUS.pad,
            containerID: STATUS.id,
            containerName: STATUS.name,
            content: status,
            isEventCapture: 0,
          }),
        ],
      }),
    )
  }

  get currentPage(): string {
    return this.pages[this.pageIndex] ?? ''
  }

  get pageCount(): number {
    return this.pages.length
  }

  get pageNumber(): number {
    return this.pageIndex + 1
  }

  /**
   * Repaginates and shows page one, or the last page when the text is still
   * growing — while a reply streams in, the newest words are the interesting
   * ones.
   */
  setBody(text: string, options: { jumpToLastPage?: boolean } = {}): void {
    this.pages = paginate(text, BODY_BOX)
    this.pageIndex = options.jumpToLastPage ? this.pages.length - 1 : 0
    this.scheduleRender()
  }

  setStatus(text: string): void {
    if (text === this.statusText) return
    this.statusText = text
    this.scheduleRender()
  }

  /** @returns true when the page actually moved. */
  turnPage(delta: number): boolean {
    const next = this.pageIndex + delta
    if (next < 0 || next >= this.pages.length || next === this.pageIndex) return false
    this.pageIndex = next
    this.scheduleRender()
    return true
  }

  private scheduleRender(): void {
    if (this.renderTimer !== null) return
    this.renderTimer = setTimeout(() => {
      this.renderTimer = null
      void this.flush()
    }, RENDER_DEBOUNCE_MS)
  }

  private flush(): Promise<unknown> {
    const body = this.currentPage
    const status = this.statusText
    this.writing = this.writing
      .then(async () => {
        // Only cache after a successful upgrade so a rejected BLE write can retry.
        if (body !== this.lastBodyWritten) {
          await this.bridge.textContainerUpgrade(
            new TextContainerUpgrade({
              containerID: BODY.id,
              containerName: BODY.name,
              content: body,
            }),
          )
          this.lastBodyWritten = body
        }
        if (status !== this.lastStatusWritten) {
          await this.bridge.textContainerUpgrade(
            new TextContainerUpgrade({
              containerID: STATUS.id,
              containerName: STATUS.name,
              content: status,
            }),
          )
          this.lastStatusWritten = status
        }
      })
      .catch(err => {
        console.error('Glasses render failed:', err)
      })
    return this.writing
  }
}
