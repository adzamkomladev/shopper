import { useForm, usePage } from '@inertiajs/react'
import { routes } from '../../types/routes'
import type { BranchChoice } from '../../types/inertia'
import { Button, Field } from '@shopper/v2-webui/components/controls'

/** A browser sells only after someone allowed to add registers says it may. */
export function RegisterSetup({ branches }: { branches: BranchChoice[] }) {
  const { viewer } = usePage().props
  const form = useForm({ name: '', branchId: branches[0]?.id ?? '' })
  const problem = (form.errors as Record<string, string>)['form']
  if (!viewer.mayEnroll || branches.length === 0)
    return (
      <Middle title="This browser is not a register yet">
        <p className="text-quiet">
          Ask a manager to sign in here once and set it up. After that, anyone who sells can use it.
        </p>
      </Middle>
    )
  return (
    <Middle title="Use this browser as a register">
      <p className="text-quiet">
        It gets its own receipt numbers and its own line in the sales report, like any till. It needs a connection to
        sell.
      </p>
      <form
        className="grid gap-5"
        onSubmit={(event) => {
          event.preventDefault()
          form.post(routes.checkout.register.url())
        }}
      >
        <Field
          label="Name"
          autoFocus
          required
          maxLength={60}
          placeholder="Front counter"
          problem={problem}
          value={form.data.name}
          onChange={(event) => form.setData('name', event.target.value)}
        />
        {branches.length > 1 && (
          <label className="grid gap-1.5 text-sm font-medium">
            Branch
            <select
              value={form.data.branchId}
              onChange={(event) => form.setData('branchId', event.target.value)}
              className="h-11 rounded-lg border border-field bg-surface px-3 text-base font-normal"
            >
              {branches.map((branch) => (
                <option key={branch.id} value={branch.id}>
                  {branch.name}
                </option>
              ))}
            </select>
          </label>
        )}
        <Button type="submit" look="primary" busy={form.processing} className="h-12">
          Start selling{branches.length === 1 && ` at ${branches[0]?.name}`}
        </Button>
      </form>
    </Middle>
  )
}

function Middle({ title, children }: { title: string; children: React.ReactNode }) {
  return (
    <div className="grid h-full place-items-center overflow-y-auto p-6">
      <div className="grid w-full max-w-md gap-4">
        <h1 className="text-2xl font-semibold tracking-tight text-balance">{title}</h1>
        {children}
      </div>
    </div>
  )
}
