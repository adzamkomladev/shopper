import { router, useForm } from '@inertiajs/react'
import { useState, type FormEvent } from 'react'
import type { DeskAction, DeskRow, DeskView } from '../../../types/inertia'
import { routes } from '../../../types/routes'
import { Button } from '@shopper/v2-webui/components/controls'
import { uuidv7 } from '../customer-form'
import { TaskFields } from './fields'
import { focus, NOTES, open, valuesOf, WORDS, type Stage } from './stage'

export type Task = { section: string; action: DeskAction; row?: DeskRow }

type Props = {
  task: Task
  /** `result` is what the server reported for this task, such as the counts a check found, or empty. */
  onSaved: (label: string, result: string) => void
  /** `unsure` when the last request never got an answer, so the list may be out of date. */
  onClose: (unsure: boolean) => void
}

/** The form for one task. It keeps what was typed until the server confirms it or the person closes it. */
export function TaskDialog({ task: opened, onSaved, onClose }: Props) {
  const [task, setTask] = useState(opened)
  const [requestId, setRequestId] = useState(uuidv7)
  const [stage, setStage] = useState<Stage>('editing')
  const [loading, setLoading] = useState(false)
  const form = useForm({ values: valuesOf(opened.action) })
  const { action, row } = task
  const { values } = form.data
  const errors = form.errors as Record<string, string>
  const busy = form.processing || loading
  const [held, setHeld] = useState<string[]>([])
  const uploading = held.length > 0
  const rowsKey = action.fields.find((field) => field.kind === 'spreadsheet')?.key
  const sheet = rowsKey !== undefined
  const [proof, setProof] = useState<{ rows: string; version: string; message: string } | null>(null)
  const checked = proof && proof.rows === values[rowsKey ?? ''] ? proof : null
  const checking = sheet && !checked
  const stale = !sheet && errors['code'] === 'CONFLICT'
  const problem = WORDS[stage] ?? errors['form']
  const blocked = stale || stage === 'gone' || stage === 'denied'

  const save = (event: FormEvent) => {
    event.preventDefault()
    if (busy || blocked || uploading) return
    if (action.confirm && !sheet && action.fields.length > 0 && stage !== 'confirming' && stage !== 'unsure') {
      setStage('confirming')
      return
    }
    const sent = values[rowsKey ?? ''] ?? ''
    form.transform((data) => ({
      section: task.section,
      action: action.key,
      requestId,
      id: row?.id ?? '',
      version: checked?.version ?? row?.version ?? '',
      values: data.values,
    }))
    const failed = (next: Stage) => {
      form.clearErrors()
      setStage(next)
      return false as const
    }
    form.post(routes.manage.save.url(), {
      preserveState: true,
      preserveScroll: true,
      onSuccess: ({ flash }) => {
        if (!checking) {
          onSaved(action.label, typeof flash['managementResult'] === 'string' ? flash['managementResult'] : '')
          return
        }
        const version = flash['importPreview']
        const message = flash['importMessage']
        const found = typeof version === 'string' && version !== ''
        setRequestId(uuidv7())
        if (found) setProof({ rows: sent, version, message: typeof message === 'string' ? message : '' })
        setStage(found ? 'editing' : 'unchecked')
      },
      onError: () => {
        if (sheet) setProof(null) // refused for good: the corrected submit needs a fresh id
        setRequestId(uuidv7())
        setStage('editing')
      },
      onNetworkError: () => failed(checking ? 'unchecked' : 'unsure'),
      onHttpException: ({ status }) => failed(status === 403 ? 'denied' : checking ? 'unchecked' : 'unsure'),
    })
  }

  /** Takes the newest version of the record, keeping only what this person changed themselves. */
  const review = () => {
    const unloaded = () => {
      setStage('unloaded')
      return false as const
    }
    router.reload({
      onStart: () => setLoading(true),
      onSuccess: (page) => {
        const desk = page.props['desk'] as DeskView
        const next = row && desk.rows.find((each) => each.id === row.id)
        const offered = (row ? next?.actions : desk.actions)?.find((each) => each.key === action.key)
        form.clearErrors()
        if (!offered) {
          setStage('gone')
          return
        }
        const before = valuesOf(action)
        form.setData('values', {
          ...valuesOf(offered),
          ...Object.fromEntries(
            offered.fields.flatMap(({ key }) => {
              const typed = values[key]
              return typed === undefined || typed === before[key] ? [] : [[key, typed]]
            }),
          ),
        })
        setTask({ section: task.section, action: offered, ...(next && { row: next }) })
        setRequestId(uuidv7())
        setStage('reviewing')
      },
      onNetworkError: unloaded,
      onHttpException: unloaded,
      onFinish: () => setLoading(false),
    })
  }

  return (
    <dialog
      ref={open}
      aria-labelledby="task-title"
      onCancel={(event) => busy && event.preventDefault()}
      onClose={() => onClose(stage === 'unsure')}
      className={`m-auto max-h-[92dvh] overflow-y-auto rounded-xl border border-line bg-surface text-ink ${sheet ? 'w-[min(44rem,94vw)]' : 'w-[min(30rem,94vw)]'}`}
    >
      <form onSubmit={save} aria-busy={busy} className="grid gap-4 p-5">
        <header>
          <h2 id="task-title" className="text-xl font-semibold text-balance">
            {action.label}
          </h2>
          <p role="status" className="wrap-anywhere text-quiet empty:hidden">
            {loading ? 'Loading the latest details…' : !busy ? row?.title : checking ? 'Checking…' : 'Saving…'}
          </p>
        </header>
        <fieldset disabled={busy || blocked || stage === 'unsure'} className="grid gap-4 empty:hidden">
          <TaskFields
            fields={action.fields}
            values={values}
            reviewing={stage === 'reviewing'}
            onChange={(key, typed) => {
              form.setData((data) => ({ ...data, values: { ...data.values, [key]: typed } }))
              if (sheet) setProof(null) // any new rows or file choice ends the old check at once
              if (sheet) setRequestId(uuidv7())
              if (stage === 'confirming' || stage === 'unchecked') setStage('editing')
            }}
            onHold={(key, on) => setHeld((now) => [...now.filter((each) => each !== key), ...(on ? [key] : [])])}
          />
        </fieldset>
        {action.fields.length === 0 && <p>This takes effect as soon as you confirm it.</p>}
        {checked && stage === 'editing' && !busy && (
          <p ref={focus} tabIndex={-1} className="rounded-lg bg-tint p-3 outline-none">
            <strong className="block font-semibold">{checked.message}</strong>
            Nothing is saved yet. Import the products, or change the rows and check them again.
          </p>
        )}
        {NOTES[stage] && !busy && (
          <p ref={focus} tabIndex={-1} className="rounded-lg bg-tint p-3 outline-none">
            {NOTES[stage]}
          </p>
        )}
        {problem && !busy && (
          <p ref={focus} tabIndex={-1} role="alert" className="text-danger outline-none">
            {problem}
          </p>
        )}
        <div className="mt-1 grid grid-cols-[auto_1fr] gap-2">
          <Button look="quiet" disabled={busy} onClick={(event) => event.currentTarget.closest('dialog')?.close()}>
            {blocked || stage === 'unsure' ? 'Close' : 'Cancel'}
          </Button>
          {stale ? (
            <Button look="primary" busy={busy} className="whitespace-normal" onClick={review}>
              Load latest details
            </Button>
          ) : (
            <Button
              type="submit"
              look="primary"
              busy={busy}
              disabled={blocked || uploading}
              className="whitespace-normal"
            >
              {checking
                ? 'Check rows'
                : stage === 'unsure'
                  ? 'Try again'
                  : `${stage === 'confirming' ? 'Confirm: ' : ''}${action.label}`}
            </Button>
          )}
        </div>
      </form>
    </dialog>
  )
}
