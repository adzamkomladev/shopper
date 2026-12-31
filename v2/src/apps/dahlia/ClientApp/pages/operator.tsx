import { Head, Link, router, usePage } from '@inertiajs/react'
import { Search } from 'lucide-react'
import { Button, Key } from '@shopper/v2-webui/components/controls'
import { Directory, checks } from '../components/operator/directory'
import { Work } from '../components/operator/work'
import { shortcuts } from '@shopper/v2-webui/lib/shortcuts'
import { routes } from '../../types/routes'
import type { OperatorPage } from '../../types/inertia'

export default function Operator({ directory, file, search, mayUpdate, mayReview, mayRead }: OperatorPage) {
  const { viewer, errors } = usePage().props
  const title =
    file?.shop.name ??
    (directory?.view === 'shops'
      ? 'Shops'
      : directory?.view === 'relays'
        ? 'Box relays'
        : `Business verification · ${checks.find(([id]) => id === directory?.view)?.[1] ?? 'Reviews'}`)
  return (
    <main
      className="min-h-dvh bg-sunk"
      ref={shortcuts({
        '/': () => document.getElementById('find-shop')?.focus(),
        ...(file && {
          Escape: () => {
            if (document.activeElement?.matches('input, textarea, select')) return
            if (!document.querySelector('[data-dirty=true]')) router.visit(routes.platform.url())
          },
        }),
      })}
    >
      <Head title={title} />
      <header className="border-b border-line bg-surface">
        <div className="mx-auto flex h-16 max-w-5xl items-center gap-4 px-4 sm:px-6">
          <Link className="flex min-h-11 items-center gap-2 font-semibold" href={routes.platform.url()}>
            <img src="/icon.svg" alt="" className="size-8 rounded-lg" />
            Shopper operations
          </Link>
          <span className="ml-auto hidden text-sm text-quiet sm:block">{viewer.name}</span>
          <Button className="max-sm:ml-auto" look="quiet" onClick={() => router.post(routes.signOut.url())}>
            Sign out
          </Button>
        </div>
      </header>
      <div className="mx-auto grid max-w-5xl gap-5 p-4 sm:p-6">
        {file && (
          <Link className="flex min-h-11 items-center gap-2 font-medium text-brand" href={routes.platform.url()}>
            ← Back to operations <Key>Esc</Key>
          </Link>
        )}
        <div className="flex flex-wrap items-center justify-between gap-4">
          <h1 className="min-w-0 text-3xl font-semibold tracking-tight wrap-anywhere">{title}</h1>
          {!file && (
            <form
              className="flex min-w-0 gap-2"
              role="search"
              onSubmit={(event) => {
                event.preventDefault()
                const query = new FormData(event.currentTarget).get('q')
                if (typeof query === 'string') router.get(routes.platform.url(), { q: query, view: directory?.view })
              }}
            >
              <input
                id="find-shop"
                name="q"
                aria-label="Search shops"
                type="search"
                defaultValue={search}
                placeholder="Shop name or code"
                className="h-11 min-w-0 rounded-lg border border-field bg-surface px-3"
              />
              <Button type="submit" aria-label="Search">
                <Search size={18} />
              </Button>
            </form>
          )}
        </div>
        {errors['form'] && (
          <p role="alert" className="font-medium text-danger">
            {errors['form']}
          </p>
        )}
        {file && <Work key={file.shop.slug} file={file} update={mayUpdate && mayRead} read={mayRead} />}
        {directory && <Directory {...{ directory, search, mayReview, mayRead }} />}
      </div>
    </main>
  )
}
