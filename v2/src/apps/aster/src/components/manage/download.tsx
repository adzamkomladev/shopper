import { useState, type KeyboardEvent, type MouseEvent } from 'react'
import type { DeskAction } from '../../../types/inertia'

const NETWORK = 'The archive did not finish downloading. Check the connection, then try again.'
const SERVER = 'The shop server could not prepare the archive. Try again in a moment.'

type Props = { action: DeskAction; id: string; describedBy: string }

/**
 * The archive is a real link, so it still downloads if this script never ran. Pressing it fetches the file here
 * instead, so a refusal, an expired session or a dropped connection is told to the person rather than saved as a file.
 */
export function DownloadArchive({ action, id, describedBy }: Props) {
  const [pending, setPending] = useState(false)
  const [saved, setSaved] = useState(false)
  const [issue, setIssue] = useState('')
  const href = `/manage/exports/${id}`

  const press = async (event: MouseEvent<HTMLAnchorElement>) => {
    // Opening in a new tab or window is the browser's own business.
    if (event.button || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return
    event.preventDefault()
    if (pending) return
    setPending(true)
    setSaved(false)
    setIssue('')
    const failure = await save(href).then(
      () => '',
      (error: unknown) => (error instanceof Refusal ? error.message : NETWORK),
    )
    setPending(false)
    setSaved(!failure)
    setIssue(failure)
  }

  // A link answers Enter; a button also answers Space, and the till's people expect both here.
  const space = (event: KeyboardEvent<HTMLAnchorElement>) => {
    if (event.key !== ' ') return
    event.preventDefault()
    event.currentTarget.click()
  }

  const note = issue || (pending ? 'Preparing the archive…' : saved ? 'Archive saved to your downloads.' : '')
  return (
    <>
      <a
        href={href}
        download
        data-row
        aria-describedby={describedBy}
        aria-disabled={pending || undefined}
        onClick={press}
        onKeyDown={space}
        className="inline-flex min-h-11 items-center justify-center gap-2 rounded-lg border border-line bg-surface px-4 font-medium whitespace-nowrap text-ink transition-[background-color,opacity] duration-100 hover:bg-sunk active:bg-sunk aria-disabled:cursor-progress aria-disabled:bg-sunk aria-disabled:text-quiet"
      >
        {action.label}
      </a>
      <p
        role={issue ? 'alert' : 'status'}
        className={`basis-full text-sm wrap-anywhere @3xl:text-right ${issue ? 'text-danger' : 'text-quiet'} ${note ? '' : 'sr-only'}`}
      >
        {note}
      </p>
    </>
  )
}

/** A reason the person can act on, as opposed to a dropped connection. */
class Refusal extends Error {}

async function save(href: string) {
  const response = await fetch(href, { credentials: 'same-origin' })
  // An ended session redirects to the sign-in page, which still answers 200 with a page, not an archive.
  if (response.redirected || response.status === 401)
    throw new Refusal('Your session has ended. Sign in again, then download the archive.')
  if (response.status === 403) throw new Refusal('You no longer have permission to download archives.')
  if (response.status === 404) throw new Refusal('This archive is no longer available. Refresh the list.')
  // The server words these two itself (an archive over the size cap, receipt storage switched off).
  if (response.status === 409 || response.status === 503) {
    const reason = await refusalOf(response)
    if (reason) throw new Refusal(reason)
  }
  if (response.status >= 500) throw new Refusal(SERVER)
  if (!response.ok) throw new Refusal('The shop server did not accept this download. Refresh the page and try again.')
  if (!response.headers.get('Content-Type')?.startsWith('application/zip'))
    throw new Refusal('The shop server sent something other than an archive. Refresh the page and try again.')
  const url = URL.createObjectURL(await response.blob())
  const file = document.createElement('a')
  file.href = url
  file.download = nameOf(response.headers.get('Content-Disposition'))
  file.click()
  // Revoking at once can cancel a save the browser has not started reading yet.
  setTimeout(() => URL.revokeObjectURL(url), 1000)
}

/** The server's own sentence from an ErrorResponse, or nothing when the body is not one we know. */
async function refusalOf(response: Response) {
  const body: unknown = await response.json().catch(() => null)
  if (typeof body !== 'object' || body === null) return ''
  const { error, code } = body as { error?: unknown; code?: unknown }
  const known = code === 'CONFLICT' || code === 'STORAGE_OFF'
  return known && typeof error === 'string' ? error.trim().slice(0, 300) : ''
}

/** The name the server chose, or a safe one when the header is missing or unreadable. */
function nameOf(disposition: string | null) {
  const encoded = disposition?.match(/filename\*=(?:UTF-8|utf-8)''([^;]+)/)?.[1]
  const plain = disposition?.match(/filename="?([^";]+)"?/)?.[1]
  const name = encoded ? decodeURIComponentSafe(encoded) : plain
  return name?.endsWith('.shopper') ? name : 'shopper-archive.shopper'
}

const decodeURIComponentSafe = (value: string) => {
  try {
    return decodeURIComponent(value)
  } catch {
    return undefined
  }
}
