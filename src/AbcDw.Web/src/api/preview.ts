// What the API answers when a change is sent with ?preview=true.

export interface PreviewStep {
  description: string
  statements: string[]
}

/** What a change to a database would do, worked out without making it. */
export interface Preview {
  wouldSucceed: boolean
  steps: PreviewStep[]
  failureReason: string | null
  /** What the change would cost beyond what was asked for, such as values in a history that would be cleared. */
  warnings: string[]
}
