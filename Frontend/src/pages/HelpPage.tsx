import { useEffect, type ComponentProps, type ReactNode } from 'react'
import Markdown from 'react-markdown'
import { useLocation } from 'react-router-dom'
import remarkGfm from 'remark-gfm'
import guide from '../content/USER_GUIDE.md?raw'
import { Card, PageHeader } from '../components/ui'
import { ingestUrl } from '../lib/integration'

/** Title and contents list come from the page header and the side list, so the body starts at the first section. */
const body = guide
  .slice(guide.indexOf('## 1.'))
  .replaceAll('https://your-dsecure-address', ingestUrl)

/** The same ids GitHub gives headings, so links written in the file work here too. */
const slug = (text: string) => text.toLowerCase().replace(/[^\p{L}\p{N}\s-]/gu, '').trim().replace(/\s/g, '-')
const sections = [...body.matchAll(/^## (.+)$/gm)].map((m) => ({ id: slug(m[1]), title: m[1] }))

const text = (node: ReactNode): string =>
  typeof node === 'string' ? node : Array.isArray(node) ? node.map(text).join('') : ''

const H2 = ({ children }: ComponentProps<'h2'>) => <h2 id={slug(text(children))}>{children}</h2>
const H3 = ({ children }: ComponentProps<'h3'>) => <h3 id={slug(text(children))}>{children}</h3>

export default function HelpPage() {
  const { hash } = useLocation()
  // The page is loaded on demand, so a link to a section has to scroll once the content exists.
  useEffect(() => {
    if (hash) document.getElementById(decodeURIComponent(hash.slice(1)))?.scrollIntoView()
  }, [hash])

  return (
    <>
      <PageHeader title="User guide" subtitle="How to use every part of dSecure" />
      <div className="flex flex-col gap-4 lg:flex-row lg:items-start">
        <Card className="shrink-0 p-3 lg:sticky lg:top-0 lg:w-64">
          <nav aria-label="Guide contents">
            <ul className="grid gap-0.5 sm:grid-cols-2 lg:grid-cols-1">
              {sections.map((s) => (
                <li key={s.id}>
                  <a href={`#${s.id}`} className="block rounded-md px-2 py-1.5 text-xs text-muted hover:bg-panel2 hover:text-fg">
                    {s.title}
                  </a>
                </li>
              ))}
            </ul>
          </nav>
        </Card>
        <Card className="guide min-w-0 max-w-[900px] flex-1 p-4 sm:p-8">
          <Markdown remarkPlugins={[remarkGfm]} components={{ h2: H2, h3: H3 }}>
            {body}
          </Markdown>
        </Card>
      </div>
    </>
  )
}
