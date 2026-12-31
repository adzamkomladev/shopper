import { Head, Link } from '@inertiajs/react'
import { routes } from '../../types/routes'

const words: Record<number, [title: string, help: string]> = {
  403: ['You cannot open this page', 'It needs another role, or work at another branch. A manager can change both.'],
  404: ['There is nothing at this address', 'The link may be old. Start again from the main page.'],
  429: ['Too many people are signing in at once', 'Wait a few seconds, then try again.'],
}

const invitationWords: typeof words = {
  ...words,
  404: [
    'This invitation cannot be opened',
    'It may have been used, cancelled or expired. If you have already joined, sign in. Otherwise ask the shop for a new one.',
  ],
}

export default function ErrorPage({ status }: { status: number }) {
  const invited = /invitation/.test(window.location.pathname)
  const [title, help] = (invited ? invitationWords : words)[status] ?? [
    'Something went wrong on our side',
    'Nothing was saved. Try again in a moment.',
  ]
  return (
    <main className="mx-auto grid min-h-dvh max-w-md content-center gap-3 p-6">
      <Head title={title} />
      <h1 className="text-2xl font-semibold tracking-tight text-balance">{title}</h1>
      <p className="text-quiet">{help}</p>
      <Link
        href={invited ? routes.signIn.url() : routes.home.url()}
        className="mt-3 inline-flex min-h-11 w-fit items-center rounded-lg bg-brand px-4 font-medium text-on-brand"
      >
        {invited ? 'Go to sign in' : 'Go to the main page'}
      </Link>
    </main>
  )
}
