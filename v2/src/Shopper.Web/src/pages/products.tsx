import { Head } from '@inertiajs/react'
import { useRef } from 'react'
import { PriceTag } from '../components/price-tag'
import { PricePanel } from '../components/price-panel'
import { Nothing, SearchList } from '../components/search-list'
import { Shell } from '../components/shell'
import { shortcuts } from '../lib/shortcuts'
import { show } from '../lib/visit'
import { routes } from '../../types/routes'
import type { ProductRow, ProductsPage } from '../../types/inertia'

const PAGE = 50
/** Four columns when the list has the room, whatever the window's size. */
const COLUMNS =
  'grid grid-cols-[minmax(0,1fr)_auto] items-center gap-4 px-4 lg:px-6 @3xl:grid-cols-[minmax(0,1.6fr)_minmax(0,1fr)_minmax(0,1fr)_14rem]'

export default function Products({ search, products = [], selected, history = [], mayPrice }: ProductsPage) {
  const box = useRef<HTMLInputElement>(null)
  const go = (query: { search?: string; product?: string | undefined }, only: string[], after?: () => void) =>
    show(routes.products.url(), { search: search || undefined, ...query }, only, after)
  const open = (id: string) => go({ product: id }, ['selected', 'history'])
  const close = () => {
    const row = selected && `product-${selected.id}`
    go({ product: undefined }, ['selected', 'history'], () => row && document.getElementById(row)?.focus())
  }
  return (
    <Shell ref={shortcuts({ '/': () => box.current?.select(), ...(selected && { Escape: close }) })}>
      <Head title="Products" />
      <div className={`grid h-full ${selected ? 'lg:grid-cols-[minmax(0,1fr)_25rem]' : ''}`}>
        <SearchList
          label="Products"
          find="Find a product by name, SKU or barcode"
          search={search}
          autoFocus={!selected}
          box={box}
          onFind={(text) => go({ search: text, product: selected?.id }, ['search', 'products'])}
        >
          {products.length === 0 ? (
            <Nothing title={search ? `Nothing matches “${search}”` : 'No products yet'}>
              {search
                ? 'Try part of the name, the SKU, or scan the barcode.'
                : 'Products appear here once the shop has a catalogue.'}
            </Nothing>
          ) : (
            <Rows {...{ products, selected, open }} />
          )}
        </SearchList>
        {selected && (
          <PricePanel key={selected.id} product={selected} history={history} mayPrice={mayPrice} onClose={close} />
        )}
      </div>
    </Shell>
  )
}

type RowsProps = { products: ProductRow[]; selected: ProductRow | null | undefined; open: (id: string) => void }

function Rows({ products, selected, open }: RowsProps) {
  return (
    <>
      <div
        aria-hidden
        className={`sticky top-0 h-9 border-b border-line bg-page text-sm text-quiet @max-3xl:hidden ${COLUMNS}`}
      >
        <span>Product</span>
        <span>SKU</span>
        <span>Barcode</span>
        <span className="text-right">Price, GH₵</span>
      </div>
      <ul>
        {products.map((product) => (
          <li key={product.id}>
            <button
              type="button"
              id={`product-${product.id}`}
              data-row
              aria-current={selected?.id === product.id || undefined}
              onClick={() => open(product.id)}
              className={`min-h-14 w-full border-b border-line py-2 text-left -outline-offset-2 hover:bg-surface aria-[current=true]:bg-tint ${COLUMNS}`}
            >
              <span className="min-w-0">
                <span className="block truncate font-medium">{product.name}</span>
                <span className="num block truncate text-sm text-quiet @3xl:hidden">
                  {product.sku}
                  {product.barcode && ` · ${product.barcode}`}
                </span>
              </span>
              <span className="num truncate text-quiet @max-3xl:hidden">{product.sku}</span>
              <span className="num truncate text-quiet @max-3xl:hidden">{product.barcode}</span>
              <PriceTag product={product} />
            </button>
          </li>
        ))}
      </ul>
      {products.length === PAGE && (
        <p className="p-6 text-center text-sm text-quiet">Showing the first {PAGE}. Search to narrow the list.</p>
      )}
    </>
  )
}
