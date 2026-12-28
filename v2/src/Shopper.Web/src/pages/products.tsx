import { Head, router } from '@inertiajs/react'
import { Search } from 'lucide-react'
import { useRef, type KeyboardEvent } from 'react'
import { PriceTag } from '../components/price-tag'
import { PricePanel } from '../components/price-panel'
import { Shell } from '../components/shell'
import { shortcuts } from '../lib/shortcuts'
import { routes } from '../../types/routes'
import type { ProductRow, ProductsPage } from '../../types/inertia'

const PAGE = 50
/** Four columns when the list has the room, whatever the window's size. */
const COLUMNS =
  'grid grid-cols-[minmax(0,1fr)_auto] items-center gap-4 px-4 lg:px-6 @3xl:grid-cols-[minmax(0,1.6fr)_minmax(0,1fr)_minmax(0,1fr)_14rem]'

export default function Products({ search, products = [], selected, history = [], mayPrice }: ProductsPage) {
  const box = useRef<HTMLInputElement>(null)
  const typing = useRef<ReturnType<typeof setTimeout>>(undefined)

  const show = (query: { search?: string; product?: string | undefined }, only: string[], after?: () => void) =>
    router.get(routes.products.url(), JSON.parse(JSON.stringify({ search: search || undefined, ...query })), {
      only,
      replace: true,
      preserveState: true,
      preserveScroll: true,
      ...(after && { onSuccess: after }),
    })
  const open = (id: string) => show({ product: id }, ['selected', 'history'])
  const close = () => {
    const row = selected && `product-${selected.id}`
    show({ product: undefined }, ['selected', 'history'], () => row && document.getElementById(row)?.focus())
  }
  const find = (text: string) => {
    clearTimeout(typing.current)
    typing.current = setTimeout(() => show({ search: text || '', product: selected?.id }, ['search', 'products']), 180)
  }

  return (
    <Shell ref={shortcuts({ '/': () => box.current?.select(), ...(selected && { Escape: close }) })}>
      <Head title="Products" />
      <div className={`grid h-full ${selected ? 'lg:grid-cols-[minmax(0,1fr)_25rem]' : ''}`}>
        <section aria-label="Products" className="flex min-h-0 flex-col" onKeyDown={moveFocus}>
          <div className="relative border-b border-line bg-surface">
            <Search size={18} aria-hidden className="absolute top-1/2 left-4 -translate-y-1/2 text-quiet lg:left-6" />
            <input
              ref={box}
              type="search"
              data-row
              autoFocus={!selected}
              defaultValue={search}
              onChange={(event) => find(event.target.value)}
              aria-label="Find a product by name, SKU or barcode"
              placeholder="Find a product by name, SKU or barcode"
              className="h-14 w-full bg-transparent pr-4 pl-11 text-base outline-none placeholder:text-quiet focus-visible:shadow-[inset_0_-2px_var(--brand)] lg:pl-13"
            />
          </div>
          <div className="@container min-h-0 flex-1 overflow-y-auto">
            {products.length === 0 ? <Nothing search={search} /> : <Rows {...{ products, selected, open }} />}
          </div>
        </section>
        {selected && (
          <PricePanel key={selected.id} product={selected} history={history} mayPrice={mayPrice} onClose={close} />
        )}
      </div>
    </Shell>
  )
}

/** Up and down move between the search box and the rows, so the list works without a mouse. */
function moveFocus(event: KeyboardEvent<HTMLElement>) {
  const step = { ArrowDown: 1, ArrowUp: -1 }[event.key]
  if (!step) return
  const stops = [...event.currentTarget.querySelectorAll<HTMLElement>('[data-row]')]
  const next = stops[stops.indexOf(document.activeElement as HTMLElement) + step]
  if (!next) return
  event.preventDefault()
  next.focus()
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

function Nothing({ search }: { search: string }) {
  return (
    <div className="grid h-full content-center justify-items-center gap-1 p-6 text-center">
      <p className="font-medium">{search ? `Nothing matches “${search}”` : 'No products yet'}</p>
      <p className="max-w-[40ch] text-quiet">
        {search
          ? 'Try part of the name, the SKU, or scan the barcode.'
          : 'Products appear here once the shop has a catalogue.'}
      </p>
    </div>
  )
}
