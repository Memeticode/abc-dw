import { useRef, useState, useSyncExternalStore } from 'react'
import type { CSSProperties, KeyboardEvent, PointerEvent, ReactNode } from 'react'
import { AgentPanel } from './AgentPanel'
import { useAgentAvailability } from './availability'
import { setAgentPanel, useAgentPanel, type AgentDockSide } from './panelState'

/** The narrowest the panel may be when it is docked to the right, and the lowest when it is docked at the bottom, in pixels. */
const smallest: Record<AgentDockSide, number> = { right: 320, bottom: 200 }

/** How much of the room beside the navigation the panel may take at most, docked to each edge. */
const largestShare: Record<AgentDockSide, number> = { right: 0.6, bottom: 0.7 }

/** How far one press of an arrow key moves the edge, in pixels. */
const step = 16

/** How far the pointer may move between pressing on the edge and letting go, for that to count as a click, in pixels. */
const clickDistance = 3

/** A window this narrow has no room for a panel beside the page, so the panel is docked at the bottom. */
const narrowWindow = window.matchMedia('(max-width: 900px)')

function subscribeToNarrowWindow(onChange: () => void) {
  narrowWindow.addEventListener('change', onChange)
  return () => narrowWindow.removeEventListener('change', onChange)
}

/**
 * The page with the panel of the agent docked to it: to its right, or under it. The panel is
 * part of the page, not a layer over it, so the page gives up the room the panel takes and
 * can be worked in while a chat goes on. The edge between the two can be dragged, or moved
 * with the arrow keys, and clicking it twice gives the panel its usual size back.
 *
 * Nothing of the panel is there while the agent is not available, whether or not it was left
 * open: it comes back as it was when the agent does.
 */
export function AgentDock({ children }: { children: ReactNode }) {
  const availability = useAgentAvailability()
  const panel = useAgentPanel()
  const isNarrow = useSyncExternalStore(subscribeToNarrowWindow, () => narrowWindow.matches)
  const side: AgentDockSide = isNarrow ? 'bottom' : panel.side
  const isShown = availability.isAvailable && panel.isOpen
  const dock = useRef<HTMLDivElement>(null)
  /** The size the edge is being dragged to, which is kept once it is let go. */
  const [dragged, setDragged] = useState<number | null>(null)
  /** Where the pointer went down on the edge, until it is let go: a press that does not move is a click, and changes nothing. */
  const press = useRef<{ x: number; y: number } | null>(null)
  const kept = side === 'right' ? panel.width : panel.height
  const size = dragged ?? kept

  /** The size the panel may have that is nearest to the one that is wanted. */
  function clamp(wanted: number) {
    const room = side === 'right' ? (dock.current?.clientWidth ?? 0) : (dock.current?.clientHeight ?? 0)
    const largest = Math.max(smallest[side], room * largestShare[side])
    return Math.round(Math.min(Math.max(wanted, smallest[side]), largest))
  }

  function keep(next: number | null) {
    setAgentPanel(side === 'right' ? { width: next } : { height: next })
  }

  /** The size that goes with where the pointer is: from it to the far edge of the dock. */
  function sizeAt(event: PointerEvent<HTMLDivElement>) {
    const box = dock.current?.getBoundingClientRect()
    if (box === undefined) return smallest[side]
    return clamp(side === 'right' ? box.right - event.clientX : box.bottom - event.clientY)
  }

  function startDrag(event: PointerEvent<HTMLDivElement>) {
    if (event.button !== 0) return
    // Without this the drag would select the text it passes over.
    event.preventDefault()
    event.currentTarget.setPointerCapture(event.pointerId)
    press.current = { x: event.clientX, y: event.clientY }
  }

  function drag(event: PointerEvent<HTMLDivElement>) {
    const pressed = press.current
    if (pressed === null) return
    const moved = Math.max(Math.abs(event.clientX - pressed.x), Math.abs(event.clientY - pressed.y))
    if (dragged !== null || moved >= clickDistance) setDragged(sizeAt(event))
  }

  function endDrag() {
    press.current = null
    if (dragged === null) return
    keep(dragged)
    setDragged(null)
  }

  function moveWithKeys(event: KeyboardEvent<HTMLDivElement>) {
    // The edge is on the page's side of the panel, so moving it toward the page makes the panel larger.
    const [larger, smaller] = side === 'right' ? ['ArrowLeft', 'ArrowRight'] : ['ArrowUp', 'ArrowDown']
    const edge = event.currentTarget.nextElementSibling
    const current = size ?? (side === 'right' ? edge?.clientWidth : edge?.clientHeight) ?? smallest[side]
    const wanted =
      event.key === larger
        ? current + step
        : event.key === smaller
          ? current - step
          : event.key === 'Home'
            ? smallest[side]
            : event.key === 'End'
              ? Infinity
              : null
    if (wanted === null) return
    event.preventDefault()
    keep(clamp(wanted))
  }

  const sized = size === null ? undefined : ({ [side === 'right' ? '--agent-width' : '--agent-height']: `${size}px` } as CSSProperties)

  return (
    <div
      ref={dock}
      className={`app-work${isShown ? ` docked-${side}` : ''}${dragged === null ? '' : ' dragging'}`}
      style={isShown ? sized : undefined}
    >
      {children}
      {isShown && (
        <>
          <div
            className="agent-edge"
            role="separator"
            aria-orientation={side === 'right' ? 'vertical' : 'horizontal'}
            aria-label={side === 'right' ? "Width of the agent's panel" : "Height of the agent's panel"}
            aria-valuenow={size ?? undefined}
            tabIndex={0}
            title="Drag to resize. Double-click for the usual size."
            onPointerDown={startDrag}
            onPointerMove={drag}
            onPointerUp={endDrag}
            onLostPointerCapture={endDrag}
            onKeyDown={moveWithKeys}
            onDoubleClick={() => keep(null)}
          />
          <AgentPanel provider={availability.provider} side={side} canChooseSide={!isNarrow} />
        </>
      )}
    </div>
  )
}
