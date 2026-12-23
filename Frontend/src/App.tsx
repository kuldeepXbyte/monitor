import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { useEffect } from 'react'
import { BrowserRouter, Navigate, Outlet, Route, Routes, useLocation } from 'react-router-dom'
import Layout from './components/Layout'
import { Skeleton, Toaster } from './components/ui'
import { refreshSession } from './lib/api'
import SecurityPage from './pages/SecurityPage'
import { AlertsPage, IncidentsPage } from './pages/AlertPages'
import AdminPages from './pages/AdminPages'
import ApmPage from './pages/ApmPage'
import { ApplicationDetailPage, ApplicationsPage } from './pages/ApplicationPages'
import { AcceptInvitePage, ForgotPasswordPage, LoginPage, RegisterPage, ResetPasswordPage, VerifyEmailPage } from './pages/AuthPages'
import { SettingsPage } from './pages/SettingsPages'
import InfrastructurePage from './pages/InfrastructurePage'
import LogsPage from './pages/LogsPage'
import MetricsPage from './pages/MetricsPage'
import OverviewPage from './pages/OverviewPage'
import LandingPage from './pages/LandingPage'
import { TraceDetailPage, TracesPage } from './pages/TracePages'
import { useAuth } from './store/auth'
import { applyTheme, useUi } from './store/ui'

const queryClient = new QueryClient({
  defaultOptions: { queries: { retry: 1, refetchOnWindowFocus: false, staleTime: 10_000 } },
})

function RequireAuth() {
  const status = useAuth((s) => s.status)
  const location = useLocation()
  if (status === 'loading')
    return (
      <div className="p-8">
        <Skeleton className="h-6 w-48" />
      </div>
    )
  if (status === 'anonymous') return <Navigate to="/login" replace state={{ from: location.pathname + location.search }} />
  return <Outlet />
}

/** Login/register: once a session exists, go back to where the user was heading, else to `fallback`. */
function PublicOnly({ fallback }: { fallback: string }) {
  const status = useAuth((s) => s.status)
  const location = useLocation()
  if (status === 'authenticated') return <Navigate to={(location.state as { from?: string } | null)?.from ?? fallback} replace />
  return <Outlet />
}

export default function App() {
  const theme = useUi((s) => s.theme)

  // Restore the session from the httpOnly refresh cookie on first load.
  useEffect(() => {
    void refreshSession()
  }, [])

  // Follow OS changes while the theme is "system".
  useEffect(() => {
    applyTheme(theme)
    if (theme !== 'system') return
    const mq = matchMedia('(prefers-color-scheme: dark)')
    const on = () => applyTheme('system')
    mq.addEventListener('change', on)
    return () => mq.removeEventListener('change', on)
  }, [theme])

  return (
    <QueryClientProvider client={queryClient}>
      <BrowserRouter>
        <Routes>
          <Route element={<PublicOnly fallback="/overview" />}>
            <Route path="/login" element={<LoginPage />} />
            <Route path="/forgot-password" element={<ForgotPasswordPage />} />
          </Route>
          <Route element={<PublicOnly fallback="/applications" />}>
            <Route path="/register" element={<RegisterPage />} />
          </Route>
          <Route path="/verify-email" element={<VerifyEmailPage />} />
          <Route path="/reset-password" element={<ResetPasswordPage />} />
          <Route path="/accept-invite" element={<AcceptInvitePage />} />
          <Route path="/" element={<LandingPage />} />
          <Route element={<RequireAuth />}>
            <Route element={<Layout />}>
              <Route path="/overview" element={<OverviewPage />} />
              <Route path="applications" element={<ApplicationsPage />} />
              <Route path="applications/:id" element={<ApplicationDetailPage />} />
              <Route path="logs" element={<LogsPage />} />
              <Route path="apm" element={<ApmPage />} />
              <Route path="infrastructure/*" element={<InfrastructurePage />} />
              <Route path="traces" element={<TracesPage />} />
              <Route path="traces/:traceId" element={<TraceDetailPage />} />
              <Route path="metrics" element={<MetricsPage />} />
              <Route path="alerts" element={<AlertsPage />} />
              <Route path="security" element={<SecurityPage />} />
              <Route path="incidents" element={<IncidentsPage />} />
              <Route path="settings" element={<SettingsPage />} />
              <Route path="admin/*" element={<AdminPages />} />
            </Route>
          </Route>
          <Route path="*" element={<Navigate to="/" replace />} />
        </Routes>
      </BrowserRouter>
      <Toaster />
    </QueryClientProvider>
  )
}
