import { useId, useRef, useState, type ChangeEvent } from 'react'

const LIMIT = 5 * 1024 * 1024
const NETWORK = 'The upload did not finish. Check the connection, then choose the file again.'

type Props = {
  label: string
  required: boolean
  /** The id the server gave this document once it was stored, or empty. */
  value: string
  onChange: (id: string) => void
  /** Tells the form to wait: it must not be submitted while a file is on its way, or after one was refused. */
  onHold: (held: boolean) => void
}

/** A PDF read here, hashed, and sent straight to storage. Only the id the server returns is kept as the value. */
export function Evidence({ label, required, value, onChange, onHold }: Props) {
  const id = useId()
  // The newest choice owns the field; an older upload that finishes late says nothing.
  const turn = useRef(0)
  const [name, setName] = useState('')
  const [sending, setSending] = useState(false)
  const [issue, setIssue] = useState('')

  const pick = async ({ currentTarget: input }: ChangeEvent<HTMLInputElement>) => {
    const file = input.files?.[0]
    const mine = ++turn.current
    setIssue('')
    onChange('')
    setName(file?.name ?? '')
    setSending(file !== undefined)
    onHold(file !== undefined)
    if (!file) return
    const stored = await store(file).then(
      (document) => ({ document }),
      (error: unknown) => ({ problem: error instanceof Refusal ? error.message : NETWORK }),
    )
    if (mine !== turn.current) return
    setSending(false)
    if ('document' in stored) {
      onHold(false)
      onChange(stored.document)
      return
    }
    // A required document that was refused leaves the task incomplete, so it stays unsubmittable until another is chosen.
    onHold(required)
    // Lets the same file be chosen again once the cause is fixed.
    input.value = ''
    setName('')
    setIssue(stored.problem)
  }

  const note = issue || (sending ? `Uploading ${name}…` : value ? `${name} is uploaded.` : 'PDF, up to 5 MiB.')
  return (
    <div>
      <label htmlFor={id} className="mb-1.5 block text-sm font-medium">
        {label}
      </label>
      <input
        id={id}
        type="file"
        accept="application/pdf,.pdf"
        required={required}
        aria-invalid={issue ? true : undefined}
        aria-describedby={`${id}-note`}
        onChange={pick}
        onInvalid={(event) => {
          event.preventDefault()
          setIssue('Choose the PDF.')
          event.currentTarget.focus()
        }}
        className="block min-h-11 w-full text-sm text-quiet file:mr-3 file:min-h-11 file:cursor-pointer file:rounded-lg file:border file:border-solid file:border-line file:bg-surface file:px-4 file:font-medium file:text-ink hover:file:bg-sunk"
      />
      <p
        id={`${id}-note`}
        role={issue ? 'alert' : 'status'}
        className={`mt-1.5 text-sm wrap-anywhere ${issue ? 'text-danger' : 'text-quiet'}`}
      >
        {note}
      </p>
    </div>
  )
}

/** A reason the person can act on, as opposed to a dropped connection. */
class Refusal extends Error {}

/** Asks for a place to put the file, then puts it there. The file is read once, so what is hashed is what is sent. */
async function store(file: File) {
  if (file.size < 5) throw new Refusal('That file is empty. Choose the PDF again.')
  if (file.size > LIMIT) throw new Refusal('That PDF is more than 5 MiB. Choose a smaller one.')
  if (!globalThis.crypto?.subtle) throw new Refusal('This page needs a secure connection (https) to prepare the file.')
  const bytes = await file.arrayBuffer()
  if (new TextDecoder().decode(bytes.slice(0, 5)) !== '%PDF-')
    throw new Refusal('That is not a PDF. Choose a PDF file.')
  const sha256 = Array.from(new Uint8Array(await crypto.subtle.digest('SHA-256', bytes)), (byte) =>
    byte.toString(16).padStart(2, '0'),
  ).join('')
  const asked = await fetch('/manage/kyb/upload', {
    method: 'POST',
    credentials: 'same-origin',
    headers: { 'Content-Type': 'application/json', Accept: 'application/json', 'X-XSRF-TOKEN': xsrf() },
    body: JSON.stringify({ size: bytes.byteLength, sha256 }),
  })
  if (asked.status === 403) throw new Refusal('You no longer have permission to upload documents here.')
  if (asked.status === 503)
    throw new Refusal('Private document storage is unavailable. Ask support to check the receipts bucket.')
  if (asked.status >= 400 && asked.status < 500)
    throw new Refusal('The shop server did not accept this file. Choose a PDF up to 5 MiB.')
  const grant: { id?: unknown; url?: unknown } = await asked.json()
  if (!asked.ok || typeof grant.id !== 'string' || typeof grant.url !== 'string') throw new Error(NETWORK)
  const put = await fetch(grant.url, {
    method: 'PUT',
    credentials: 'omit',
    headers: { 'Content-Type': 'application/pdf' },
    body: bytes,
  })
  if (!put.ok) throw new Error(NETWORK)
  return grant.id
}

/** The token the page was given in its cookie; the server only accepts it echoed back in a header. */
const xsrf = () =>
  decodeURIComponent(
    document.cookie
      .split('; ')
      .find((cookie) => cookie.startsWith('XSRF-TOKEN='))
      ?.slice('XSRF-TOKEN='.length) ?? '',
  )
