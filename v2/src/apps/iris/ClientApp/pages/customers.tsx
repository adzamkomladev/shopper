import { Head } from '@inertiajs/react'
import { useRef, useState } from 'react'
import { Button } from '@shopper/v2-webui/components/controls'
import { CustomerForm } from '../components/customer-form'
import { CustomerPanel } from '../components/customer-panel'
import { PointsPanel } from '../components/points-panel'
import { Nothing, SearchList } from '@shopper/v2-webui/components/search-list'
import { Shell } from '../components/shell'
import { SidePanel } from '../components/side-panel'
import { amount, when } from '@shopper/v2-webui/lib/format'
import { shortcuts } from '@shopper/v2-webui/lib/shortcuts'
import { reference } from '../lib/twins'
import { show } from '../lib/visit'
import { routes } from '../../types/routes'
import type { CustomerRow, CustomersPage } from '../../types/inertia'

const PAGE = 50
const COLUMNS =
  'grid grid-cols-[minmax(0,1fr)_auto] items-center gap-4 px-4 lg:px-6 @3xl:grid-cols-[minmax(0,1.6fr)_minmax(0,1fr)_7rem_10rem]'

export default function Customers({ search, customers = [], selected, loyalty, may }: CustomersPage) {
  const box = useRef<HTMLInputElement>(null)
  const [aside, setAside] = useState<'add' | 'points' | null>(null)
  const go = (query: { search?: string; customer?: string | undefined }, only: string[], after?: () => void) =>
    show(
      routes.customers.url(),
      { search: search || undefined, customer: selected?.customer.id, ...query },
      only,
      after,
    )

  const open = (id: string) => {
    setAside(null)
    go({ customer: id }, ['selected'])
  }
  const close = () => {
    setAside(null)
    const row = selected && `customer-${selected.customer.id}`
    if (row) go({ customer: undefined }, ['selected'], () => document.getElementById(row)?.focus())
    else box.current?.focus()
  }
  const beside = aside || selected
  return (
    <Shell
      ref={shortcuts({
        '/': () => box.current?.select(),
        ...(beside && { Escape: close }),
        ...(may.manage && { 'Alt+A': () => document.getElementById('take-payment')?.click() }),
      })}
    >
      <Head title="Customers" />
      <div className={`grid h-full ${beside ? 'lg:grid-cols-[minmax(0,1fr)_25rem]' : ''}`}>
        <SearchList
          label="Customers"
          find="Name or phone"
          search={search}
          autoFocus={!beside}
          box={box}
          onFind={(text) => go({ search: text }, ['search', 'customers'])}
          actions={
            <>
              {may.manage && may.shopWide && loyalty && (
                <Button look="quiet" onClick={() => setAside('points')}>
                  Points
                </Button>
              )}
              {may.edit && (
                <Button look="primary" onClick={() => setAside('add')}>
                  <span>
                    Add<span className="max-sm:sr-only"> customer</span>
                  </span>
                </Button>
              )}
            </>
          }
        >
          {customers.length === 0 ? (
            <Nothing title={search ? `Nobody matches “${search}”` : 'No customers yet'}>
              {search
                ? 'Try part of the name or the phone number.'
                : 'Add the first one here, or at a till while selling.'}
            </Nothing>
          ) : (
            <Rows customers={customers} selected={aside ? undefined : selected?.customer.id} open={open} />
          )}
        </SearchList>
        {aside === 'add' && (
          <SidePanel title="New customer" under="Every till can find them once saved" onClose={close}>
            <CustomerForm name={customers.length === 0 ? search : ''} onDone={() => setAside(null)} onCancel={close} />
          </SidePanel>
        )}
        {aside === 'points' && loyalty && <PointsPanel settings={loyalty} onClose={close} />}
        {!aside && selected && (
          <CustomerPanel
            key={selected.customer.id}
            file={selected}
            number={reference(selected.customer, customers)}
            may={may}
            points={loyalty?.enabled ?? false}
            onClose={close}
          />
        )}
      </div>
    </Shell>
  )
}

type RowsProps = { customers: CustomerRow[]; selected: string | undefined; open: (id: string) => void }

function Rows({ customers, selected, open }: RowsProps) {
  return (
    <>
      <div
        aria-hidden
        className={`sticky top-0 h-9 border-b border-line bg-page text-sm text-quiet @max-3xl:hidden ${COLUMNS}`}
      >
        <span>Customer</span>
        <span>Last sale</span>
        <span className="text-right">Points</span>
        <span className="text-right">Balance, GH₵</span>
      </div>
      <ul>
        {customers.map((customer) => (
          <li key={customer.id}>
            <button
              type="button"
              id={`customer-${customer.id}`}
              data-row
              aria-current={selected === customer.id || undefined}
              onClick={() => open(customer.id)}
              className={`min-h-14 w-full border-b border-line py-2 text-left -outline-offset-2 hover:bg-surface aria-[current=true]:bg-tint ${COLUMNS}`}
            >
              <span className="min-w-0">
                <span className="block truncate font-medium">
                  {customer.businessName ?? customer.name}
                  {customer.archived && <span className="font-normal text-quiet"> (archived)</span>}
                </span>
                <span className="num block truncate text-sm text-quiet">
                  {customer.phone}
                  {[customer.businessName && customer.name, reference(customer, customers)]
                    .filter(Boolean)
                    .map((part) => ` · ${part}`)}
                </span>
              </span>
              <span className="truncate text-quiet first-letter:uppercase @max-3xl:hidden">
                {customer.lastSale ? when(customer.lastSale) : 'None yet'}
              </span>
              <span className="num text-right text-quiet @max-3xl:hidden">
                {customer.points.toLocaleString('en-GH')}
              </span>
              <Balance customer={customer} />
            </button>
          </li>
        ))}
      </ul>
      {customers.length === PAGE && (
        <p className="p-6 text-center text-sm text-quiet">Showing the first {PAGE}. Search to narrow the list.</p>
      )}
    </>
  )
}

function Balance({ customer: { balance, limit } }: { customer: CustomerRow }) {
  return (
    <span className="num text-right">
      <span className={`block ${balance === 0 ? 'text-quiet' : 'font-semibold'}`}>
        {balance === 0 ? '—' : `${balance > 0 ? 'Owes' : 'Deposit'} ${amount(Math.abs(balance))}`}
      </span>
      {limit > 0 && (
        <span className={`block text-sm ${balance > limit ? 'text-danger' : 'text-quiet'}`}>
          {balance > limit ? 'over the limit' : `limit ${amount(limit)}`}
        </span>
      )}
    </span>
  )
}
