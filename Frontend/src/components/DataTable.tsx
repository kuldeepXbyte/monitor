import clsx from 'clsx'
import { ArrowDown, ArrowUp } from 'lucide-react'
import { Fragment, useState, useSyncExternalStore, type ReactNode } from 'react'
import { errorMessage } from '../lib/api'
import { EmptyState, ErrorState, Skeleton } from './ui'

export interface Col<T> {
  header: string
  cell: (row: T) => ReactNode
  right?: boolean
  width?: string
  /** Card layout (narrow screens): `title` heads the card, `hide` leaves the column out. */
  card?: 'title' | 'hide'
  /** Makes the column sortable in the table layout. */
  sort?: (row: T) => number | string
}

const WIDE = '(min-width: 1024px)'
const subscribe = (on: () => void) => {
  const mq = window.matchMedia(WIDE)
  mq.addEventListener('change', on)
  return () => mq.removeEventListener('change', on)
}
const useWide = () => useSyncExternalStore(subscribe, () => window.matchMedia(WIDE).matches)

/** A table on wide screens and a list of cards on phones and tablets, with the loading, error and empty states. */
export function DataTable<T>({ q, cols, rowKey, empty, onRow, expand, rowClass, minWidth = 760 }: {
  q: { data: T[] | undefined; isLoading: boolean; error: unknown; refetch: () => unknown }
  cols: Col<T>[]
  rowKey: (row: T) => string
  empty: { title: string; hint?: string; action?: ReactNode }
  onRow?: (row: T) => void
  expand?: { isOpen: (row: T) => boolean; toggle: (row: T) => void; render: (row: T) => ReactNode }
  rowClass?: (row: T) => string | undefined
  minWidth?: number
}) {
  const wide = useWide()
  const [order, setOrder] = useState<{ header: string; desc: boolean } | null>(null)

  if (q.isLoading)
    return (
      <div className="space-y-1.5 p-3">
        {Array.from({ length: 5 }).map((_, i) => (
          <Skeleton key={i} className="h-8 w-full" />
        ))}
      </div>
    )
  if (q.error) return <ErrorState message={errorMessage(q.error)} onRetry={() => void q.refetch()} />
  if (!q.data?.length) return <EmptyState {...empty} />

  const sorter = cols.find((c) => c.header === order?.header)?.sort
  const rows = sorter
    ? [...q.data].sort((a, b) => {
        const x = sorter(a)
        const y = sorter(b)
        const d = typeof x === 'number' && typeof y === 'number' ? x - y : String(x).localeCompare(String(y))
        return order!.desc ? -d : d
      })
    : q.data

  const clickable = !!(onRow ?? expand)
  const activate = (row: T) => (expand ? expand.toggle(row) : onRow?.(row))
  // Keys and clicks on a link or button inside the row belong to that control, not to the row.
  const fromControl = (target: EventTarget) => !!(target as HTMLElement).closest('a, button, input, select')
  const rowProps = (row: T) => ({
    tabIndex: clickable ? 0 : undefined,
    onClick: (e: React.MouseEvent) => !fromControl(e.target) && activate(row),
    onKeyDown: (e: React.KeyboardEvent) => e.key === 'Enter' && !fromControl(e.target) && activate(row),
  })

  if (!wide) {
    const title = cols.find((c) => c.card === 'title') ?? cols[0]
    const fields = cols.filter((c) => c !== title && c.card !== 'hide')
    return (
      <ul className="divide-y divide-line">
        {rows.map((row) => (
          <li key={rowKey(row)}>
            <div {...rowProps(row)} className={clsx('px-3 py-2.5', clickable && 'cursor-pointer active:bg-panel2', rowClass?.(row))}>
              <div className="break-words text-[13px] font-medium">{title.cell(row)}</div>
              <dl className="mt-1.5 grid grid-cols-2 gap-x-3 gap-y-1.5 text-xs sm:grid-cols-4">
                {fields.map((c) => (
                  <div key={c.header} className="min-w-0">
                    <dt className="text-[10px] uppercase tracking-wide text-muted">{c.header}</dt>
                    <dd className="break-words">{c.cell(row)}</dd>
                  </div>
                ))}
              </dl>
            </div>
            {expand?.isOpen(row) && <div className="min-w-0 bg-panel2/50 px-3 py-3">{expand.render(row)}</div>}
          </li>
        ))}
      </ul>
    )
  }

  return (
    <div className="w-full overflow-x-auto">
      <table data-responsive className="w-full table-fixed text-left" style={{ minWidth }}>
        <thead className="border-b border-line text-[11px] uppercase tracking-wide text-muted">
          <tr>
            {cols.map((c) => {
              const active = order?.header === c.header
              return (
                <th
                  key={c.header}
                  style={{ width: c.width }}
                  aria-sort={active ? (order.desc ? 'descending' : 'ascending') : undefined}
                  className={clsx('px-3 py-2 font-medium', c.right && 'text-right')}
                >
                  {c.sort ? (
                    <button
                      className={clsx('inline-flex items-center gap-1 uppercase tracking-wide hover:text-fg', active && 'text-fg')}
                      onClick={() => setOrder((o) => (o?.header === c.header ? { header: c.header, desc: !o.desc } : { header: c.header, desc: true }))}
                    >
                      {c.header}
                      {active && (order.desc ? <ArrowDown className="h-3 w-3" /> : <ArrowUp className="h-3 w-3" />)}
                    </button>
                  ) : (
                    c.header
                  )}
                </th>
              )
            })}
          </tr>
        </thead>
        <tbody className="text-xs">
          {rows.map((row) => (
            <Fragment key={rowKey(row)}>
              <tr {...rowProps(row)} className={clsx('border-b border-line last:border-0', clickable && 'cursor-pointer hover:bg-panel2', rowClass?.(row))}>
                {cols.map((c) => (
                  <td key={c.header} className={clsx('truncate px-3 py-2', c.right && 'text-right font-mono tabular-nums')}>
                    {c.cell(row)}
                  </td>
                ))}
              </tr>
              {expand?.isOpen(row) && (
                <tr className="border-b border-line bg-panel2/50">
                  <td colSpan={cols.length} className="whitespace-normal px-3 py-3">
                    {expand.render(row)}
                  </td>
                </tr>
              )}
            </Fragment>
          ))}
        </tbody>
      </table>
    </div>
  )
}
