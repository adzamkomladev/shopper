import { amount } from '@shopper/v2-webui/lib/format'

/** A large amount, drawn as the till draws it: a quiet sign, then the figure someone has to read across a counter. */
export function Total({ value, className = 'text-5xl' }: { value: number; className?: string }) {
  return (
    <span className={`num leading-tight font-semibold tracking-tight ${className}`}>
      <span className="text-[0.62em] font-medium tracking-normal text-quiet">GH₵</span> {amount(value)}
    </span>
  )
}
