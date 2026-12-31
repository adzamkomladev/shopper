import { useId, useRef, useState, type ChangeEvent } from 'react'
import { Button } from '@shopper/v2-webui/components/controls'

const LIMIT = 50_000
const BINARY = 1024 * 1024
const TOO_LONG = 'That is more than 50,000 characters. Import it in smaller parts.'
const TOO_BIG = 'That workbook is larger than 1 MiB. Remove unused sheets or images, or save it as CSV.'
const EXAMPLE = 'SKU,Name,Selling Price,Tax Class\nMILO-400,Milo 400 g,68.50,standard'
const XLSX = 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet'
/** How an Excel workbook travels in the one `rows` value; the server reads it back as bytes. */
const WORKBOOK = `data:${XLSX};base64,`
const CHUNK = 0x8000

type Props = {
  label: string
  required: boolean
  value: string
  onChange: (value: string) => void
  /** Tells the form to wait: it must not be submitted while a file is still being read. */
  onHold: (held: boolean) => void
}

/** Rows pasted from a spreadsheet, or read from a CSV or Excel file. Nothing leaves the page until the rows are checked. */
export function Spreadsheet({ label, required, value, onChange, onHold }: Props) {
  const id = useId()
  // The newest edit or choice wins; a file still being read when it happens is dropped, not applied on top.
  const turn = useRef(0)
  const chooser = useRef<HTMLInputElement>(null)
  const [issue, setIssue] = useState('')
  const [name, setName] = useState('')
  // The file being read right now, or empty.
  const [reading, setReading] = useState('')
  const workbook = value.startsWith(WORKBOOK)
  // Said rather than cut short with maxLength, which would drop the last rows of a paste silently.
  const tooLong = !workbook && value.length > LIMIT ? TOO_LONG : ''
  const problem = tooLong || issue

  /** Every edit and every file choice lands here first, so rows once checked can never outlive what replaced them. */
  const change = (rows: string) => {
    turn.current++
    setIssue('')
    setReading('')
    onHold(false)
    onChange(rows)
  }
  const read = async ({ currentTarget: input }: ChangeEvent<HTMLInputElement>) => {
    const file = input.files?.[0]
    if (!file) return
    // Lets the same file be chosen again once it is corrected.
    input.value = ''
    const excel = file.name.toLowerCase().endsWith('.xlsx') || file.type === XLSX
    change('')
    const mine = turn.current
    setName(file.name)
    // UTF-8 needs at most three bytes for each character counted.
    if (file.size > (excel ? BINARY : LIMIT * 3)) {
      setIssue(excel ? TOO_BIG : TOO_LONG)
      return
    }
    setReading(file.name)
    onHold(true)
    const bytes = await file.arrayBuffer().then(
      (buffer) => new Uint8Array(buffer),
      () => null,
    )
    if (mine !== turn.current) return
    setReading('')
    onHold(false)
    const rows = bytes === null ? null : excel ? WORKBOOK + base64(bytes) : text(bytes)
    if (rows === null) {
      setIssue('That file could not be read. In the spreadsheet, save it as “CSV UTF-8”, then choose it again.')
      return
    }
    onChange(rows)
  }

  return (
    <div className="grid gap-4">
      <div>
        {workbook ? (
          <div className="flex flex-wrap items-center gap-3 rounded-lg border border-field bg-surface p-3">
            <p className="min-w-0 flex-1 wrap-anywhere">
              <span className="block text-sm font-medium">{label}</span>
              <strong className="block font-semibold">{name || 'Excel workbook'}</strong>
              <span className="text-sm text-quiet">Read when you check the rows. Nothing is sent before that.</span>
            </p>
            <Button
              look="quiet"
              onClick={() => {
                change('')
                chooser.current?.focus()
              }}
            >
              Clear
            </Button>
          </div>
        ) : (
          <>
            <label htmlFor={id} className="mb-1.5 block text-sm font-medium">
              {label}
            </label>
            <textarea
              id={id}
              ref={(box) => {
                box?.setCustomValidity(problem)
              }}
              rows={9}
              wrap="off"
              spellCheck={false}
              autoComplete="off"
              required={required}
              placeholder={EXAMPLE}
              value={value}
              aria-invalid={problem ? true : undefined}
              aria-describedby={problem ? `${id}-problem ${id}-note` : `${id}-note`}
              onChange={(event) => change(event.target.value)}
              onInvalid={(event) => {
                event.preventDefault()
                if (!tooLong) setIssue((now) => now || 'Paste the rows, or choose a file.')
                event.currentTarget.focus()
              }}
              onKeyDown={(event) => {
                if (event.key !== 'Enter' || !(event.ctrlKey || event.metaKey) || event.repeat) return
                event.preventDefault()
                event.currentTarget.form?.requestSubmit()
              }}
              className={`num block w-full rounded-lg border bg-surface px-3 py-2 text-base placeholder:text-quiet ${problem ? 'border-danger' : 'border-field'}`}
            />
          </>
        )}
        {problem && (
          <p id={`${id}-problem`} role="alert" className="mt-1.5 text-sm text-danger">
            {problem}
          </p>
        )}
        {reading && (
          <p role="status" className="mt-1.5 text-sm text-quiet wrap-anywhere">
            Reading {reading}…
          </p>
        )}
        <p id={`${id}-note`} className="mt-1.5 text-sm text-quiet">
          Copy from a spreadsheet, paste CSV, or choose an Excel workbook, up to 100 products. The first row names the
          columns: SKU, Name, Selling Price, Tax Class. Unit, Barcodes, Pack Barcode, Pack Qty, Department, Category,
          Supplier and Online are optional. A new SKU adds a product. A SKU you already have updates it, but its tax
          class must stay the same.{workbook ? '' : ' Ctrl+Enter checks the rows.'}
        </p>
      </div>
      <div>
        <label htmlFor={`${id}-file`} className="mb-1.5 block text-sm font-medium">
          {workbook ? 'Replace it with another file' : 'Or fill the box from an Excel or CSV file'}
        </label>
        <input
          id={`${id}-file`}
          ref={chooser}
          type="file"
          accept={`.xlsx,.csv,.tsv,.txt,${XLSX},text/csv,text/plain`}
          onChange={read}
          className="block min-h-11 w-full text-sm text-quiet file:mr-3 file:min-h-11 file:cursor-pointer file:rounded-lg file:border file:border-solid file:border-line file:bg-surface file:px-4 file:font-medium file:text-ink hover:file:bg-sunk"
        />
      </div>
    </div>
  )
}

/** `null` when the bytes are not UTF-8, so a wrongly saved file is refused rather than imported garbled. */
const text = (bytes: Uint8Array) => {
  try {
    return new TextDecoder('utf-8', { fatal: true }).decode(bytes)
  } catch {
    return null
  }
}

const base64 = (bytes: Uint8Array) =>
  btoa(
    Array.from({ length: Math.ceil(bytes.length / CHUNK) }, (_, at) =>
      String.fromCharCode(...bytes.subarray(at * CHUNK, (at + 1) * CHUNK)),
    ).join(''),
  )
