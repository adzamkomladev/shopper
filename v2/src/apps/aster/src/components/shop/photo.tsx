import { ShoppingBasket } from 'lucide-react'
import { useState } from 'react'
import { routes } from '../../../types/routes'

export function Photo({ shop, id, large = false }: { shop: string; id: string | null; large?: boolean }) {
  const [unavailable, missing] = useState<string>()
  if (!id || unavailable === id)
    return <ShoppingBasket aria-hidden className={large ? 'size-1/5 text-brand' : 'size-6 text-brand'} />
  return (
    <img
      alt=""
      loading={large ? 'eager' : 'lazy'}
      className={large ? 'max-h-96 max-w-full rounded-xl object-contain' : 'h-28 w-full rounded-lg object-contain'}
      src={routes.shop.photo.url({ shop, id })}
      onError={() => missing(id)}
    />
  )
}
