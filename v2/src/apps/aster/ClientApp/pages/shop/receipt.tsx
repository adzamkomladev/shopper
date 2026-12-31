import { Link } from '@inertiajs/react'
import type { ShopReceiptPage } from '../../../types/inertia'
import { routes } from '../../../types/routes'
import { Receipt } from '@shopper/v2-webui/components/receipt'
import { ShopFrame } from '../../components/shop/frame'

export default function Purchase({ shop, receipt, pdf, stamp }: ShopReceiptPage) {
  return (
    <ShopFrame shop={shop} title="My receipt">
      <div className="mx-auto grid max-w-80 gap-4">
        <Link className="flex min-h-11 items-center text-brand" href={routes.shop.account.url({ shop: shop.slug })}>
          Back to my account
        </Link>
        <Receipt receipt={receipt} stamp={stamp} />
        {pdf && (
          <a
            className="grid min-h-12 place-items-center rounded-lg bg-brand px-4 font-medium text-on-brand"
            href={routes.shop.receipt.pdf.url({ shop: shop.slug, id: receipt.saleId })}
          >
            Download receipt
          </a>
        )}
      </div>
    </ShopFrame>
  )
}
