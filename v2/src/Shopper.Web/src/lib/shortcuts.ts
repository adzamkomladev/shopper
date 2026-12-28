import type { RefCallback } from 'react'

export type Shortcuts = Record<string, () => void>

/** "F5", "/", "Ctrl+Enter" or "Alt+1". Command counts as Control. With Alt it is the key pressed, not what it types. */
function nameOf(event: KeyboardEvent) {
  if (event.altKey && !event.ctrlKey) return `Alt+${event.code.replace(/^(Key|Digit)/, '')}`
  return `${event.ctrlKey || event.metaKey ? 'Ctrl+' : ''}${event.key}`
}

const typing = (target: EventTarget | null) =>
  target instanceof HTMLElement && target.matches('input, textarea, select, [contenteditable]')

/**
 * Listens on the whole document while the element is on the page. Use it as that element's `ref`. A plain character
 * is left alone while someone types; `onText` gets characters typed at nothing, which is how a scanner that lost its
 * field still works.
 */
export function shortcuts(keys: Shortcuts, onText?: () => void): RefCallback<HTMLElement> {
  return () => {
    const listen = (event: KeyboardEvent) => {
      if (event.defaultPrevented || document.querySelector('dialog[open]')) return
      const name = nameOf(event)
      const plain = event.key.length === 1 && !event.ctrlKey && !event.metaKey && !event.altKey
      if (plain && typing(event.target)) return
      const run = keys[name]
      if (run) {
        event.preventDefault()
        run()
      } else if (plain && event.key !== ' ') onText?.()
    }
    document.addEventListener('keydown', listen)
    return () => document.removeEventListener('keydown', listen)
  }
}
