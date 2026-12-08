import { useRef, useState } from 'react'
import type { CSSProperties, KeyboardEvent, PointerEvent, ReactNode } from 'react'

/** Where the width the user gave the list is kept between visits. One width serves every list. */
const widthKey = 'abcdw.split.listWidth'

/** The narrowest the list may be dragged, in pixels. */
const minWidth = 160

/** How far one press of an arrow key moves the edge, in pixels. */
const step = 16

/** The width the user chose, or null when the list has the width the styles give it. */
function readWidth(): number | null {
  try {
    const stored = Number(localStorage.getItem(widthKey))
    return stored >= minWidth ? stored : null
  } catch {
    return null
  }
}

function storeWidth(width: number | null) {
  try {
    if (width === null) localStorage.removeItem(widthKey)
    else localStorage.setItem(widthKey, String(width))
  } catch {
    // Storage is unavailable: the width lasts for this visit only.
  }
}

/**
 * A list on the left and what is open from it on the right. The edge between the two can be
 * dragged, or moved with the arrow keys, to give the list more or less of the width. Clicking
 * the edge twice gives the list its usual width back.
 */
export function Split({ list, children }: { list: ReactNode; children: ReactNode }) {
  const [width, setWidth] = useState(readWidth)
  const [dragging, setDragging] = useState(false)
  const split = useRef<HTMLDivElement>(null)

  /** The list may take up to six tenths of the width, which is also what the styles hold it to. */
  function clamp(wanted: number) {
    const widest = Math.max(minWidth, (split.current?.clientWidth ?? 0) * 0.6)
    return Math.round(Math.min(Math.max(wanted, minWidth), widest))
  }

  function startDrag(event: PointerEvent<HTMLDivElement>) {
    if (event.button !== 0) return
    // Without this the drag would select the text it passes over.
    event.preventDefault()
    event.currentTarget.setPointerCapture(event.pointerId)
    setDragging(true)
  }

  function drag(event: PointerEvent<HTMLDivElement>) {
    if (!dragging || !split.current) return
    setWidth(clamp(event.clientX - split.current.getBoundingClientRect().left))
  }

  function endDrag() {
    if (!dragging) return
    setDragging(false)
    storeWidth(width)
  }

  function moveWithKeys(event: KeyboardEvent<HTMLDivElement>) {
    // The edge sits where the list ends, so where it is tells the width when none was chosen.
    const current = width ?? event.currentTarget.offsetLeft
    const wanted =
      event.key === 'ArrowLeft'
        ? current - step
        : event.key === 'ArrowRight'
          ? current + step
          : event.key === 'Home'
            ? minWidth
            : event.key === 'End'
              ? Infinity
              : null
    if (wanted === null) return
    event.preventDefault()
    const next = clamp(wanted)
    setWidth(next)
    storeWidth(next)
  }

  function reset() {
    setWidth(null)
    storeWidth(null)
  }

  return (
    <div
      ref={split}
      className="split"
      style={width === null ? undefined : ({ '--list-width': `${width}px` } as CSSProperties)}
    >
      {list}
      <div
        className={dragging ? 'split-handle dragging' : 'split-handle'}
        role="separator"
        aria-orientation="vertical"
        aria-label="Width of the list"
        aria-valuemin={minWidth}
        aria-valuenow={width ?? undefined}
        tabIndex={0}
        title="Drag to resize. Double-click for the usual width."
        onPointerDown={startDrag}
        onPointerMove={drag}
        onPointerUp={endDrag}
        onLostPointerCapture={endDrag}
        onKeyDown={moveWithKeys}
        onDoubleClick={reset}
      />
      <section className="split-main">{children}</section>
    </div>
  )
}
