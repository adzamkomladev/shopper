import { useCallback, useState } from 'react'
import { Button } from '@shopper/v2-webui/components/controls'

declare global {
  interface Window {
    turnstile?: {
      render: (node: HTMLElement, options: Record<string, unknown>) => string
      remove: (id: string) => void
    }
  }
}

const src = 'https://challenges.cloudflare.com/turnstile/v0/api.js?render=explicit'

/** One token per submission. A failed form needs a fresh widget just as an expired token does. */
export function useChallenge(site: string | null, action: 'signin' | 'order') {
  const [token, setToken] = useState('')
  const [attempt, retry] = useState(0)
  const [failed, fail] = useState(false)
  const reset = () => {
    setToken('')
    fail(false)
    retry((n) => n + 1)
  }
  const mount = useCallback(
    (node: HTMLDivElement | null) => {
      if (!node || !site) return undefined
      let id: string | undefined
      const render = () => {
        id = window.turnstile?.render(node, {
          sitekey: site,
          action,
          size: 'flexible',
          callback: setToken,
          'expired-callback': () => setToken(''),
          'error-callback': () => {
            setToken('')
            fail(true)
          },
        })
      }
      const script = document.createElement('script')
      const unavailable = () => fail(true)
      if (window.turnstile) render()
      else {
        script.src = src
        script.addEventListener('load', render)
        script.addEventListener('error', unavailable)
        document.head.append(script)
      }
      return () => {
        script.removeEventListener('load', render)
        script.removeEventListener('error', unavailable)
        script.remove()
        if (id) window.turnstile?.remove(id)
      }
    },
    [site, action],
  )
  return {
    waiting: !!site && !token,
    options: site
      ? { headers: { 'X-Shopper-Challenge': token }, onError: reset, onNetworkError: reset, onHttpException: reset }
      : {},
    widget:
      site &&
      (failed ? (
        <div role="alert">
          Verification could not load.{' '}
          <Button type="button" onClick={reset}>
            Try again
          </Button>
        </div>
      ) : (
        <div key={attempt} ref={mount} className="min-h-16" />
      )),
  }
}
