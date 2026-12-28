import { Head } from '@inertiajs/react'
import { useRef, useState } from 'react'
import { BasketLines } from '../components/basket-lines'
import { Button } from '../components/controls'
import { Payment } from '../components/payment'
import { RegisterSetup } from '../components/register-setup'
import { ScanBox } from '../components/scan-box'
import { Shell } from '../components/shell'
import { amount } from '../lib/format'
import { useQueue } from '../lib/queue'
import { shortcuts } from '../lib/shortcuts'
import { routes } from '../../types/routes'
import type { BasketView, CheckoutPage, ProductRow, RegisterView } from '../../types/inertia'

export default function Checkout({ register, branches, basket, matches = [], find }: CheckoutPage) {
  if (!register || !basket)
    return (
      <Shell>
        <Head title="Checkout" />
        <RegisterSetup branches={branches} />
      </Shell>
    )
  return <Selling register={register} basket={basket} matches={matches} find={find} />
}

type SellingProps = { register: RegisterView; basket: BasketView; matches: ProductRow[]; find: string }

function Selling({ register, basket, matches, find }: SellingProps) {
  const { send, busy } = useQueue()
  const [picked, setPicked] = useState<string | null>(null)
  const [problem, setProblem] = useState('')
  const scan = useRef<HTMLInputElement>(null)
  const sheet = useRef<HTMLDialogElement>(null)
  const { lines } = basket
  // The last line is the one just scanned, so it is the one the keys act on until another is chosen.
  const current = lines.find((line) => line.id === picked) ?? lines.at(-1)
  const report = { onError: setProblem, onSuccess: () => setProblem('') }

  const add = (code: string) => {
    setPicked(null)
    send(routes.checkout.lines.add(), { code }, report)
  }
  const remove = (id: string) => send(routes.checkout.lines.remove(id), {}, report)
  const change = (id: string, quantity: string) => send(routes.checkout.lines.quantity(id), { quantity }, report)
  const move = (step: number) => {
    const next = lines[lines.findIndex((line) => line.id === current?.id) + step]
    if (next) setPicked(next.id)
  }
  const focus = (id: string) => (document.getElementById(id) as HTMLInputElement | null)?.select()
  // On a narrow window the payment form lives in the sheet, so its keys open that first.
  const pay = (act: (form: HTMLFormElement) => void) => {
    const form = document.querySelector<HTMLFormElement>('#payment')
    if (form?.offsetParent) act(form)
    else if (basket.sellable) sheet.current?.showModal()
  }

  const keys = {
    F2: () => scan.current?.select(),
    F4: () => current && focus(`quantity-${current.id}`),
    // As on the till: F5 goes to the money first, and only pressed there does it charge.
    F5: () =>
      pay((form) => {
        if (form.contains(document.activeElement)) form.requestSubmit()
        else form.querySelector<HTMLInputElement>('input:not([type=radio])')?.select()
      }),
    ArrowUp: () => move(-1),
    ArrowDown: () => move(1),
    Delete: () => current && remove(current.id),
  }
  return (
    <Shell
      ref={shortcuts(keys, () => scan.current?.focus())}
      aside={
        <span className="hidden truncate text-sm text-quiet lg:inline">
          {register.name}, {register.branch}
        </span>
      }
    >
      <Head title="Checkout" />
      <div className="grid h-full grid-rows-[minmax(0,1fr)_auto] lg:grid-cols-[minmax(0,1fr)_25rem] lg:grid-rows-1">
        <section aria-label="Basket" className="flex min-h-0 flex-col">
          <ScanBox
            ref={scan}
            matches={matches}
            find={find}
            busy={busy}
            problem={problem}
            onAdd={add}
            onEdit={() => setProblem('')}
          />
          <BasketLines lines={lines} current={current?.id} onPick={setPicked} onChange={change} onRemove={remove} />
          {lines.length > 0 && (
            <footer className="flex items-center justify-between gap-4 border-t border-line px-4 py-2 lg:px-6">
              <Hints />
              <ClearBasket onClear={() => send(routes.checkout.lines.clear(), {}, report)} />
            </footer>
          )}
        </section>
        <aside aria-label="Payment" className="hidden min-h-0 overflow-y-auto border-l border-line bg-surface lg:block">
          <Payment key={basket.id} id="payment" basket={basket} waiting={busy} />
        </aside>
        <div className="border-t border-line bg-surface p-3 lg:hidden">
          <Button
            look="primary"
            className="h-14 w-full justify-between text-lg"
            disabled={!basket.sellable}
            onClick={() => sheet.current?.showModal()}
          >
            <span>Take payment</span>
            <span className="num font-semibold">{amount(basket.cashDue)}</span>
          </Button>
          <dialog
            ref={sheet}
            aria-label="Payment"
            className="m-0 mt-auto max-h-[92dvh] w-full max-w-none overflow-y-auto rounded-t-2xl bg-surface text-ink sm:mx-auto sm:mb-auto sm:max-w-md sm:rounded-2xl"
          >
            <Payment key={basket.id} id="sheet" basket={basket} waiting={busy} />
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

const HINTS = [
  ['F2', 'scan'],
  ['↑ ↓', 'choose line'],
  ['F4', 'quantity'],
  ['Del', 'remove'],
  ['F5', 'charge'],
] as const

function Hints() {
  return (
    <p className="hidden gap-4 text-sm text-quiet lg:flex">
      {HINTS.map(([key, does]) => (
        <span key={key}>
          <kbd className="font-sans font-medium text-ink">{key}</kbd> {does}
        </span>
      ))}
    </p>
  )
}

/** Asks once in place: a second press on the same button empties the basket. */
function ClearBasket({ onClear }: { onClear: () => void }) {
  const [asked, setAsked] = useState(false)
  return (
    <Button
      look={asked ? 'danger' : 'quiet'}
      className="ml-auto"
      onBlur={() => setAsked(false)}
      onClick={() => {
        if (asked) onClear()
        setAsked(!asked)
      }}
    >
      {asked ? 'Press again to empty it' : 'Empty basket'}
    </Button>
  )
}
