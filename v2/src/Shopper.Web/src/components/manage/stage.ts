import type { DeskAction } from '../../../types/inertia'

export type Stage = 'editing' | 'confirming' | 'unsure' | 'unchecked' | 'denied' | 'unloaded' | 'gone' | 'reviewing'

export const WORDS: Partial<Record<Stage, string>> = {
  unsure:
    'The shop server did not answer, so this may or may not be saved. Check the connection, then try again. The same change is never saved twice.',
  unchecked: 'The rows could not be checked, and nothing was imported. Check the connection, then check them again.',
  denied: 'You no longer have permission here. Ask a manager to check whether this was saved.',
  unloaded: 'The latest details could not be loaded. Check the connection, then load them again.',
  gone: 'This is no longer in the list, or can no longer be changed this way. Close this and search again.',
}

/** What to do next, when nothing is wrong. */
export const NOTES: Partial<Record<Stage, string>> = {
  confirming: 'Check the details, then confirm.',
  reviewing: 'These are the latest details, with your own changes kept. Check them, then save.',
}

export const valuesOf = (action: DeskAction): Record<string, string> =>
  Object.fromEntries(action.fields.map((field) => [field.key, field.value]))

export function open(dialog: HTMLDialogElement) {
  dialog.showModal()
  return () => dialog.close()
}

/** The pressed button is disabled while it works, so the answer takes the focus it lost. */
export function focus(message: HTMLElement | null) {
  message?.focus()
}
