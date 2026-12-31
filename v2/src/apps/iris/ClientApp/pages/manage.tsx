import { Head, router } from '@inertiajs/react'
import { useRef, useState } from 'react'
import type { DeskAction, DeskRow, ManagementPage } from '../../types/inertia'
import { routes } from '../../types/routes'
import { Button } from '@shopper/v2-webui/components/controls'
import { TaskDialog, type Task } from '../components/manage/dialog'
import { Period } from '../components/manage/period'
import { DeskRows } from '../components/manage/rows'
import { Related, Sections } from '../components/manage/sections'
import { Nothing, SearchList } from '@shopper/v2-webui/components/search-list'
import { Shell } from '../components/shell'
import { shortcuts } from '@shopper/v2-webui/lib/shortcuts'

/** Areas that depend on a date, and what that date means there. */
const DATED: Record<string, string> = {
  records: 'Day',
  reports: 'Day',
  'dead-stock': 'As of',
  products: 'Day',
  finance: 'Day',
  journal: 'Day',
  statements: 'Day',
  ageing: 'Day',
  integrity: 'Day',
  tax: 'Day',
  returns: 'Any day in the month',
  fiscal: 'Day',
  audit: 'Day',
}

type Query = { section: string; search: string; day: string; days: string; page: number }

export default function Manage({ desk, page }: ManagementPage) {
  const box = useRef<HTMLInputElement>(null)
  const [task, setTask] = useState<Task | null>(null)
  const [saved, setSaved] = useState('')
  const [busy, setBusy] = useState(false)
  const [failed, setFailed] = useState<{ query: Query; denied: boolean } | null>(null)
  const label = desk.sections.find((section) => section.value === desk.section)?.label ?? 'Tasks'
  const dated = DATED[desk.section]
  const here: Query = {
    section: desk.section,
    search: desk.search,
    day: dated ? desk.day : '',
    days: desk.section === 'dead-stock' ? String(desk.days) : '',
    page,
  }

  const load = (query: Query, replace = true) => {
    const lost = (denied: boolean) => {
      setFailed({ query, denied })
      return false as const
    }
    setSaved('')
    router.get(
      routes.manage.url(),
      Object.fromEntries(Object.entries(query).flatMap(([key, value]) => (value ? [[key, String(value)]] : []))),
      {
        replace,
        preserveState: true,
        preserveScroll: true,
        onStart: () => setBusy(true),
        onSuccess: () => setFailed(null),
        onNetworkError: () => lost(false),
        onHttpException: (response) => lost(response.status === 403),
        onFinish: () => setBusy(false),
      },
    )
  }
  const refresh = () => load(failed?.query ?? here)
  const turn = (to: number) => load({ ...here, page: to })
  const start = (action: DeskAction, row?: DeskRow) => {
    setSaved('')
    setTask({ section: desk.section, action, ...(row && { row }) })
  }

  return (
    <Shell
      ref={shortcuts({
        '/': () => box.current?.select(),
        F8: refresh,
        ...(page > 0 && { '[': () => turn(page - 1) }),
        ...(desk.more && { ']': () => turn(page + 1) }),
        ...Object.fromEntries(desk.actions.map((action, index) => [`Alt+${index + 1}`, () => start(action)])),
      })}
    >
      <Head title={`${label} · Management`} />
      <div className="grid h-full max-lg:grid-rows-[auto_minmax(0,1fr)] lg:grid-cols-[14rem_minmax(0,1fr)]">
        <Sections
          sections={desk.sections}
          current={desk.section}
          onOpen={(section) => load({ section, search: '', day: '', days: '', page: 0 }, false)}
        />
        <div key={desk.section} aria-busy={busy} className="flex min-h-0 min-w-0 flex-col">
          <header className="grid gap-3 border-b border-line bg-surface px-4 py-3 lg:px-6">
            <div className="flex flex-wrap items-start justify-between gap-x-4 gap-y-2">
              <div className="min-w-0">
                <h2 className="text-xl font-semibold">{label}</h2>
                <p className="max-w-[65ch] text-sm text-quiet">{desk.description}</p>
              </div>
              <div className="flex flex-wrap items-center gap-2">
                <Related section={desk.section} licence={desk.licence} />
                <Button keys="F8" busy={busy} onClick={refresh}>
                  Refresh
                </Button>
              </div>
            </div>
            {(dated || desk.actions.length > 0) && (
              <div className="flex flex-wrap items-end gap-2">
                <Period
                  dated={dated}
                  day={desk.day}
                  days={here.days ? desk.days : null}
                  onDay={(day) => load({ ...here, day, page: 0 })}
                  onDays={(days) => load({ ...here, days, page: 0 })}
                />
                {desk.actions.map((action, index) => (
                  <Button
                    key={action.key}
                    look={index === 0 ? 'primary' : 'plain'}
                    {...(index < 9 && { keys: `Alt+${index + 1}` })}
                    onClick={() => start(action)}
                  >
                    {action.label}
                  </Button>
                ))}
              </div>
            )}
            {failed && !busy && (
              <div role="alert" className="flex flex-wrap items-center gap-x-4 gap-y-2 text-danger">
                <p className="min-w-0 flex-1 basis-64">
                  {failed.denied
                    ? 'You no longer have permission to open that. Ask a manager. The list below may be out of date.'
                    : 'The shop server did not answer. The list below may be out of date. Check the connection, then try again.'}
                </p>
                <Button onClick={refresh}>Try again</Button>
              </div>
            )}
            <p role="status" className="font-medium text-good empty:hidden">
              {saved}
            </p>
          </header>
          <div className="grid min-h-0 flex-1">
            <SearchList
              label={`${label} list`}
              find={`Search ${label.toLowerCase()}`}
              search={desk.search}
              autoFocus={false}
              box={box}
              onFind={(search) => load({ ...here, search, page: 0 })}
            >
              {desk.rows.length === 0 ? <Empty {...{ desk, page }} /> : <DeskRows rows={desk.rows} onTask={start} />}
              {(page > 0 || desk.more) && (
                <nav aria-label="Pages" className="flex items-center justify-between gap-2 p-3">
                  <Button look="quiet" keys="[" disabled={page === 0 || busy} onClick={() => turn(page - 1)}>
                    Previous
                  </Button>
                  <span className="text-sm text-quiet">Page {page + 1}</span>
                  <Button look="quiet" keys="]" disabled={!desk.more || busy} onClick={() => turn(page + 1)}>
                    Next
                  </Button>
                </nav>
              )}
            </SearchList>
          </div>
        </div>
      </div>
      {task && (
        <TaskDialog
          task={task}
          onSaved={(done, result) => {
            setTask(null)
            setFailed(null)
            setSaved(result || `${done}: saved.`)
          }}
          onClose={(unsure) => {
            setTask(null)
            if (unsure) load(here)
          }}
        />
      )}
    </Shell>
  )
}

function Empty({ desk, page }: ManagementPage) {
  if (page > 0) return <Nothing title="Nothing on this page">Go back to the previous page.</Nothing>
  if (desk.search)
    return <Nothing title={`Nothing matches “${desk.search}”`}>Try part of a name, number or reference.</Nothing>
  if (DATED[desk.section])
    return <Nothing title="Nothing for this date">Choose another date to look further back.</Nothing>
  return (
    <Nothing title="Nothing here yet">
      {desk.actions.length > 0 ? 'Use the buttons above to add the first one.' : 'They appear as the shop works.'}
    </Nothing>
  )
}
