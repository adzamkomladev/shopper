import { router } from '@inertiajs/react'

type Query = Record<string, string | undefined>

/** Changes what a page shows by changing its address, and fetches only the parts that depend on it. */
export function show(url: string, query: Query, only: string[], after?: () => void, failed?: () => false) {
  const filled = Object.fromEntries(Object.entries(query).filter(([, value]) => value !== undefined))
  router.get(url, filled as Record<string, string>, {
    only,
    replace: true,
    preserveState: true,
    preserveScroll: true,
    ...(after && { onSuccess: after }),
    ...(failed && { onNetworkError: failed, onHttpException: failed, onError: failed }),
  })
}
