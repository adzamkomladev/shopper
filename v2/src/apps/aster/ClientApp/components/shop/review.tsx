import { useForm } from '@inertiajs/react'
import { Star } from 'lucide-react'
import type { ShopOrderPage } from '../../../types/inertia'
import { routes } from '../../../types/routes'
import { Button, Field } from '@shopper/v2-webui/components/controls'

export function Review({ shop, order, id, secret, review }: ShopOrderPage) {
  const form = useForm({ key: secret, review, rating: 0, comment: '' })
  if (order.reviewed) return <p role="status">Thank you for reviewing this order.</p>
  if (!order.reviewable) return null
  return (
    <form
      className="grid gap-3 border-t border-line pt-4"
      onSubmit={(event) => {
        event.preventDefault()
        form.post(routes.shop.orders.review.url({ shop: shop.slug, id }))
      }}
    >
      <fieldset>
        <legend className="mb-1 text-lg font-semibold">How was your order?</legend>
        <div className="flex">
          {[1, 2, 3, 4, 5].map((star) => (
            <label
              key={star}
              className="grid size-12 cursor-pointer place-items-center rounded-lg text-brand hover:bg-sunk has-focus-visible:ring-2"
            >
              <input
                type="radio"
                name="rating"
                aria-label={`${star} out of 5`}
                required
                checked={form.data.rating === star}
                onChange={() => form.setData('rating', star)}
                className="sr-only"
              />
              <Star aria-hidden fill={form.data.rating >= star ? 'currentColor' : 'none'} />
            </label>
          ))}
        </div>
        {form.data.rating > 0 && <p className="text-sm text-quiet">{form.data.rating} out of 5</p>}
      </fieldset>
      <Field
        label="Comment (optional)"
        maxLength={500}
        value={form.data.comment}
        onChange={(event) => form.setData('comment', event.target.value)}
      />
      <p className="text-sm text-quiet">The shop can publish your first name and review. Leave out personal details.</p>
      <Button type="submit" look="primary" busy={form.processing}>
        Send review
      </Button>
    </form>
  )
}
