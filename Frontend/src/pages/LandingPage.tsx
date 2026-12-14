import { useState } from 'react'
import {
  Activity,
  ArrowRight,
  BellRing,
  Boxes,
  Check,
  ChevronRight,
  GitBranch,
  Menu,
  Moon,
  ScrollText,
  ShieldCheck,
  Sun,
  X,
  Zap,
} from 'lucide-react'
import { Link } from 'react-router-dom'
import { useAuth } from '../store/auth'
import { useUi, type Theme } from '../store/ui'

const capabilities = [
  {
    icon: ScrollText,
    eyebrow: 'LOG MANAGEMENT',
    title: 'Find the signal in every log',
    text: 'Search structured and unstructured events, add context, and move from a symptom to an answer in seconds.',
  },
  {
    icon: GitBranch,
    eyebrow: 'DISTRIBUTED TRACING',
    title: 'Follow every request',
    text: 'Trace application flows across services and identify the slowest span, failing dependency, or error path.',
  },
  {
    icon: Activity,
    eyebrow: 'METRIC EXPLORER',
    title: 'Measure what matters',
    text: 'Turn infrastructure and application telemetry into clear, time-based views for fast operational decisions.',
  },
]

const proofPoints = [
  'OTLP/HTTP and API-key ingestion',
  'Tenant-isolated data and access',
  'Webhook, Slack, and Teams alerts',
  'OpenTelemetry-compatible telemetry',
]

