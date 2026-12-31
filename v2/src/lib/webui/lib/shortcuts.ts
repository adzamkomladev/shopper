import type { RefCallback } from 'react'

export type Shortcuts = Record<string, () => void>

/** "F5", "/", "Ctrl+Enter" or "Alt+1". Command counts as Control. With Alt it is the key pressed, not what it types. */
function nameOf(event: KeyboardEvent) {
  if (event.ctrlKey && event.shiftKey) return `Ctrl+Shift+${event.code.replace(/^Key/, '')}`
  if (event.altKey && !event.ctrlKey) return `Alt+${event.code.replace(/^(Key|Digit)/, '')}`
  return `${event.ctrlKey || event.metaKey ? 'Ctrl+' : ''}${event.key}`
}

const EDITING = new Set(['Delete', 'ArrowUp', 'ArrowDown'])

/**
 * Whether the focused control needs the key itself: Enter on a button presses it, and Delete in a field edits it.
 * An empty scan box has nothing to edit, and it is where a cashier's cursor rests.
 */
function belongs(event: KeyboardEvent, plain: boolean) {
  const at = event.target
  if (!(at instanceof HTMLElement)) return false
  if (event.key === 'Enter' && !event.ctrlKey && !event.metaKey) return at.matches('a, button, input, textarea, select')
  if (!at.matches('input, textarea, select, [contenteditable]')) return false
  return plain || (EDITING.has(event.key) && !at.matches('[role=combobox]:placeholder-shown'))
}

/**
 * Listens on the whole document while the element is on the page. Use it as that element's `ref`. A key the focused
 * control needs is left to it; `onText` gets characters typed at nothing, which is how a scanner that lost its
 * field still works.
 */
export function shortcuts(
  keys: Shortcuts,
  onText?: () => void,
  target?: Pick<Document, 'addEventListener' | 'removeEventListener'>,
): RefCallback<HTMLElement> {
  return () => {
    const source = target ?? document
    const listen = (event: KeyboardEvent) => {
      if (event.defaultPrevented || document.querySelector('dialog[open]')) return
      const name = nameOf(event)
      const plain = event.key.length === 1 && !event.ctrlKey && !event.metaKey && !event.altKey
      if (belongs(event, plain)) return
      const run = keys[name]
      if (run) {
        event.preventDefault()
        // Holding a key must never confirm a charge or empty a basket.
        if (!event.repeat || name === 'ArrowUp' || name === 'ArrowDown') run()
      } else if (plain && event.key !== ' ') onText?.()
    }
    source.addEventListener('keydown', listen)
    return () => source.removeEventListener('keydown', listen)
  }
}
