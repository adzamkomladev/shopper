import { router } from '@inertiajs/react'
import { routes } from '../../types/routes'
import type { BasketView, CheckoutRights } from '../../types/inertia'
import type { Method } from '../components/payment-fields'

const CANNOT: Partial<Record<Method, string>> = {
  momo: 'MoMo is not set up at this register.',
  credit: 'Add a customer with credit left to sell on account.',
  loyalty: 'Add a customer with points to pay with points.',
}

export function availableMethods(basket: BasketView, may: CheckoutRights) {
  const customer = basket.customer
  const methods: Method[] = ['cash', ...(may.momo ? (['momo'] as const) : []), 'card']
  const used = (kind: Method) => basket.tenders.some((tender) => tender.kind === kind)
  if (customer?.available && !used('credit')) methods.push('credit')
  if (customer?.usablePoints && !used('loyalty')) methods.push('loyalty')
  return { methods, used }
}

function unavailable(next: Method, used: boolean) {
  return used ? 'Remove the existing payment to change it.' : (CANNOT[next] ?? '')
}

type Keys = ReturnType<typeof availableMethods> & {
  account: string | null | undefined
  wide: boolean
  openSheet: () => void
  paused: boolean
  sellable: boolean
  setMethod: (method: Method) => void
  setProblem: (problem: string) => void
}
export function usePaymentKeys({
  account,
  wide,
  openSheet,
  paused,
  sellable,
  methods,
  used,
  setMethod,
  setProblem,
}: Keys) {
  // On a narrow window the payment form lives in the sheet, so its keys open that first.
  const pay = (act: (form: HTMLFormElement) => void) => {
    if (paused) return
    const form = document.querySelector<HTMLFormElement>('#payment')
    if (wide && form) act(form)
    else if (!wide && sellable) openSheet()
  }
  // Saying nothing would leave the cashier charging in cash what they meant to take another way.
  const choose = (next: Method) => () => {
    if (paused) return
    if (methods.includes(next)) setMethod(next)
    else setProblem(unavailable(next, used(next)))
  }
  return {
    // As on the till: F5 goes to the money first, and only pressed there does it charge.
    F5: () =>
      pay((form) => {
        const money = form.querySelector<HTMLInputElement>('input:not([type=radio])')
        if (!money || form.contains(document.activeElement)) form.requestSubmit()
        else money.select()
      }),
    ...(account !== undefined && {
      'Alt+A': () => {
        if (!paused) router.get(routes.customers.url(), account ? { customer: account, action: 'pay' } : {})
      },
    }),
    'Alt+1': choose('cash'),
    'Alt+2': choose('momo'),
    'Alt+3': choose('card'),
    'Alt+5': choose('credit'),
    'Alt+6': choose('loyalty'),
    'Ctrl+Enter': () => pay((form) => form.querySelector<HTMLInputElement>('input:not([type=radio])')?.select()),
  }
}
