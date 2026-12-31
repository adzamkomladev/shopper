import { Link } from '@inertiajs/react'
import { Welcome } from '../../components/welcome'
import { routes } from '../../../types/routes'

export default function Sent() {
  return (
    <Welcome title="Check your email">
      <p>Open your private link within 24 hours to choose a password and finish setting up your shop.</p>
      <p className="text-quiet">
        If it hasn’t arrived, check your spam folder or try again with the correct email address.
      </p>
      <Link href={routes.signup.url()} className="flex min-h-11 items-center font-medium text-brand">
        Try again
      </Link>
    </Welcome>
  )
}
