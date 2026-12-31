import { Head } from '@inertiajs/react'
import { useRef, useState } from 'react'
import { BasketCustomer, type Finding } from '../components/buyer'
import { BasketFooter } from '../components/basket-footer'
import { BasketLines } from '../components/basket-lines'
import { PaymentSheet } from '../components/sheet'
import { HeldSales } from '../components/held-sales'
import { Interrupted, useInterrupted } from '../components/interrupted'
import { LinePrice } from '../components/pricing'
import { Payment } from '../components/payment'
import type { Method } from '../components/payment-fields'
import { RegisterSetup } from '../components/register-setup'
import { ScanBox } from '../components/scan-box'
import { Shell } from '../components/shell'
import { availableMethods, usePaymentKeys } from '../lib/methods'
import { useWide } from '../lib/layout'
import { useQueue } from '../lib/queue'
import { shortcuts } from '@shopper/v2-webui/lib/shortcuts'
import { routes } from '../../types/routes'
import type { BasketView, CheckoutPage, RegisterView } from '../../types/inertia'

export default function Checkout({ register, basket, ...page }: CheckoutPage) {
  const pending = useInterrupted()
  if (pending && register) return <Interrupted id={pending} />
  if (register && basket) return <Selling {...page} register={register} basket={basket} />
  return (
    <Shell>
      <Head title="Checkout" />
      <RegisterSetup branches={page.branches} />
    </Shell>
  )
}

type SellingProps = Omit<CheckoutPage, 'register' | 'basket'> & { register: RegisterView; basket: BasketView }

function Selling({ register, basket, matches = [], find, people = [], who, held = [], may }: SellingProps) {
  const wide = useWide()
  const { send, busy } = useQueue()
  const [pricing, setPricing] = useState<React.ComponentProps<typeof LinePrice> | null>(null)
  const [picked, setPicked] = useState<string | null>(null)
  const [problem, setProblem] = useState('')
  const [wanted, setMethod] = useState<Method>('cash')
  const [finding, setFinding] = useState<Finding>(null)
  const scan = useRef<HTMLInputElement>(null)
  const sheet = useRef<HTMLDialogElement>(null)
  const hold = useRef<HTMLButtonElement>(null)
  const { lines, customer } = basket
  const current = lines.find((line) => line.id === picked) ?? lines.at(-1)
  const report = { onError: setProblem, onSuccess: () => setProblem('') }
  const { methods, used } = availableMethods(basket, may)
  // A customer taken off the sale takes their account and points with them.
  const method = methods.includes(wanted) ? wanted : 'cash'

  const reset = {
    ...report,
    onSuccess: () => {
      setFinding(null)
      setProblem('')
      setPicked(null)
      setMethod('cash')
    },
  }
  const added = (touched?: string) => {
    setProblem('')
    setPicked(touched ?? null)
  }
  const add = (code: string) => send(routes.checkout.lines.add(), { code }, { ...report, onSuccess: added })
  const remove = (id: string) => send(routes.checkout.lines.remove(id), {}, lines.length === 1 ? reset : report)
  const change = (id: string, quantity: string) => send(routes.checkout.lines.quantity(id), { quantity }, report)
  const recall = (id: string) => send(routes.checkout.recall(id), {}, reset)
  const move = (step: number) => {
    const next = lines[lines.findIndex((line) => line.id === current?.id) + step]
    if (next) setPicked(next.id)
  }
  const focus = (id: string) => (document.getElementById(id) as HTMLInputElement | null)?.select()
  const openHeld = () => {
    if (lines.length > 0) setProblem('Hold this sale (F6) or finish it before opening another.')
    else if (held[0] && held.length === 1) recall(held[0].id)
    else document.querySelector<HTMLElement>('#held button')?.focus()
  }

  const price = (discount: boolean) => {
    if (!current || busy || (discount && !may.discount)) return
    setPricing({
      basket,
      line: current,
      may,
      discount,
      onClose: () => {
        setPricing(null)
        scan.current?.focus()
      },
    })
  }
  const goToLine = () => current && focus(`quantity-${current.id}`)
  const paused = finding !== null && finding !== 'find'
  const buyer = (mode: Finding) => {
    if (!may.findCustomers || paused) return
    if (!wide) sheet.current?.showModal()
    setFinding(mode)
  }
  const keys = {
    F3: goToLine,
    'Alt+C': goToLine,
    'Alt+O': () => price(false),
    'Alt+D': () => price(true),
    F11: () => {
      const button = document.getElementById('empty-basket')
      button?.focus()
      button?.click()
    },
    F2: () => scan.current?.select(),
    F4: goToLine,
    F6: () => hold.current?.click(),
    F7: openHeld,
    ...usePaymentKeys({
      account: may.findCustomers ? (customer?.id ?? null) : undefined,
      wide,
      openSheet: () => sheet.current?.showModal(),
      paused,
      sellable: basket.sellable,
      methods,
      used,
      setMethod,
      setProblem,
    }),
    'Alt+U': () => !customer && buyer('find'),
    'Alt+I': () => (!customer || customer.editable) && buyer(customer ? 'tax' : 'invoice'),
    'Alt+E': () => customer?.editable && buyer('edit'),
    'Alt+R': () => !paused && customer && send(routes.checkout.customer(), { customerId: null }, report),
    ArrowUp: () => move(-1),
    ArrowDown: () => move(1),
    Delete: () => current && remove(current.id),
  }
  const side = (id: string) => (
    <div className="flex min-h-full flex-col">
      {!wide && problem && (
        <p role="alert" className="px-4 pt-3 text-danger">
          {problem}
        </p>
      )}
      <BasketCustomer
        {...{ customer, people, who, may, finding }}
        onFinding={setFinding}
        onAttach={(customerId) => send(routes.checkout.customer(), { customerId }, report)}
      />
      <Payment
        // Each part payment starts the next with an empty form.
        key={lines.length === 0 ? 'empty' : `${basket.id}-${basket.tenders.length}-${customer?.id}`}
        {...{ id, basket, method, methods }}
        busy={busy}
        paused={paused}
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
      {pricing && <LinePrice {...pricing} />}
      <div className="grid h-full grid-rows-[minmax(0,1fr)_auto] lg:grid-cols-[minmax(0,1fr)_25rem] lg:grid-rows-1">
        <section aria-label="Basket" className="flex min-h-0 flex-col">
          <ScanBox ref={scan} {...{ matches, find, busy, problem }} onAdd={add} onEdit={() => setProblem('')} />
          {lines.length === 0 ? (
            <HeldSales held={held} onRecall={recall} />
          ) : (
            <>
              <BasketLines lines={lines} current={current?.id} onPick={setPicked} onChange={change} onRemove={remove} />
              <BasketFooter
                discount={may.discount}
                onPrice={price}
                hold={hold}
                onHold={(name) => send(routes.checkout.hold(), { name }, reset)}
                onClear={() => send(routes.checkout.lines.clear(), {}, reset)}
              />
            </>
          )}
        </section>
        {wide ? (
          <aside aria-label="Payment" className="min-h-0 overflow-y-auto border-l border-line bg-surface">
            {side('payment')}
          </aside>
        ) : (
          <PaymentSheet sheet={sheet} basket={basket}>
            {side('sheet')}
          </PaymentSheet>
        )}
      </div>
    </Shell>
  )
}
