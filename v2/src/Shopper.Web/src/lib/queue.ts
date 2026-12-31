import { router } from '@inertiajs/react'
import { useRef, useState } from 'react'

type Change = { url: string; method: 'post' | 'put' | 'patch' | 'delete' }
type Outcome = { onError?: (problem: string) => void; onSuccess?: (touched?: string) => void }

/**
 * Sends basket changes one after another. A scanner is faster than the network, and Inertia drops a visit when the
 * next one starts, which would lose a scan.
 */
export function useQueue() {
  const last = useRef(Promise.resolve())
  const [waiting, setWaiting] = useState(0)

  const send = (change: Change, data: Record<string, string | null> = {}, outcome: Outcome = {}) => {
    setWaiting((count) => count + 1)
    last.current = last.current.then(
      () =>
        new Promise<void>((done) => {
          router.visit(change.url, {
            method: change.method,
            data,
            only: ['basket', 'held'],
            async: true,
            preserveScroll: true,
            preserveState: true,
            showProgress: false,
            onError: (errors) => outcome.onError?.(errors['form'] ?? 'That did not work. Try again.'),
            onSuccess: (page) => {
              const touched = page.flash['touched']
              outcome.onSuccess?.(typeof touched === 'string' ? touched : undefined)
            },
            onNetworkError: () => outcome.onError?.('The server did not answer. Check the connection, then try again.'),
            onFinish: () => {
              setWaiting((count) => count - 1)
              done()
            },
          })
        }),
    )
  }
  return { send, busy: waiting > 0 }
}
