import type { CustomerRow } from '../../types/inertia'

type Named = Pick<CustomerRow, 'id' | 'name' | 'businessName' | 'phone'>

const who = (row: Named) => `${row.businessName ?? row.name}|${row.phone}`

/** Two records can share a name and a phone. Those get the end of their reference; everyone else gets nothing. */
export const reference = (row: Named, all: Named[]) =>
  all.some((other) => other.id !== row.id && who(other) === who(row)) ? `No. ${row.id.slice(-4).toUpperCase()}` : ''
