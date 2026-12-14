import clsx from 'clsx'
import { Activity, Bell, Crown, Gauge, HardDrive, GitBranch, ShieldAlert, LayoutDashboard, LogOut, Monitor, Moon, PanelLeftClose, PanelLeftOpen, ScrollText, Server, Settings, Sun } from 'lucide-react'
import { useEffect } from 'react'
import { NavLink, Outlet, useLocation, useNavigate } from 'react-router-dom'
import { api } from '../lib/api'
import { useAuth } from '../store/auth'
import { useGate } from '../store/gate'
import { PlanRequiredNotice, PlatformBanners, SuspendedNotice } from './PlatformBanners'
import { useUi, type Theme } from '../store/ui'
import { useQueryClient } from '@tanstack/react-query'

const NAV = [
  { to: '/overview', label: 'Overview', icon: LayoutDashboard, end: true },
  { to: '/applications', label: 'Applications', icon: Server, end: false },
  { to: '/apm', label: 'APM', icon: Gauge, end: false },
  { to: '/infrastructure', label: 'Infrastructure', icon: HardDrive, end: false },
  { to: '/logs', label: 'Logs', icon: ScrollText, end: false },
  { to: '/traces', label: 'Traces', icon: GitBranch, end: false },
  { to: '/metrics', label: 'Metrics', icon: Activity, end: false },
  { to: '/alerts', label: 'Alerts', icon: Bell, end: false },
  { to: '/incidents', label: 'Incidents', icon: ShieldAlert, end: false },
  { to: '/settings', label: 'Settings', icon: Settings, end: false },
]

const THEMES: { value: Theme; icon: typeof Sun; label: string }[] = [
  { value: 'light', icon: Sun, label: 'Light' },
  { value: 'dark', icon: Moon, label: 'Dark' },
  { value: 'system', icon: Monitor, label: 'System' },
]

export default function Layout() {
  const { user, clear } = useAuth()
  const { theme, setTheme, sidebarCollapsed, toggleSidebar } = useUi()
  const navigate = useNavigate()
  const qc = useQueryClient()
  const gateCode = useGate((s) => s.code)
  const { pathname } = useLocation()
  // Settings stays reachable while suspended: it is where the user switches to another organization.
  const suspended = gateCode === 'org_suspended' && !user?.impersonatedBy && !pathname.startsWith('/settings')
  const planRequired = gateCode === 'plan_required' && !user?.impersonatedBy && !pathname.startsWith('/settings')
  useEffect(() => useGate.getState().clear(), [user?.organizationId])
  const showAdmin = !!user?.isSuperAdmin && !user.impersonatedBy
  const nav = showAdmin ? [...NAV, { to: '/admin', label: 'Admin', icon: Crown, end: false }] : NAV

  async function logout() {
    try {
      await api.post('/auth/logout')
    } finally {
      clear()
      qc.clear() // never leave one user's cached data around for the next login
      navigate('/login', { replace: true })
    }
  }

  return (
    <div className="flex h-full">
      <aside className={clsx('flex shrink-0 flex-col border-r border-line bg-panel transition-[width]', sidebarCollapsed ? 'w-14' : 'w-52')}>
        <div className="flex h-12 items-center gap-2 border-b border-line px-3.5">
          <div className="grid h-6 w-6 shrink-0 place-items-center rounded bg-accent text-[11px] font-bold text-accent-fg">N</div>
          {!sidebarCollapsed && <span className="font-semibold tracking-tight">NexGuard</span>}
        </div>
        <nav className="flex-1 space-y-0.5 p-2" aria-label="Main">
          {nav.map(({ to, label, icon: Icon, end }) => (
            <NavLink
              key={to}
              to={to}
              end={end}
              title={label}
              className={({ isActive }) =>
                clsx(
                  'flex h-8 items-center gap-2.5 rounded-md px-2.5 text-[13px]',
                  isActive ? 'bg-accent/15 text-accent' : 'text-muted hover:bg-panel2 hover:text-fg',
                )
              }
            >
              <Icon className="h-4 w-4 shrink-0" aria-hidden />
              {!sidebarCollapsed && label}
            </NavLink>
          ))}
        </nav>
        <button
          onClick={toggleSidebar}
          aria-label={sidebarCollapsed ? 'Expand sidebar' : 'Collapse sidebar'}
          className="m-2 flex h-8 items-center gap-2.5 rounded-md px-2.5 text-muted hover:bg-panel2 hover:text-fg"
        >
          {sidebarCollapsed ? <PanelLeftOpen className="h-4 w-4" /> : <PanelLeftClose className="h-4 w-4" />}
          {!sidebarCollapsed && <span className="text-[13px]">Collapse</span>}
        </button>
      </aside>

      <div className="flex min-w-0 flex-1 flex-col">
        <header className="flex h-12 shrink-0 items-center justify-between border-b border-line bg-panel px-4">
          <NavLink to="/settings?tab=organization" className="text-xs text-muted hover:text-fg" title="Organization settings">{user?.organizationName}</NavLink>
          <div className="flex items-center gap-3">
            <div className="flex rounded-md border border-line p-0.5" role="group" aria-label="Theme">
              {THEMES.map(({ value, icon: Icon, label }) => (
                <button
                  key={value}
                  onClick={() => setTheme(value)}
                  aria-label={`${label} theme`}
                  aria-pressed={theme === value}
                  className={clsx('grid h-6 w-6 place-items-center rounded', theme === value ? 'bg-panel2 text-fg' : 'text-muted hover:text-fg')}
                >
                  <Icon className="h-3.5 w-3.5" />
                </button>
              ))}
            </div>
            <div className="text-right leading-tight">
              <div className="text-xs font-medium">{user?.displayName}</div>
              <div className="text-[11px] text-muted">{user?.role}</div>
            </div>
            <button onClick={logout} aria-label="Sign out" title="Sign out" className="grid h-8 w-8 place-items-center rounded-md text-muted hover:bg-panel2 hover:text-fg">
              <LogOut className="h-4 w-4" />
            </button>
          </div>
        </header>
        <PlatformBanners />
        <main className="min-h-0 flex-1 overflow-auto p-5">
          {suspended ? <SuspendedNotice onSwitch={() => navigate('/settings?tab=organization')} onLogout={() => void logout()} />
            : planRequired ? <PlanRequiredNotice onPlans={() => navigate('/settings?tab=billing')} onSwitch={() => navigate('/settings?tab=organization')} onLogout={() => void logout()} />
            : <Outlet />}
        </main>
      </div>
    </div>
  )
}
