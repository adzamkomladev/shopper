import { Head, router } from '@inertiajs/react'
import { useState, useSyncExternalStore } from 'react'
import { shortcuts } from '@shopper/v2-webui/lib/shortcuts'
import { Button } from '@shopper/v2-webui/components/controls'
import { Shell } from './shell'

// A tab remembers only the sale reference. No customer, PIN, amount or payment instruction is stored here.
const key = 'shopper.pendingCharge'
let interrupted = sessionStorage.getItem(key)
const changes = new EventTarget()
function subscribe(refresh: () => void) {
  changes.addEventListener('change', refresh)
  return () => changes.removeEventListener('change', refresh)
}

export function useInterrupted() {
  return useSyncExternalStore(subscribe, () => interrupted)
}

function resolved() {
  sessionStorage.removeItem(key)
  interrupted = null
  changes.dispatchEvent(new Event('change'))
}

export function guardCharge(id: string) {
  function lost() {
    interrupted = id
    changes.dispatchEvent(new Event('change'))
    return false as const
  }
  return {
    onStart: () => sessionStorage.setItem(key, id),
    onSuccess: ({ url }: { url: string }) => {
      if (url === `/sales/${id}` || url.split('?')[0] === '/checkout') resolved()
      else lost()
    },
    onError: resolved,
    onNetworkError: lost,
    onHttpException: lost,
    onCancel: lost,
  }
}

export function Interrupted({ id }: { id: string }) {
  const [busy, checking] = useState(false)
  const [problem, failed] = useState('')
  const check = () => {
    if (busy) return
    checking(true)
    const unavailable = () => {
      failed('No answer yet. Check the shop network and try again.')
      return false as const
    }
    router.get(
      `/checkout/charges/${encodeURIComponent(id)}`,
      {},
      {
        replace: true,
        onSuccess: ({ url }) => {
          if (url === `/sales/${id}` || url.split('?')[0] === '/checkout') resolved()
        },
        onNetworkError: unavailable,
        onHttpException: (response) => {
          if (response.status !== 403) return unavailable()
          failed('You no longer have permission to sell. Ask a manager to check this payment.')
          return false
        },
        onFinish: () => checking(false),
      },
    )
  }
  return (
    <Shell at="/checkout" ref={shortcuts({ Enter: check })}>
      <Head title="Check payment" />
      <div className="grid h-full place-items-center overflow-y-auto p-6">
        <section className="grid w-full max-w-md gap-5 rounded-2xl border border-line bg-surface p-6">
          <h1 className="text-2xl font-semibold">Payment needs checking</h1>
          <p>
            Wait before taking any more money. Reconnect to the shop server to see the receipt or return to the basket.
          </p>
          <p className="text-quiet">Sale reference · {id.slice(-8).toUpperCase()}</p>
          {problem && (
            <p role="alert" className="text-danger">
              {problem}
            </p>
          )}
          <Button autoFocus busy={busy} onClick={check} keys="Enter" look="primary" className="h-14">
            {busy ? 'Checking…' : 'Check payment'}
          </Button>
        </section>
      </div>
    </Shell>
  )
}
