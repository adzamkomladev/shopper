import { Head, Link } from '@inertiajs/react'
import { routes } from '../../types/routes'

const words: Record<number, [title: string, help: string]> = {
  403: [
    'You cannot open this page',
    'Your account needs permission to open this page. Contact Shopper support for access.',
  ],
  404: ['There is nothing at this address', 'The link may be old. Start again from the main page.'],
  429: ['Too many people are signing in at once', 'Wait a few seconds, then try again.'],
}

export default function ErrorPage({ status }: { status: number }) {
  const [title, help] = words[status] ?? [
    'Something went wrong on our side',
    'Nothing was saved. Try again in a moment.',
  ]
  return (
    <main className="mx-auto grid min-h-dvh max-w-md content-center gap-3 p-6">
      <Head title={title} />
      <h1 className="text-2xl font-semibold tracking-tight text-balance">{title}</h1>
      <p className="text-quiet">{help}</p>
      <Link
        href={routes.home.url()}
        className="mt-3 inline-flex min-h-11 w-fit items-center rounded-lg bg-brand px-4 font-medium text-on-brand"
      >
        Back to operations
      </Link>
    </main>
  )
}
