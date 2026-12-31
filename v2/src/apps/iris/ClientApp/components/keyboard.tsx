import { router, usePage } from '@inertiajs/react'
import { CircleHelp } from 'lucide-react'
import { useRef } from 'react'
import { routes } from '../../types/routes'
import { shortcuts } from '@shopper/v2-webui/lib/shortcuts'
import { Button, Key } from '@shopper/v2-webui/components/controls'

/** Document shortcuts are active only while this signed-in shell is on screen. */
export function Keyboard() {
  const { viewer } = usePage().props
  const dialog = useRef<HTMLDialogElement>(null)
  const show = () => dialog.current?.showModal()
  const drawer = (id: string) => () => {
    const field = document.getElementById(id)
    if (field) {
      field.focus()
      return
    }
    router.visit(routes.shifts.url(), {
      onSuccess: () => {
        requestAnimationFrame(() => document.getElementById(id)?.focus())
      },
    })
  }
  const keys = {
    F1: show,
    'Ctrl+/': show,
    'Ctrl+Shift+L': () => router.post(routes.signOut.url()),
    // Some browsers keep Ctrl+1 for their own tabs, so Alt+M does the same.
    ...(viewer.mayManage && {
      'Ctrl+1': () => router.visit(routes.manage.url()),
      'Alt+M': () => router.visit(routes.manage.url()),
    }),
    ...(viewer.maySell && { 'Alt+S': () => router.visit(routes.checkout.url()) }),
    ...(viewer.mayRunShifts && {
      'Alt+H': () => router.visit(routes.shifts.url()),
      'Alt+K': drawer('drop'),
      'Alt+J': drawer('no_sale-reason'),
    }),
    ...(viewer.mayApprove && { 'Alt+B': () => router.visit(routes.approvals.url()) }),
    ...(viewer.mayReconcile && { 'Alt+Y': () => router.visit(routes.payments.url()) }),
    ...(viewer.maySeeSales && { 'Alt+P': () => router.visit(routes.sales.url()) }),
  }
  const hints = [
    ...(viewer.mayManage
      ? [
          ['Management', 'Ctrl+1 or Alt+M'],
          ['Search or refresh a management list', '/ or F8'],
          ['Management tasks, in order', 'Alt+1 to 9'],
          ['Previous or next page', '[ or ]'],
        ]
      : []),
    ...(viewer.maySell
      ? [
          ['Checkout', 'Alt+S'],
          ['Scan or search', 'F2'],
          ['Basket or quantity', 'F3 / F4'],
          ['Price or discount', 'Alt+O / Alt+D'],
          ['Hold or recall', 'F6 / F7'],
          ['Empty basket', 'F11 twice'],
          ['Customer or invoice', 'Alt+U / Alt+I'],
          ['Edit or remove customer', 'Alt+E / Alt+R'],
          ['Go to payment', 'Ctrl+Enter'],
          ['Cash, mobile money or card', 'Alt+1 / 2 / 3'],
          ['On account or points', 'Alt+5 / 6'],
          ['Charge from payment', 'F5'],
        ]
      : []),
    ...(viewer.mayRunShifts
      ? [
          ['Shift', 'Alt+H'],
          ['Cash drop or no sale', 'Alt+K / Alt+J'],
        ]
      : []),
    ...(viewer.maySeeCustomers ? [['Customer payment', 'Alt+A']] : []),
    ...(viewer.mayApprove ? [['Approvals', 'Alt+B']] : []),
    ...(viewer.mayReconcile ? [['Payments to check', 'Alt+Y']] : []),
    ...(viewer.mayRefund ? [['Remote return · switch or ask', 'Alt+R / Alt+A']] : []),
    ...(viewer.maySeeSales ? [['Sales', 'Alt+P']] : []),
    ['Sign out', 'Ctrl+Shift+L'],
  ]
  return (
    <div ref={shortcuts(keys, undefined, window)}>
      <button
        type="button"
        className="grid size-11 place-items-center rounded-lg text-quiet hover:bg-sunk hover:text-ink"
        onClick={show}
        aria-label="Keyboard shortcuts"
        title="Keyboard shortcuts (F1)"
      >
        <CircleHelp size={20} aria-hidden />
      </button>
      <dialog
        ref={dialog}
        aria-labelledby="shortcuts"
        className="m-auto max-h-[90dvh] w-[min(28rem,92vw)] overflow-y-auto rounded-xl border border-line bg-surface p-5 text-ink"
      >
        <h2 id="shortcuts" className="text-xl font-semibold">
          Keyboard shortcuts
        </h2>
        <dl className="my-4 divide-y divide-line">
          {hints.map(([action, key]) => (
            <div key={key} className="flex items-center justify-between gap-3 py-2">
              <dt>{action}</dt>
              <dd className="shrink-0">
                <Key>{key}</Key>
              </dd>
            </div>
          ))}
        </dl>
        <Button className="w-full" onClick={() => dialog.current?.close()} keys="Esc">
          Close help
        </Button>
      </dialog>
    </div>
  )
}
