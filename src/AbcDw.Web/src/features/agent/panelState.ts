import { useSyncExternalStore } from 'react'

// How the panel of the agent is shown: whether it is open, which edge of the page it is
// docked to, how much room it takes there, and which chat is open in it. It is kept in the
// browser between visits, as the width of a list is, so it is one browser's and not a user's.

/** The edge of the page the panel is docked to. */
export type AgentDockSide = 'right' | 'bottom'

export interface AgentPanelState {
  isOpen: boolean
  /** The edge the user chose. A narrow window docks the panel at the bottom whatever this says. */
  side: AgentDockSide
  /** How wide the panel is when it is docked to the right, in pixels, or null for its usual width. */
  width: number | null
  /** How high the panel is when it is docked at the bottom, in pixels, or null for its usual height. */
  height: number | null
  /** The chat that is open in the panel, or null for a chat that is not started yet. */
  chatId: string | null
}

/** Where the state is kept between visits. */
const stateKey = 'abcdw.agent.panel'

const closed: AgentPanelState = { isOpen: false, side: 'right', width: null, height: null, chatId: null }

function read(): AgentPanelState {
  try {
    const kept = JSON.parse(localStorage.getItem(stateKey) ?? '{}') as Partial<AgentPanelState>
    return {
      isOpen: kept.isOpen === true,
      side: kept.side === 'bottom' ? 'bottom' : 'right',
      width: typeof kept.width === 'number' ? kept.width : null,
      height: typeof kept.height === 'number' ? kept.height : null,
      chatId: typeof kept.chatId === 'string' ? kept.chatId : null,
    }
  } catch {
    return closed
  }
}

let state = read()
const listeners = new Set<() => void>()

/** Changes how the panel is shown, here and for the next visit. */
export function setAgentPanel(change: Partial<AgentPanelState>) {
  state = { ...state, ...change }
  try {
    localStorage.setItem(stateKey, JSON.stringify(state))
  } catch {
    // Storage is unavailable: the choice lasts for this visit only.
  }

  listeners.forEach((listener) => listener())
}

function subscribe(listener: () => void) {
  listeners.add(listener)
  return () => listeners.delete(listener)
}

/** How the panel is shown, for whatever shows it or opens it. */
export function useAgentPanel(): AgentPanelState {
  return useSyncExternalStore(subscribe, () => state)
}
