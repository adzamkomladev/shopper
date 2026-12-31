import { Head, Link, usePage } from '@inertiajs/react'
import { routes } from '../../types/routes'

const words: Record<number, [title: string, help: string]> = {
  404: ['There is nothing at this address', 'The link may be old or incomplete. Check it, or start again.'],
  429: ['Too many orders at once', 'Wait a minute, then place your order again. Your basket is kept.'],
}

export default function ErrorPage({ status }: { status: number }) {
  const shop = /^(\/shop\/[^/?]+)\/[^/?]/.exec(usePage().url)?.[1]
  const [title, help] = words[status] ?? ['Something went wrong on our side', 'Try again in a moment.']
  return (
    <main className="mx-auto grid min-h-dvh max-w-md content-center gap-3 p-6">
      <Head title={title} />
      <h1 className="text-2xl font-semibold tracking-tight text-balance">{title}</h1>
      <p className="text-quiet">{help}</p>
      <Link
        href={shop ?? routes.home.url()}
        className="mt-3 inline-flex min-h-11 w-fit items-center rounded-lg bg-brand px-4 font-medium text-on-brand"
      >
        {shop ? 'Go to the shop' : 'Back to Shopper'}
      </Link>
    </main>
  )
}
