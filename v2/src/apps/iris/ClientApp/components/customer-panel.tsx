import { useState, type ReactNode } from 'react'
import { Link, router, usePage } from '@inertiajs/react'
import { amount } from '@shopper/v2-webui/lib/format'
import { routes } from '../../types/routes'
import type { CustomerFile, CustomerRights } from '../../types/inertia'
import { AccountEntries } from './account-entries'
import { AccountPayment, CreditLimit } from './account-forms'
import { Button } from '@shopper/v2-webui/components/controls'
import { CustomerForm } from './customer-form'
import { SidePanel } from './side-panel'
import { Total } from './total'

type Doing = 'pay' | 'limit' | 'edit' | null
type Props = {
  file: CustomerFile
  /** Tells two alike records apart. */ number: string
  may: CustomerRights
  points: boolean
  onClose: () => void
}

export function CustomerPanel({ file, number, may, points, onClose }: Props) {
  const { url } = usePage()
  const [doing, setDoing] = useState<Doing>(() =>
    may.manage && new URLSearchParams(url.split('?')[1]).get('action') === 'pay' ? 'pay' : null,
  )
  const [problem, setProblem] = useState('')
  const { customer, account } = file
  const done = () => setDoing(null)
  const archived = customer.archivedAt !== null
  // A limit or an archive applies at every branch, so a manager of only some branches cannot change it.
  const everywhere = may.manage && may.shopWide
  const archive = () =>
    router.visit(archived ? routes.customers.restore(customer.id) : routes.customers.archive(customer.id), {
      preserveScroll: true,
      preserveState: true,
      onStart: () => setProblem(''),
      onError: (errors) => setProblem(errors['form'] ?? ''),
    })
  return (
    <SidePanel
      title={customer.businessName ?? customer.name}
      under={<Under file={file} number={number} />}
      onClose={onClose}
    >
      <div className="p-4 pb-0 lg:p-6 lg:pb-0">
        <p className="text-sm text-quiet">
          {account.balance < 0 ? 'Their deposit' : account.balance > 0 ? 'They owe' : 'Nothing owed'}
        </p>
        <Total value={Math.abs(account.balance)} className="text-4xl" />
        <dl className="num mt-3 flex flex-wrap gap-x-6 gap-y-1 text-sm">
          <Figure name="Credit limit">{account.limit > 0 ? amount(account.limit) : 'None'}</Figure>
          {account.eligible && <Figure name="Can spend">{amount(account.available)}</Figure>}
          {(points || account.points !== 0) && (
            <Figure name="Points">
              {account.points.toLocaleString('en-GH')}
              {account.points > 0 && ` (${amount(account.points * account.pointValue)})`}
            </Figure>
          )}
        </dl>
      </div>
      {doing === null && (
        <div className="grid gap-2 p-4 lg:px-6">
          {may.manage && (
            <Button id="take-payment" look={account.balance > 0 ? 'primary' : 'plain'} onClick={() => setDoing('pay')}>
              Take a payment
            </Button>
          )}
          <div className="grid auto-cols-fr grid-flow-col gap-2 empty:hidden">
            {everywhere && !archived && <Button onClick={() => setDoing('limit')}>Credit limit</Button>}
            {may.edit && !archived && <Button onClick={() => setDoing('edit')}>Edit</Button>}
            {everywhere && <Button onClick={archive}>{archived ? 'Bring back' : 'Archive'}</Button>}
          </div>
          {may.statements && !archived && (
            <Link
              className="inline-flex min-h-11 items-center justify-center rounded-lg border border-line font-medium hover:bg-sunk"
              href={`/customers/${customer.id}/statements`}
            >
              Statement links
            </Link>
          )}
          {problem && (
            <p role="alert" className="text-sm text-danger">
              {problem}
            </p>
          )}
        </div>
      )}
      {doing === 'pay' && <AccountPayment file={file} onDone={done} />}
      {doing === 'limit' && <CreditLimit file={file} onDone={done} />}
      {doing === 'edit' && <CustomerForm customer={customer} onDone={done} onCancel={done} />}
      <AccountEntries entries={file.entries} />
    </SidePanel>
  )
}

function Under({ file: { customer, verified }, number }: Pick<Props, 'file' | 'number'>) {
  const parts = [
    customer.businessName && customer.name,
    customer.phone,
    number,
    customer.tin && `TIN ${customer.tin}`,
    verified && 'Identity checked',
    customer.archivedAt && 'Archived',
  ].filter(Boolean)
  return parts.join(' · ')
}

function Figure({ name, children }: { name: string; children: ReactNode }) {
  return (
    <div className="flex gap-1.5">
      <dt className="text-quiet">{name}</dt>
      <dd className="font-medium">{children}</dd>
    </div>
  )
}
