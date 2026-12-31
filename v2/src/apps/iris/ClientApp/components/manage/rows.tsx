import { useId } from 'react'
import type { DeskAction, DeskRow } from '../../../types/inertia'
import { Button } from '@shopper/v2-webui/components/controls'
import { DownloadArchive } from './download'

type Props = { rows: DeskRow[]; onTask: (action: DeskAction, row: DeskRow) => void }

/** Up and down move through every button, and through records that only need reading. */
export function DeskRows({ rows, onTask }: Props) {
  return (
    <ul>
      {rows.map((row, index) => (
        // Records that are only read are named by their title, which can repeat.
        <Row key={`${row.id}-${index}`} row={row} onTask={onTask} />
      ))}
    </ul>
  )
}

function Row({ row, onTask }: { row: DeskRow; onTask: Props['onTask'] }) {
  const title = useId()
  return (
    <li
      aria-labelledby={title}
      {...(row.actions.length === 0 && { 'data-row': true, tabIndex: -1 })}
      className="flex flex-wrap gap-x-6 gap-y-2 border-b border-line px-4 py-3 -outline-offset-2 lg:px-6 @3xl:items-center"
    >
      {/* The text keeps at least 20rem; actions that do not fit beside it wrap below, then wrap among themselves. */}
      <div className="flex min-w-0 flex-[1_1_100%] items-start justify-between gap-4 @3xl:flex-[1_1_20rem]">
        <div className="min-w-0 wrap-anywhere">
          <p id={title} className="font-medium">
            {row.title}
          </p>
          {row.detail && <p className="num text-sm whitespace-pre-line text-quiet">{row.detail}</p>}
        </div>
        {row.amount && <span className="num max-w-1/2 shrink-0 text-right font-medium">{row.amount}</span>}
      </div>
      {row.actions.length > 0 && (
        <div className="flex max-w-full min-w-0 flex-wrap gap-2 @3xl:ml-auto @3xl:justify-end">
          {row.actions.map((action) =>
            action.key === 'download' ? (
              <DownloadArchive key={action.key} action={action} id={row.id} describedBy={title} />
            ) : (
              <Button key={action.key} data-row aria-describedby={title} onClick={() => onTask(action, row)}>
                {action.label}
              </Button>
            ),
          )}
        </div>
      )}
    </li>
  )
}
