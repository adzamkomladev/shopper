import { useSyncExternalStore } from 'react'

const wide = window.matchMedia('(min-width: 64rem)')
function subscribe(changed: () => void) {
  wide.addEventListener('change', changed)
  return () => wide.removeEventListener('change', changed)
}

export function useWide() {
  return useSyncExternalStore(subscribe, () => wide.matches)
}
