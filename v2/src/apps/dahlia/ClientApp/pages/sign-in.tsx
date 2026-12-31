import { SignInForm } from '@shopper/v2-webui/components/signin'
import type { SignInPage } from '../../types/inertia'
import { routes } from '../../types/routes'

export default function SignIn({ hosted }: SignInPage) {
  return <SignInForm shop="Shopper operations" hosted={hosted} submit={routes.signIn.store.url()} />
}
