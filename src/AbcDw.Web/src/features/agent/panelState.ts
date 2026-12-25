import { useSyncExternalStore } from 'react'
import type { AgentModelChoice } from '../../api/administration'
import type { AgentChatMode } from '../../api/agent'

// How the panel of the agent is shown: whether it is open, which edge of the page it is
// docked to, how much room it takes there, which chat is open in it, and what a chat that is
// not started yet is to be started with. It is kept in the browser between visits, as the
// width of a list is, so it is one browser's and not a user's.

/** What a chat that is not started yet is started with: its mode, and the model that answers it, or null for the default. */
export interface AgentChatStart {
  mode: AgentChatMode
  model: AgentModelChoice | null
}

/** What a chat is started with where nothing was chosen for it: manual mode, and the default model. */
export const usualStart: AgentChatStart = { mode: 'Manual', model: null }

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
  /**
   * What the chat that is not started yet is started with, as it was chosen in the panel. It
   * stays while the panel is closed, and is the usual again once that chat is started or
   * another new one is asked for.
   */
  starting: AgentChatStart
}

/** Where the state is kept between visits. */
const stateKey = 'abcdw.agent.panel'

const closed: AgentPanelState = { isOpen: false, side: 'right', width: null, height: null, chatId: null, starting: usualStart }

/** What was kept of how a chat is to be started, as far as it is one. */
function startOf(kept: unknown): AgentChatStart {
  const { mode, model } = (typeof kept === 'object' && kept !== null ? kept : {}) as { mode?: unknown; model?: unknown }
  const named = (typeof model === 'object' && model !== null ? model : {}) as { provider?: unknown; model?: unknown }
  return {
    mode: mode === 'Auto' ? 'Auto' : 'Manual',
    model:
      typeof named.provider === 'string' && typeof named.model === 'string'
        ? ({ provider: named.provider, model: named.model } as AgentModelChoice)
        : null,
  }
}

function read(): AgentPanelState {
  try {
    const kept = JSON.parse(localStorage.getItem(stateKey) ?? '{}') as Partial<AgentPanelState>
    return {
      isOpen: kept.isOpen === true,
      side: kept.side === 'bottom' ? 'bottom' : 'right',
      width: typeof kept.width === 'number' ? kept.width : null,
      height: typeof kept.height === 'number' ? kept.height : null,
      chatId: typeof kept.chatId === 'string' ? kept.chatId : null,
      starting: startOf(kept.starting),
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
