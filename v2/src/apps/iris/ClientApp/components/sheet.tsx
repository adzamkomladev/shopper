import type { ReactNode, RefObject } from 'react'
import type { BasketView } from '../../types/inertia'
import { cedis } from '@shopper/v2-webui/lib/format'
import { Button } from '@shopper/v2-webui/components/controls'
import { paymentState } from './payment'

type Props = { sheet: RefObject<HTMLDialogElement | null>; basket: BasketView; children: ReactNode }

export function PaymentSheet({ sheet, basket, children }: Props) {
  const { settled, awaited } = paymentState(basket)
  return (
    <div className="border-t border-line bg-surface p-3">
      {!settled && basket.awaited > 0 && (
        <p className="mb-2 text-sm">Awaiting MoMo approval for {cedis(basket.awaited)}</p>
      )}
      <Button
        look="primary"
        className="h-14 w-full justify-between text-lg"
        disabled={!basket.sellable && !basket.overpaid}
        onClick={() => sheet.current?.showModal()}
      >
        <span>
          {basket.overpaid
            ? 'Review payments'
            : awaited
              ? 'View MoMo request'
              : settled
                ? 'Review paid sale'
                : 'Take payment'}
        </span>
        <span className="num font-semibold">
          {cedis(awaited ? basket.awaited : settled || basket.overpaid ? basket.total + basket.rounding : basket.left)}
        </span>
      </Button>
      <dialog
        ref={sheet}
        aria-label="Payment"
        className="m-0 mt-auto max-h-[92dvh] w-full max-w-none overflow-y-auto rounded-t-2xl bg-surface text-ink sm:mx-auto sm:mb-auto sm:max-w-md sm:rounded-2xl"
      >
        {children}
        <div className="px-4 pb-4">
          <Button look="quiet" className="w-full" onClick={() => sheet.current?.close()}>
            Back to the basket
          </Button>
        </div>
      </dialog>
    </div>
  )
}
