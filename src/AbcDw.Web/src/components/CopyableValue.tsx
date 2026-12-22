import { useState } from 'react'

/** A value that is read and copied, not typed: shown as it is, with a button that copies it. */
export function CopyableValue({ id, value, label }: { id: string; value: string; label?: string }) {
  const [copied, setCopied] = useState(false)

  const copy = () => {
    void navigator.clipboard?.writeText(value).then(() => {
      setCopied(true)
      window.setTimeout(() => setCopied(false), 2000)
    })
  }

  return (
    <div className="field-row">
      <input
        id={id}
        type="text"
        className="mono"
        value={value}
        readOnly
        aria-label={label}
        onFocus={(event) => event.target.select()}
      />
      <button type="button" className="button" onClick={copy}>
        {copied ? 'Copied' : 'Copy'}
      </button>
    </div>
  )
}
