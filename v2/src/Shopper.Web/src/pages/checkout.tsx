import { Head } from '@inertiajs/react'
import { useRef, useState } from 'react'
import { BasketCustomer, type Finding } from '../components/basket-customer'
import { BasketFooter } from '../components/basket-footer'
import { BasketLines } from '../components/basket-lines'
import { Button } from '../components/controls'
import { HeldSales } from '../components/held-sales'
import { Payment } from '../components/payment'
import type { Method } from '../components/payment-fields'
import { RegisterSetup } from '../components/register-setup'
import { ScanBox } from '../components/scan-box'
import { Shell } from '../components/shell'
import { cedis } from '../lib/format'
import { useQueue } from '../lib/queue'
import { shortcuts } from '../lib/shortcuts'
import { routes } from '../../types/routes'
import type { BasketView, CheckoutPage, RegisterView } from '../../types/inertia'

export default function Checkout({ register, basket, ...page }: CheckoutPage) {
  if (register && basket) return <Selling {...page} register={register} basket={basket} />
  return (
    <Shell>
      <Head title="Checkout" />
      <RegisterSetup branches={page.branches} />
    </Shell>
  )
}

const CANNOT: Partial<Record<Method, string>> = {
  momo: 'MoMo is not set up at this register.',
  credit: 'Add a customer with credit left to sell on account.',
  loyalty: 'Add a customer with points to pay with points.',
}

type SellingProps = Omit<CheckoutPage, 'register' | 'basket'> & { register: RegisterView; basket: BasketView }

