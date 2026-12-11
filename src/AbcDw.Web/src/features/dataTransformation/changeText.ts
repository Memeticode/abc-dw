// How what a change did is said, in the history of a transformation and of its validations.

/** Some things as they are listed in a sentence: `the name`, `the name and the SQL`, `the name, the severity, and the SQL`. */
export const listed = (parts: string[]) =>
  parts.length <= 2 ? parts.join(' and ') : `${parts.slice(0, -1).join(', ')}, and ${parts[parts.length - 1]}`
