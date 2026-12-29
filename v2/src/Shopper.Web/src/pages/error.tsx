import { Head, Link } from '@inertiajs/react'

const words: Record<number, [title: string, help: string]> = {
  403: ['You cannot open this page', 'It needs another role, or work at another branch. A manager can change both.'],
  404: ['There is nothing at this address', 'The link may be old. Start again from the main page.'],
  429: ['Too many people are signing in at once', 'Wait a few seconds, then try again.'],
}

/** A shopper has no main page to go to and no manager to ask, only the shop they were in. */
const publicWords: typeof words = {
  404: [
    'There is nothing at this address',
    'The link may be old or incomplete. Check it, or start again from the shop.',
  ],
  429: ['Too many orders at once', 'Wait a minute, then place your order again. Your basket is kept.'],
}

export default function ErrorPage({ status }: { status: number }) {
  const shop = /^\/shop\/[^/]+/.exec(window.location.pathname)?.[0]
  const [title, help] = (shop ? publicWords : words)[status] ?? [
    'Something went wrong on our side',
    'Nothing was saved. Try again in a moment.',
  ]
  return (
    <main className="mx-auto grid min-h-dvh max-w-md content-center gap-3 p-6">
      <Head title={title} />
      <h1 className="text-2xl font-semibold tracking-tight text-balance">{title}</h1>
      <p className="text-quiet">{help}</p>
      <Link
        href={shop ?? '/'}
        className="mt-3 inline-flex min-h-11 w-fit items-center rounded-lg bg-brand px-4 font-medium text-on-brand"
      >
        {shop ? 'Go to the shop' : 'Go to the main page'}
      </Link>
    </main>
  )
}