function Selling({ register, basket, matches = [], find, people = [], who, held = [], may }: SellingProps) {
  const { send, busy } = useQueue()
  const [picked, setPicked] = useState<string | null>(null)
  const [problem, setProblem] = useState('')
  const [wanted, setMethod] = useState<Method>('cash')
  const [finding, setFinding] = useState<Finding>(null)
  const scan = useRef<HTMLInputElement>(null)
  const sheet = useRef<HTMLDialogElement>(null)
  const hold = useRef<HTMLButtonElement>(null)
  const { lines, customer } = basket
  // The last line is the one just scanned, so it is the one the keys act on until another is chosen.
  const current = lines.find((line) => line.id === picked) ?? lines.at(-1)
  const report = { onError: setProblem, onSuccess: () => setProblem('') }
  const methods: Method[] = ['cash', ...(may.momo ? (['momo'] as const) : []), 'card']
  if (customer?.available) methods.push('credit')
  if (customer?.usablePoints) methods.push('loyalty')
  // A customer taken off the sale takes their account and points with them.
  const method = methods.includes(wanted) ? wanted : 'cash'

  const add = (code: string) => {
    setPicked(null)
    send(routes.checkout.lines.add(), { code }, report)
  }
  const remove = (id: string) => send(routes.checkout.lines.remove(id), {}, report)
  const change = (id: string, quantity: string) => send(routes.checkout.lines.quantity(id), { quantity }, report)
  const recall = (id: string) => send(routes.checkout.recall(id), {}, report)
  const move = (step: number) => {
    const next = lines[lines.findIndex((line) => line.id === current?.id) + step]
    if (next) setPicked(next.id)
  }
  const focus = (id: string) => (document.getElementById(id) as HTMLInputElement | null)?.select()
  // On a narrow window the payment form lives in the sheet, so its keys open that first.
  const pay = (act: (form: HTMLFormElement) => void) => {
    if (finding === 'add') return
    const form = document.querySelector<HTMLFormElement>('#payment')
    if (form?.offsetParent) act(form)
    else if (basket.sellable) sheet.current?.showModal()
  }
  // Saying nothing would leave the cashier charging in cash what they meant to take another way.
  const choose = (next: Method) => () => {
    if (finding === 'add') return
    if (methods.includes(next)) setMethod(next)
    else setProblem(CANNOT[next] ?? '')
  }
  const openHeld = () => {
    if (lines.length > 0) setProblem('Hold this sale (F6) or finish it before opening another.')
    else if (held[0] && held.length === 1) recall(held[0].id)
    else document.querySelector<HTMLElement>('#held button')?.focus()
  }

  const keys = {
    F2: () => scan.current?.select(),
    F4: () => current && focus(`quantity-${current.id}`),
    // As on the till: F5 goes to the money first, and only pressed there does it charge.
    F5: () =>
      pay((form) => {
        const money = form.querySelector<HTMLInputElement>('input:not([type=radio])')
        if (!money || form.contains(document.activeElement)) form.requestSubmit()
        else money.select()
      }),
    F6: () => hold.current?.click(),
    F7: openHeld,
    'Alt+1': choose('cash'),
    'Alt+2': choose('momo'),
    'Alt+3': choose('card'),
    'Alt+5': choose('credit'),
    'Alt+6': choose('loyalty'),
    'Alt+U': () => (customer ? undefined : pay(() => setFinding('find'))),
    ArrowUp: () => move(-1),
    ArrowDown: () => move(1),
    Delete: () => current && remove(current.id),
  }
  const side = (id: string) => (
    <div className="flex min-h-full flex-col">
      <BasketCustomer
        {...{ customer, people, who, may, finding }}
        onFinding={setFinding}
        onAttach={(customerId) => send(routes.checkout.customer(), { customerId }, report)}
      />
      <Payment
        // Each part payment starts the next with an empty form.
        key={`${basket.id}-${basket.tenders.length}-${customer?.id}`}
        {...{ id, basket, method, methods }}
        busy={busy}
        paused={finding === 'add'}
        onMethod={setMethod}
        onUndo={(tender) => send(routes.checkout.tenders.remove(tender), {}, report)}
      />
    </div>
  )
  return (
    <Shell
      ref={shortcuts(keys, () => scan.current?.focus())}
      aside={
        <span className="hidden truncate text-sm text-quiet xl:inline">
          {register.name}, {register.branch}
        </span>
      }
    >
      <Head title="Checkout" />
      <div className="grid h-full grid-rows-[minmax(0,1fr)_auto] lg:grid-cols-[minmax(0,1fr)_25rem] lg:grid-rows-1">
        <section aria-label="Basket" className="flex min-h-0 flex-col">
          <ScanBox ref={scan} {...{ matches, find, busy, problem }} onAdd={add} onEdit={() => setProblem('')} />
          {lines.length === 0 ? (
            <HeldSales held={held} onRecall={recall} />
          ) : (
            <>
              <BasketLines lines={lines} current={current?.id} onPick={setPicked} onChange={change} onRemove={remove} />
              <BasketFooter
                hold={hold}
                onHold={(name) => send(routes.checkout.hold(), { name }, report)}
                onClear={() => send(routes.checkout.lines.clear(), {}, report)}
              />
            </>
          )}
        </section>
        <aside aria-label="Payment" className="hidden min-h-0 overflow-y-auto border-l border-line bg-surface lg:block">
          {side('payment')}
        </aside>
        <div className="border-t border-line bg-surface p-3 lg:hidden">
          <Button
            look="primary"
            className="h-14 w-full justify-between text-lg"
            disabled={!basket.sellable}
            onClick={() => sheet.current?.showModal()}
          >
            <span>Take payment</span>
            <span className="num font-semibold">{cedis(basket.left)}</span>
          </Button>
          <dialog
            ref={sheet}
            aria-label="Payment"
            className="m-0 mt-auto max-h-[92dvh] w-full max-w-none overflow-y-auto rounded-t-2xl bg-surface text-ink sm:mx-auto sm:mb-auto sm:max-w-md sm:rounded-2xl"
          >
            {side('sheet')}
            <div className="px-4 pb-4">
              <Button look="quiet" className="w-full" onClick={() => sheet.current?.close()}>
                Back to the basket
              </Button>
            </div>
          </dialog>
        </div>
      </div>
    </Shell>
  )
}
