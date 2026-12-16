import { useState } from "react";
import { AuthFrame } from "../../../components/auth/frame";
import { CheckEmail } from "../../../components/auth/signup/check/email";
import { SignupForm } from "../../../components/auth/signup/form";
import type { Started } from "../../../queries/auth/signup";
import type { SignupValues } from "../../../queries/auth/types";

export function SignupScreen() {
  // The resend capability lives in memory only: it is never written to the URL or to storage.
  const [registration, setRegistration] = useState<{
    started: Started;
    offer: SignupValues["offer"];
  } | null>(null);
  return (
    <AuthFrame>
      {registration ? (
        <CheckEmail {...registration} onChangeEmail={() => setRegistration(null)} />
      ) : (
        <SignupForm onStarted={(started, offer) => setRegistration({ started, offer })} />
      )}
    </AuthFrame>
  );
}
