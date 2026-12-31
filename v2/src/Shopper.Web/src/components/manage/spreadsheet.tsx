import { useId, useState, type ChangeEvent } from 'react'

const LIMIT = 50_000
const TOO_LONG = 'That is more than 50,000 characters. Import it in smaller parts.'
const EXAMPLE = 'SKU,Name,Selling Price,Tax Class\nMILO-400,Milo 400 g,68.50,standard'

type Props = { label: string; required: boolean; value: string; onChange: (value: string) => void }

/** Rows pasted from a spreadsheet or read from a CSV file. The file is read here and only fills the box. */
export function Spreadsheet({ label, required, value, onChange }: Props) {
  const id = useId()
  const [issue, setIssue] = useState('')
  // Said rather than cut short with maxLength, which would drop the last rows of a paste silently.
  const tooLong = value.length > LIMIT ? TOO_LONG : ''
  const problem = tooLong || issue

  const change = (rows: string) => {
    setIssue('')
    onChange(rows)
  }
  const read = async ({ currentTarget: input }: ChangeEvent<HTMLInputElement>) => {
    const file = input.files?.[0]
    if (!file) return
    // Lets the same file be chosen again once it is corrected.
    input.value = ''
    // UTF-8 needs at most three bytes for each character counted.
    if (file.size > LIMIT * 3) {
      setIssue(TOO_LONG)
      return
    }
    try {
      change(new TextDecoder('utf-8', { fatal: true }).decode(await file.arrayBuffer()))
    } catch {
      setIssue('That file could not be read. In the spreadsheet, save it as “CSV UTF-8”, then choose it again.')
    }
  }

  return (
    <div className="grid gap-4">
      <div>
        <label htmlFor={id} className="mb-1.5 block text-sm font-medium">
          {label}
        </label>
        <textarea
          id={id}
          ref={(box) => {
            box?.setCustomValidity(tooLong)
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
            if (!tooLong) setIssue('Paste the rows, or choose a CSV file.')
            event.currentTarget.focus()
          }}
          onKeyDown={(event) => {
            if (event.key !== 'Enter' || !(event.ctrlKey || event.metaKey) || event.repeat) return
            event.preventDefault()
            event.currentTarget.form?.requestSubmit()
          }}
          className={`num block w-full rounded-lg border bg-surface px-3 py-2 text-base placeholder:text-quiet ${problem ? 'border-danger' : 'border-field'}`}
        />
        {problem && (
          <p id={`${id}-problem`} role="alert" className="mt-1.5 text-sm text-danger">
            {problem}
          </p>
        )}
        <p id={`${id}-note`} className="mt-1.5 text-sm text-quiet">
          Copy from a spreadsheet or paste CSV, up to 100 products. The first row names the columns: SKU, Name, Selling
          Price, Tax Class. A new SKU adds a product. A SKU you already have updates it, but its tax class must stay the
          same. Ctrl+Enter checks the rows.
        </p>
      </div>
      <div>
        <label htmlFor={`${id}-file`} className="mb-1.5 block text-sm font-medium">
          Or fill the box from a CSV file
        </label>
        <input
          id={`${id}-file`}
          type="file"
          accept=".csv,.tsv,.txt,text/csv,text/plain"
          onChange={read}
          className="block min-h-11 w-full text-sm text-quiet file:mr-3 file:min-h-11 file:cursor-pointer file:rounded-lg file:border file:border-solid file:border-line file:bg-surface file:px-4 file:font-medium file:text-ink hover:file:bg-sunk"
        />
      </div>
    </div>
  )
}
