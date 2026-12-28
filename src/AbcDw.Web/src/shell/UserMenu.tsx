import { useMutation, useQueryClient } from '@tanstack/react-query'
import { useEffect, useId, useRef, useState, type KeyboardEvent } from 'react'
import { createPortal } from 'react-dom'
import { sessionKeys, signOut } from '../api/session'
import { discardAllDrafts } from '../features/reports/drafts'
import { KeyIcon, SignOutIcon, UserIcon } from '../components/icons'
import { ChangePasswordDialog } from './ChangePasswordDialog'
import { useUser } from './session'

/** Where the window is put: beside the navigation, its foot level with the foot of the button that opened it. */
interface Place {
  left: number
  bottom: number
}

/**
 * Who is signed in, at the foot of the navigation. Clicked, it opens a small window that says
 * so in full and offers what the user can do about it: change their password, or sign out.
 *
 * The window is put on the page itself rather than in the navigation, which cuts off whatever
 * reaches past its edge.
 */
export function UserMenu() {
  const user = useUser()
  const queryClient = useQueryClient()
  const menuId = useId()
  const whoId = useId()
  const trigger = useRef<HTMLButtonElement>(null)
  const panel = useRef<HTMLDivElement>(null)
  const [place, setPlace] = useState<Place | null>(null)
  const [changingPassword, setChangingPassword] = useState(false)
  const open = place !== null

  // Signed out, nothing that was read for this user is kept for whoever signs in next.
  const leaving = useMutation({
    mutationFn: signOut,
    onSettled: () => {
      discardAllDrafts()
      queryClient.removeQueries({ predicate: (query) => query.queryKey[0] !== sessionKeys.session[0] })
      return queryClient.invalidateQueries({ queryKey: sessionKeys.session })
    },
  })

  function show() {
    const button = trigger.current
    if (button === null) return
    const nav = (button.closest('nav') ?? button).getBoundingClientRect()
    setPlace({ left: nav.right + 6, bottom: document.documentElement.clientHeight - button.getBoundingClientRect().bottom })
  }

  function close(backToTrigger: boolean) {
    setPlace(null)
    if (backToTrigger) trigger.current?.focus()
  }

  // Open, the first choice has the focus, and a click anywhere else or a change of the window's size closes it.
  useEffect(() => {
    if (!open) return
    panel.current?.querySelector<HTMLElement>('[role="menuitem"]')?.focus()
    const elsewhere = (event: PointerEvent) => {
      const target = event.target as Node
      if (!panel.current?.contains(target) && !trigger.current?.contains(target)) setPlace(null)
    }
    const resized = () => setPlace(null)
    document.addEventListener('pointerdown', elsewhere)
    window.addEventListener('resize', resized)
    return () => {
      document.removeEventListener('pointerdown', elsewhere)
      window.removeEventListener('resize', resized)
    }
  }, [open])

  function onKeyDown(event: KeyboardEvent) {
    const items = [...(panel.current?.querySelectorAll<HTMLElement>('[role="menuitem"]') ?? [])]
    const at = items.indexOf(document.activeElement as HTMLElement)
    const moveTo = (index: number) => items[(index + items.length) % items.length]?.focus()
    switch (event.key) {
      case 'Escape':
      case 'Tab':
        event.preventDefault()
        close(true)
        break
      case 'ArrowDown':
        event.preventDefault()
        moveTo(at + 1)
        break
      case 'ArrowUp':
        event.preventDefault()
        moveTo(at - 1)
        break
      case 'Home':
        event.preventDefault()
        moveTo(0)
        break
      case 'End':
        event.preventDefault()
        moveTo(-1)
        break
    }
  }

  return (
    <div className="nav-user">
      <button
        ref={trigger}
        type="button"
        className="nav-user-who"
        title={`Signed in as ${user.name}`}
        aria-haspopup="menu"
        aria-expanded={open}
        aria-controls={open ? menuId : undefined}
        onClick={() => (open ? close(false) : show())}
      >
        <UserIcon />
        <span>{user.name}</span>
      </button>
      {open &&
        createPortal(
          <div
            ref={panel}
            className="user-menu"
            style={{ left: place.left, bottom: place.bottom }}
            onKeyDown={onKeyDown}
          >
            <div className="user-menu-who" id={whoId}>
              <strong>{user.name}</strong>
              <span>
                {user.role}
                {user.signInMethod !== null && `, signed in with ${user.signInMethod}`}
              </span>
              <small>Changes you make are recorded under this name.</small>
            </div>
            <div role="menu" id={menuId} aria-label="Your account" aria-describedby={whoId}>
              {/* A password is theirs to change who signs in with one. What a provider checks is changed at the provider. */}
              {user.signInMethod === null && (
                <button
                  type="button"
                  role="menuitem"
                  onClick={() => {
                    close(false)
                    setChangingPassword(true)
                  }}
                >
                  <KeyIcon />
                  <span>Change password</span>
                </button>
              )}
              <button type="button" role="menuitem" disabled={leaving.isPending} onClick={() => leaving.mutate()}>
                <SignOutIcon />
                <span>Sign out</span>
              </button>
            </div>
          </div>,
          document.body,
        )}
      {changingPassword && (
        <ChangePasswordDialog
          onClose={() => {
            setChangingPassword(false)
            trigger.current?.focus()
          }}
        />
      )}
    </div>
  )
}