export default function LandingPage() {
  const status = useAuth((s) => s.status)
  const theme = useUi((s) => s.theme)
  const setTheme = useUi((s) => s.setTheme)
  const [menuOpen, setMenuOpen] = useState(false)

  const consolePath = status === 'authenticated' ? '/overview' : '/login'
  const isDark = theme === 'dark' || (theme === 'system' && document.documentElement.classList.contains('dark'))
  const nextTheme: Theme = isDark ? 'light' : 'dark'
  const ThemeIcon = isDark ? Sun : Moon

  return (
    <div className="landing-page min-h-full overflow-hidden bg-[#090b10] text-white">
      <header className="relative z-30 border-b border-white/[0.07]">
        <div className="mx-auto flex h-[72px] max-w-[1180px] items-center justify-between px-5 lg:px-8">
          <Link to="/" className="flex items-center gap-2.5" aria-label="NexGuard home">
            <span className="grid h-8 w-8 place-items-center rounded-lg bg-[#6c63ff] shadow-[0_0_24px_rgba(108,99,255,.28)]">
              <ShieldCheck className="h-[18px] w-[18px]" />
            </span>
            <span className="text-[17px] font-semibold tracking-[-0.02em]">NexGuard</span>
          </Link>

          <nav className="hidden items-center gap-7 md:flex" aria-label="Primary navigation">
            <a href="#platform" className="text-[13px] text-white/60 transition hover:text-white">Platform</a>
            <a href="#capabilities" className="text-[13px] text-white/60 transition hover:text-white">Capabilities</a>
            <a href="#principles" className="text-[13px] text-white/60 transition hover:text-white">Principles</a>
          </nav>

          <div className="hidden items-center gap-2 md:flex">
            <button
              type="button"
              onClick={() => setTheme(nextTheme)}
              className="grid h-9 w-9 place-items-center rounded-lg text-white/55 transition hover:bg-white/[0.07] hover:text-white"
              aria-label={`Switch to ${nextTheme} theme`}
            >
              <ThemeIcon className="h-4 w-4" />
            </button>
            {status !== 'authenticated' && <Link to="/login" className="px-3 text-[13px] font-medium text-white/70 hover:text-white">Sign in</Link>}
            <Link
              to={status === 'authenticated' ? '/overview' : '/register'}
              className="inline-flex h-9 items-center rounded-lg bg-white px-4 text-[13px] font-semibold text-[#10131a] transition hover:bg-[#eeeefe]"
            >
              {status === 'authenticated' ? 'Open console' : 'Start free'}
            </Link>
          </div>

          <button
            type="button"
            onClick={() => setMenuOpen((open) => !open)}
            className="grid h-9 w-9 place-items-center rounded-lg border border-white/10 md:hidden"
            aria-expanded={menuOpen}
            aria-label="Toggle navigation"
          >
            {menuOpen ? <X className="h-4 w-4" /> : <Menu className="h-4 w-4" />}
          </button>
        </div>
        {menuOpen && (
          <nav className="border-t border-white/[0.07] px-5 py-4 md:hidden" aria-label="Mobile navigation">
            <div className="flex flex-col gap-1">
              <a href="#platform" onClick={() => setMenuOpen(false)} className="rounded-lg px-3 py-2.5 text-sm text-white/70 hover:bg-white/[0.06]">Platform</a>
              <a href="#capabilities" onClick={() => setMenuOpen(false)} className="rounded-lg px-3 py-2.5 text-sm text-white/70 hover:bg-white/[0.06]">Capabilities</a>
              <a href="#principles" onClick={() => setMenuOpen(false)} className="rounded-lg px-3 py-2.5 text-sm text-white/70 hover:bg-white/[0.06]">Principles</a>
              <button
                type="button"
                onClick={() => setTheme(nextTheme)}
                aria-label={`Switch to ${nextTheme} theme`}
                className="flex h-10 items-center gap-2 rounded-lg px-3 text-sm text-white/70 hover:bg-white/[0.06]"
              >
                <ThemeIcon className="h-4 w-4" />
                Switch to {nextTheme} theme
              </button>
              <Link to={consolePath} className="mt-2 flex h-10 items-center justify-center rounded-lg bg-white text-sm font-semibold text-[#10131a]">
                {status === 'authenticated' ? 'Open console' : 'Sign in'}
              </Link>
            </div>
          </nav>
        )}
      </header>

      <main>
        <section className="relative">
          <div className="hero-grid absolute inset-0" />
          <div className="hero-glow absolute left-1/2 top-[-220px] h-[580px] w-[780px] -translate-x-1/2 rounded-full" />
          <div className="relative mx-auto max-w-[1180px] px-5 pb-16 pt-20 text-center lg:px-8 lg:pb-24 lg:pt-24">
            <div className="mx-auto mb-6 inline-flex items-center gap-2 rounded-full border border-[#7771ff]/25 bg-[#7771ff]/10 px-3 py-1.5 text-[11px] font-semibold uppercase tracking-[0.16em] text-[#bbb8ff]">
              <span className="h-1.5 w-1.5 rounded-full bg-[#918cff] shadow-[0_0_10px_#918cff]" />
              Operational intelligence, unified
            </div>
            <h1 className="mx-auto max-w-[860px] text-[46px] font-semibold leading-[1.05] tracking-[-0.045em] sm:text-[58px] lg:text-[72px]">
              See the whole system.
              <span className="mt-1 block bg-gradient-to-r from-[#b8b5ff] via-[#7f78ff] to-[#69d7f5] bg-clip-text text-transparent">
                Know what to do next.
              </span>
            </h1>
            <p className="mx-auto mt-6 max-w-[650px] text-[16px] leading-7 text-white/55 sm:text-[18px]">
              NexGuard brings logs, traces, metrics, and alerts into one focused workspace—so teams can investigate issues with less noise and more context.
            </p>
            <div className="mt-8 flex flex-col items-center justify-center gap-3 sm:flex-row">
              <Link
                to={status === 'authenticated' ? '/overview' : '/register'}
                className="inline-flex h-12 w-full items-center justify-center gap-2 rounded-lg bg-[#6c63ff] px-5 text-[14px] font-semibold shadow-[0_12px_40px_rgba(108,99,255,.24)] transition hover:bg-[#7b73ff] sm:w-auto"
              >
                {status === 'authenticated' ? 'Open your workspace' : 'Create your workspace'}
                <ArrowRight className="h-4 w-4" />
              </Link>
              <Link
                to="/login"
                className="inline-flex h-12 w-full items-center justify-center rounded-lg border border-white/12 bg-white/[0.04] px-5 text-[14px] font-semibold text-white/85 transition hover:border-white/20 hover:bg-white/[0.07] sm:w-auto"
              >
                Sign in to NexGuard
              </Link>
            </div>

            <div className="relative mx-auto mt-14 max-w-[980px]">
              <div className="dashboard-shell rounded-xl border border-white/[0.11] bg-[#10141c]/95 p-2 text-left shadow-[0_32px_100px_rgba(0,0,0,.55)]">
                <div className="overflow-hidden rounded-lg border border-white/[0.07] bg-[#0c1017]">
                  <div className="flex h-10 items-center justify-between border-b border-white/[0.07] px-3">
                    <div className="flex items-center gap-2">
                      <span className="h-2.5 w-2.5 rounded-full bg-[#ff6b72]" />
                      <span className="h-2.5 w-2.5 rounded-full bg-[#f4bd61]" />
                      <span className="h-2.5 w-2.5 rounded-full bg-[#58c99b]" />
                    </div>
                    <div className="rounded border border-white/[0.06] bg-white/[0.03] px-2 py-1 text-[9px] text-white/35">overview / production</div>
                    <div className="h-5 w-5 rounded-full bg-gradient-to-br from-[#7771ff] to-[#54c5db]" />
                  </div>
                  <div className="grid grid-cols-[56px_1fr] sm:grid-cols-[150px_1fr]">
                    <aside className="border-r border-white/[0.07] p-2">
                      <div className="mb-3 flex h-7 items-center gap-2 rounded-md bg-[#7771ff]/15 px-2 text-[9px] text-[#b9b6ff]">
                        <Boxes className="h-3 w-3" /><span className="hidden sm:inline">Overview</span>
                      </div>
                      {[ScrollText, GitBranch, Activity, BellRing].map((Icon, index) => (
                        <div key={index} className="mb-1 flex h-7 items-center gap-2 px-2 text-white/25">
                          <Icon className="h-3 w-3" /><span className="hidden text-[9px] sm:inline">{['Logs', 'Traces', 'Metrics', 'Alerts'][index]}</span>
                        </div>
                      ))}
                    </aside>
                    <div className="p-3 sm:p-5">
                      <div className="mb-4 flex items-end justify-between">
                        <div>
                          <p className="text-[9px] text-white/35">SYSTEM OVERVIEW</p>
                          <p className="mt-1 text-sm font-semibold sm:text-base">Production health</p>
                        </div>
                        <span className="hidden rounded-md border border-emerald-400/15 bg-emerald-400/[0.07] px-2 py-1 text-[9px] text-emerald-300 sm:inline">Healthy</span>
                      </div>
                      <div className="grid grid-cols-2 gap-2 sm:grid-cols-4">
                        {[
                          ['Events', '2.4M', '+8.2%'],
                          ['P95 latency', '184 ms', '-12 ms'],
                          ['Error rate', '0.18%', '-0.03%'],
                          ['Active alerts', '3', '1 critical'],
                        ].map(([label, value, change]) => (
                          <div key={label} className="rounded-lg border border-white/[0.07] bg-white/[0.025] p-2.5 sm:p-3">
                            <p className="text-[8px] text-white/35 sm:text-[9px]">{label}</p>
                            <p className="mt-2 text-sm font-semibold sm:text-lg">{value}</p>
                            <p className="mt-1 text-[8px] text-emerald-400/75">{change}</p>
                          </div>
                        ))}
                      </div>
                      <div className="mt-2 grid gap-2 sm:grid-cols-[1.7fr_1fr]">
                        <div className="rounded-lg border border-white/[0.07] bg-white/[0.025] p-3">
                          <div className="flex items-center justify-between">
                            <p className="text-[9px] text-white/45">REQUEST VOLUME</p>
                            <p className="text-[8px] text-white/25">Last 24 hours</p>
                          </div>
                          <div className="chart-bars mt-3 flex h-24 items-end gap-1 overflow-hidden sm:h-28">
                            {[31,44,38,52,47,63,58,71,65,82,76,88,72,91,84,96,89,78,93,86,100,92,97,88].map((height, i) => (
                              <span key={i} className="flex-1 rounded-t-sm bg-gradient-to-t from-[#5e57ce]/20 to-[#817aff]/75" style={{ height: `${height}%` }} />
                            ))}
                          </div>
                        </div>
                        <div className="rounded-lg border border-white/[0.07] bg-white/[0.025] p-3">
                          <p className="text-[9px] text-white/45">RECENT EVENTS</p>
                          <div className="mt-3 space-y-2">
                            {[
                              ['Payment API', 'Error', 'text-red-300'],
                              ['Auth service', 'Warning', 'text-amber-300'],
                              ['Order worker', 'Resolved', 'text-emerald-300'],
                              ['Web gateway', 'Healthy', 'text-sky-300'],
                            ].map(([name, statusText, color]) => (
                              <div key={name} className="flex items-center justify-between border-b border-white/[0.05] pb-2 last:border-0">
                                <span className="text-[9px] text-white/65">{name}</span>
                                <span className={`text-[8px] ${color}`}>{statusText}</span>
                              </div>
                            ))}
                          </div>
                        </div>
                      </div>
                    </div>
                  </div>
                </div>
              </div>
            </div>
          </div>
        </section>

        <section id="platform" className="border-y border-white/[0.07] bg-[#0d1016]">
          <div className="mx-auto grid max-w-[1180px] grid-cols-2 gap-6 px-5 py-8 lg:grid-cols-4 lg:px-8">
            {proofPoints.map((point) => (
              <div key={point} className="flex items-center gap-2 text-[12px] text-white/58 sm:text-[13px]">
                <span className="grid h-5 w-5 shrink-0 place-items-center rounded-full border border-[#7771ff]/30 bg-[#7771ff]/10">
                  <Check className="h-3 w-3 text-[#aaa6ff]" />
                </span>
                {point}
              </div>
            ))}
          </div>
        </section>

        <section id="capabilities" className="bg-[#090b10]">
          <div className="mx-auto max-w-[1180px] px-5 py-20 lg:px-8 lg:py-28">
            <div className="mb-10 max-w-[600px]">
              <p className="text-[11px] font-semibold uppercase tracking-[0.18em] text-[#918cff]">One connected workspace</p>
              <h2 className="mt-3 text-[34px] font-semibold leading-tight tracking-[-0.035em] sm:text-[44px]">
                From first symptom to root cause.
              </h2>
            </div>
            <div className="grid gap-4 md:grid-cols-3">
              {capabilities.map(({ icon: Icon, eyebrow, title, text }) => (
                <article key={title} className="group rounded-xl border border-white/[0.08] bg-white/[0.025] p-6 transition hover:-translate-y-1 hover:border-[#7771ff]/30 hover:bg-white/[0.04]">
                  <div className="grid h-11 w-11 place-items-center rounded-lg border border-white/[0.08] bg-white/[0.04] text-[#a8a4ff]">
                    <Icon className="h-5 w-5" />
                  </div>
                  <p className="mt-8 text-[10px] font-semibold tracking-[0.16em] text-[#918cff]">{eyebrow}</p>
                  <h3 className="mt-3 text-[20px] font-semibold tracking-[-0.02em]">{title}</h3>
                  <p className="mt-3 text-[14px] leading-6 text-white/48">{text}</p>
                  <a href="#platform" className="mt-6 inline-flex items-center gap-1 text-[12px] font-semibold text-white/75 transition group-hover:text-white">
                    Explore capability <ChevronRight className="h-3.5 w-3.5" />
                  </a>
                </article>
              ))}
            </div>
          </div>
        </section>

        <section id="principles" className="border-t border-white/[0.07] bg-[#0d1016]">
          <div className="mx-auto grid max-w-[1180px] items-center gap-10 px-5 py-16 lg:grid-cols-[1fr_0.9fr] lg:px-8 lg:py-20">
            <div>
              <p className="text-[11px] font-semibold uppercase tracking-[0.18em] text-[#918cff]">Built for clear ownership</p>
              <h2 className="mt-3 max-w-[560px] text-[34px] font-semibold leading-tight tracking-[-0.035em] sm:text-[42px]">
                Less tool switching. Faster decisions.
              </h2>
            </div>
            <div className="grid gap-3 sm:grid-cols-2">
              {[
                [Zap, 'Responsive by default', 'Turn telemetry into actionable alerts and incident timelines.'],
                [ShieldCheck, 'Tenant isolation', 'Organization-scoped access protects every query and ingestion path.'],
              ].map(([Icon, title, text]) => {
                const PrincipleIcon = Icon as typeof Zap
                return (
                  <div key={title as string} className="rounded-xl border border-white/[0.08] bg-white/[0.025] p-5">
                    <PrincipleIcon className="h-5 w-5 text-[#aaa6ff]" />
                    <h3 className="mt-5 text-sm font-semibold">{title as string}</h3>
                    <p className="mt-2 text-[12px] leading-5 text-white/48">{text as string}</p>
                  </div>
                )
              })}
            </div>
          </div>
        </section>

        <section className="bg-[#090b10]">
          <div className="mx-auto max-w-[1180px] px-5 py-16 lg:px-8">
            <div className="relative overflow-hidden rounded-2xl border border-[#7771ff]/20 bg-gradient-to-br from-[#18172b] to-[#0d1018] px-6 py-12 text-center sm:px-10">
              <div className="cta-grid absolute inset-0 opacity-40" />
              <div className="relative">
                <h2 className="text-[30px] font-semibold tracking-[-0.035em] sm:text-[40px]">Bring your telemetry into focus.</h2>
                <p className="mx-auto mt-3 max-w-[520px] text-[14px] leading-6 text-white/50">
                  Create an organization and start exploring logs, traces, metrics, and alerts from one workspace.
                </p>
                <Link
                  to={status === 'authenticated' ? '/overview' : '/register'}
                  className="mt-7 inline-flex h-11 items-center gap-2 rounded-lg bg-white px-5 text-[13px] font-semibold text-[#10131a] transition hover:bg-[#eeeefe]"
                >
                  {status === 'authenticated' ? 'Open NexGuard' : 'Start with NexGuard'} <ArrowRight className="h-4 w-4" />
                </Link>
              </div>
            </div>
          </div>
        </section>
      </main>

      <footer className="border-t border-white/[0.07]">
        <div className="mx-auto flex max-w-[1180px] flex-col gap-5 px-5 py-7 sm:flex-row sm:items-center sm:justify-between lg:px-8">
          <div className="flex items-center gap-2">
            <span className="grid h-6 w-6 place-items-center rounded-md bg-[#6c63ff]"><ShieldCheck className="h-3.5 w-3.5" /></span>
            <span className="text-sm font-semibold">NexGuard</span>
          </div>
          <p className="text-[11px] text-white/35">Operational visibility for modern teams.</p>
        </div>
      </footer>
    </div>
  )
}
