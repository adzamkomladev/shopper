import { useState } from 'react'

const MARK = '[animation:arrive_2s_ease-out]'

/** Marks what arrives while the page is open. What was there when it opened is not news. */
export function useArrivals(present: readonly string[]) {
  const [first] = useState(() => new Set(present))
  return (id: string) => (first.has(id) ? '' : MARK)
}
