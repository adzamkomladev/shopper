import { SignInForm } from '@shopper/v2-webui/components/signin'
import type { SignInPage } from '../../types/inertia'
import { routes } from '../../types/routes'

export default function SignIn({ shop, hosted, signup }: SignInPage) {
  return (
    <SignInForm
      shop={shop}
      hosted={hosted}
      submit={routes.signIn.store.url()}
      signup={signup ? routes.signup.url() : undefined}
    />
  )
}
