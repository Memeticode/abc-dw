import { useId, useLayoutEffect, useRef, useState, type ReactNode } from 'react'
import { CloseIcon } from './icons'

interface DialogProps {
  title: string
  /** Called when the user closes the dialog, with the close button or the Escape key. */
  onClose: () => void
  /** `center` is a box in the middle of the window; `side` is a panel along its right edge. */
  placement?: 'center' | 'side'
  /** A wider box, for content such as SQL. */
  wide?: boolean
  /** A box wider still, for a form with a table of many columns. */
  wider?: boolean
  children: ReactNode
}

/**
 * A modal dialog. While it is open the rest of the page cannot be used, and the keyboard
 * stays inside it. The content gives its own body and footer, with the classes
 * `dialog-body` and `dialog-footer`. A field of the content that has `autoFocus` has the
 * keyboard when the dialog opens; without one, the close button has it.
 */
export function Dialog({ title, onClose, placement = 'center', wide = false, wider = false, children }: DialogProps) {
  const dialog = useRef<HTMLDialogElement>(null)
  const titleId = useId()

  // The content is put in once the dialog is open. React gives a field with autoFocus the
  // keyboard as the field is put in, which cannot be done while the dialog is closed, and
  // opening it afterwards would hand the keyboard to the close button. Both happen before
  // the page is drawn, so the dialog is never seen without its content.
  const [opened, setOpened] = useState(false)
  useLayoutEffect(() => {
    if (dialog.current && !dialog.current.open) {
      dialog.current.showModal()
    }
    // oxlint-disable-next-line react/set-state-in-effect -- the second render is the point: it puts the content in the open dialog
    setOpened(true)
  }, [])

  return (
    <dialog
      ref={dialog}
      className={`dialog ${placement}${wide ? ' wide' : ''}${wider ? ' wider' : ''}`}
      aria-labelledby={titleId}
      onClose={onClose}
    >
      <header className="dialog-header">
        <h2 id={titleId}>{title}</h2>
        <button type="button" className="icon-button" aria-label="Close" onClick={onClose}>
          <CloseIcon />
        </button>
      </header>
      {opened && children}
    </dialog>
  )
}
