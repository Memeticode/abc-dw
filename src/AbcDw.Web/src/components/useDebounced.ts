import { useEffect, useState } from 'react'

/**
 * A value as it was once it had stayed the same for a moment. It is for asking the server
 * about what is typed when the typing pauses, and not at every letter.
 */
export function useDebounced<T>(value: T, delayMs: number): T {
  const [settled, setSettled] = useState(value)

  useEffect(() => {
    const timer = window.setTimeout(() => setSettled(value), delayMs)
    return () => window.clearTimeout(timer)
  }, [value, delayMs])

  return settled
}
