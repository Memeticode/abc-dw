import { useRef, useState } from 'react'
import type { CSSProperties, KeyboardEvent, PointerEvent, ReactNode } from 'react'
import { ChevronLeftIcon, ChevronRightIcon } from './icons'

/** Where the width the user gave the list is kept between visits. One width serves every list. */
const widthKey = 'abcdw.split.listWidth'

/** Where it is kept between visits that the user collapsed the list. That, too, holds for every list. */
const collapsedKey = 'abcdw.split.listCollapsed'

/** The narrowest the list may be, in pixels. Dragged narrower than this, it collapses. */
const minWidth = 160

/** How far one press of an arrow key moves the edge, in pixels. */
const step = 16

/** How far the pointer may move between pressing on the edge and letting go, for that to count as a click, in pixels. */
const clickDistance = 3

function read(key: string): string | null {
  try {
    return localStorage.getItem(key)
  } catch {
    return null
  }
}

function store(key: string, value: string | null) {
  try {
    if (value === null) localStorage.removeItem(key)
    else localStorage.setItem(key, value)
  } catch {
    // Storage is unavailable: the choice lasts for this visit only.
  }
}

/** The width the user chose, or null when the list has the width the styles give it. */
function readWidth(): number | null {
  const stored = Number(read(widthKey))
  return stored >= minWidth ? stored : null
}

/**
 * A list on the left and what is open from it on the right. The edge between the two can be
 * dragged, or moved with the arrow keys, to give the list more or less of the width. Clicking
 * the edge twice gives the list its usual width back.
 *
 * The list can also be collapsed, to give all the width to what is open: with the box on the
 * edge, with Enter on the edge, or by pushing the edge narrower than the list may be, with the
 * pointer or the arrow keys. What is left of it is a strip along the left edge, and a click on
 * it opens the list again. Opened, it has the width it had, unless it was pushed shut: then it
 * has its usual width. The styles ease the list from one width to the next, so it slides shut
 * and open.
 */
export function Split({ list, children }: { list: ReactNode; children: ReactNode }) {
  const [width, setWidth] = useState(readWidth)
  const [collapsed, setCollapsed] = useState(() => read(collapsedKey) === 'true')
  const [dragging, setDragging] = useState(false)
  const split = useRef<HTMLDivElement>(null)
  /**
   * A press of the pointer on the edge: where it went down, whether it has moved far enough
   * since to be a drag, and what the drag has made of the list so far. That is kept here, and
   * not only in the state, because letting go can come before the last move has been drawn.
   */
  const press = useRef<{ x: number; moved: boolean; collapsed: boolean; width: number | null } | null>(null)
  /**
   * Whether the list was pushed shut. It opens again at its usual width, which is what is kept
   * for the next visit, but it keeps the width it had until then, so that it slides out of sight
   * as it was.
   */
  const pushedShut = useRef(false)

  /** The list may take up to six tenths of the width, which is also what the styles hold it to. */
  function clamp(wanted: number) {
    const widest = Math.max(minWidth, (split.current?.clientWidth ?? 0) * 0.6)
    return Math.round(Math.min(Math.max(wanted, minWidth), widest))
  }

  /** Gives the list the state it is to have, and keeps it for the next visit. */
  function settle(nextCollapsed: boolean, nextWidth: number | null) {
    pushedShut.current = false
    setCollapsed(nextCollapsed)
    setWidth(nextWidth)
    store(collapsedKey, nextCollapsed ? 'true' : null)
    store(widthKey, nextWidth === null ? null : String(nextWidth))
  }

  /** Collapses the list that was pushed narrower than it may be, which then opens at its usual width. */
  function pushShut(widthItHad: number | null) {
    pushedShut.current = true
    setCollapsed(true)
    setWidth(widthItHad)
    store(collapsedKey, 'true')
    store(widthKey, null)
  }

  /** Opens the list again: at the width it had, or at its usual width when it was pushed shut. */
  function open(widthItHad: number | null) {
    settle(false, pushedShut.current ? null : widthItHad)
  }

  /** Collapses the list, keeping the width it has for when it is opened again, or opens it. */
  function toggle() {
    if (collapsed) open(width)
    else settle(true, width)
  }

  function startDrag(event: PointerEvent<HTMLDivElement>) {
    if (event.button !== 0) return
    // Without this the drag would select the text it passes over.
    event.preventDefault()
    event.currentTarget.setPointerCapture(event.pointerId)
    press.current = { x: event.clientX, moved: false, collapsed, width }
    setDragging(true)
  }

  function drag(event: PointerEvent<HTMLDivElement>) {
    const pressed = press.current
    if (!pressed || !split.current) return
    if (!pressed.moved && Math.abs(event.clientX - pressed.x) < clickDistance) return
    pressed.moved = true
    const wanted = event.clientX - split.current.getBoundingClientRect().left
    // Dragged narrower than it may be, the list collapses. Dragged back out, it opens again.
    pressed.collapsed = wanted < minWidth
    if (!pressed.collapsed) pressed.width = clamp(wanted)
    setCollapsed(pressed.collapsed)
    setWidth(pressed.width)
  }

  function endDrag() {
    const pressed = press.current
    if (!pressed) return
    press.current = null
    setDragging(false)
    if (pressed.moved) {
      if (pressed.collapsed) pushShut(pressed.width)
      else settle(false, pressed.width)
    } else if (pressed.collapsed) {
      // A click on the strip that is left of a collapsed list opens it again.
      open(pressed.width)
    }
  }

  function moveWithKeys(event: KeyboardEvent<HTMLDivElement>) {
    if (event.key === 'Enter') {
      event.preventDefault()
      toggle()
      return
    }

    // The edge sits where the list ends, so where it is tells the width when none was chosen. A
    // collapsed list counts as a step narrower than the list may be, so a step to the right opens it.
    const current = collapsed ? minWidth - step : (width ?? event.currentTarget.offsetLeft)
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
    // Moved narrower than it may be, the list collapses, as it does when the edge is dragged there.
    if (wanted >= minWidth) settle(false, clamp(wanted))
    else if (!collapsed) pushShut(width)
  }

  return (
    <div
      ref={split}
      className={`split${collapsed ? ' collapsed' : ''}${dragging ? ' dragging' : ''}`}
      style={width === null ? undefined : ({ '--list-width': `${width}px` } as CSSProperties)}
    >
      {/* Hidden by the styles, not taken away, so that the list keeps what was typed in it and which of its parts were open. */}
      <div className="split-list">{list}</div>
      <div
        className="split-handle"
        role="separator"
        aria-orientation="vertical"
        aria-label="Width of the list"
        aria-valuemin={0}
        aria-valuenow={collapsed ? 0 : (width ?? undefined)}
        aria-valuetext={collapsed ? 'Collapsed' : undefined}
        tabIndex={0}
        title={
          collapsed
            ? 'Click to expand the list, or drag to give it a width.'
            : 'Drag to resize, or all the way to the left to collapse. Double-click for the usual width.'
        }
        onPointerDown={startDrag}
        onPointerMove={drag}
        onPointerUp={endDrag}
        onLostPointerCapture={endDrag}
        onKeyDown={moveWithKeys}
        onDoubleClick={() => settle(false, null)}
      />
      <button
        type="button"
        className="split-toggle"
        aria-expanded={!collapsed}
        aria-label={collapsed ? 'Expand the list' : 'Collapse the list'}
        title={collapsed ? 'Expand the list' : 'Collapse the list'}
        onClick={toggle}
      >
        {collapsed ? <ChevronRightIcon /> : <ChevronLeftIcon />}
      </button>
      <section className="split-main">{children}</section>
    </div>
  )
}
