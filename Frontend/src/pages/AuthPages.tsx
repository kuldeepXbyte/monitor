import { zodResolver } from '@hookform/resolvers/zod'
import { useEffect, useRef, useState, type ReactNode } from 'react'
import { useForm } from 'react-hook-form'
import { Link, useLocation, useNavigate, useSearchParams } from 'react-router-dom'
import { z } from 'zod'
import { CheckCircle2 } from 'lucide-react'
import { Button, Field, Logo } from '../components/ui'
import { api, errorCode, errorMessage } from '../lib/api'
import type { AuthResponse, InvitationPreview, RegisterResponse } from '../lib/types'
import { useAuth } from '../store/auth'

function Shell({ title, subtitle, children, footer }: { title: string; subtitle: string; children: ReactNode; footer: ReactNode }) {
  return (
    <div className="app-surface grid min-h-full lg:grid-cols-[1.05fr_1fr]">
      <aside className="relative hidden flex-col justify-between overflow-hidden bg-gradient-to-br from-[#1b1650] via-[#2a1f7a] to-[#4c2a9e] p-12 text-white lg:flex">
        <Logo />
        <div className="max-w-md">
          <h2 className="text-3xl font-semibold leading-tight tracking-tight">See your whole system in one place.</h2>
          <ul className="mt-6 space-y-3 text-sm text-white/80">
            {['Logs, traces and metrics through standard OpenTelemetry', 'Servers, containers and Kubernetes, live', 'Alerts and incidents before your customers notice'].map((line) => (
              <li key={line} className="flex items-center gap-2.5">
                <CheckCircle2 className="h-4 w-4 shrink-0 text-violet-300" aria-hidden />
                {line}
              </li>
            ))}
          </ul>
        </div>
        <p className="text-xs text-white/50">Observability for teams that ship.</p>
      </aside>
      <div className="grid place-items-center p-4">
        <div className="w-full max-w-sm">
          <div className="mb-6 lg:hidden">
            <Logo />
          </div>
          <div className="rounded-2xl border border-line bg-panel p-7 shadow-card">
            <h1 className="text-xl font-semibold tracking-tight">{title}</h1>
            <p className="mb-6 mt-1 text-[13px] text-muted">{subtitle}</p>
            {children}
          </div>
          <p className="mt-5 text-center text-xs text-muted">{footer}</p>
        </div>
      </div>
    </div>
  )
}

const loginSchema = z.object({
  email: z.string().min(1, 'Email is required').email('Enter a valid email'),
  password: z.string().min(1, 'Password is required'),
  mfaCode: z.string().optional(),
})

const MFA_CODES = ['mfa_required', 'mfa_invalid', 'mfa_locked']
type LoginForm = z.infer<typeof loginSchema>

export function LoginPage() {
  const setSession = useAuth((s) => s.setSession)
  const [serverError, setServerError] = useState<string | null>(null)
  const [unverifiedEmail, setUnverifiedEmail] = useState<string | null>(null)
  const [needsMfa, setNeedsMfa] = useState(false)
  const {
    register,
    handleSubmit,
    formState: { errors, isSubmitting },
  } = useForm<LoginForm>({ resolver: zodResolver(loginSchema) })

  const onSubmit = handleSubmit(async (values) => {
    setServerError(null)
    setUnverifiedEmail(null)
    try {
      const { data } = await api.post<AuthResponse>('/auth/login', { ...values, mfaCode: values.mfaCode?.trim() || undefined })
      setSession(data) // <PublicOnly> performs the redirect once the session is set
    } catch (e) {
      const code = errorCode(e)
      if (code && MFA_CODES.includes(code)) {
        setNeedsMfa(true)
        // First prompt for the code is an instruction, not an error.
        setServerError(code === 'mfa_required' ? null : errorMessage(e))
        return
      }
      setServerError(errorMessage(e))
      if (code === 'email_not_verified') setUnverifiedEmail(values.email)
    }
  })

  return (
    <Shell
      title="Sign in"
      subtitle="Welcome back. Sign in to your workspace."
      footer={
        <>
          New to dSecure?{' '}
          <Link to="/register" className="text-accent hover:underline">
            Create an account
          </Link>
        </>
      }
    >
      <form onSubmit={onSubmit} noValidate className="space-y-3">
        <Field label="Email" type="email" autoComplete="email" error={errors.email?.message} {...register('email')} />
        <Field label="Password" type="password" autoComplete="current-password" error={errors.password?.message} {...register('password')} />
        {needsMfa && (
          <div>
            <Field
              label="Authentication code"
              inputMode="text"
              autoComplete="one-time-code"
              autoFocus
              placeholder="6-digit code or recovery code"
              {...register('mfaCode')}
            />
            <p className="mt-1 text-[11px] text-muted">Open your authenticator app, or use one of your recovery codes.</p>
          </div>
        )}
        <div className="text-right text-xs">
          <Link to="/forgot-password" className="text-accent hover:underline">
            Forgot password?
          </Link>
        </div>
        {serverError && (
          <p role="alert" className="text-xs text-red-500">
            {serverError}
          </p>
        )}
        {unverifiedEmail && <ResendVerification email={unverifiedEmail} />}
        <Button type="submit" variant="primary" loading={isSubmitting} className="w-full">
          Sign in
        </Button>
      </form>
    </Shell>
  )
}

const registerSchema = z.object({
  displayName: z.string().trim().min(1, 'Your name is required').max(120),
  organizationName: z.string().trim().min(1, 'Organization name is required').max(120),
  email: z.string().min(1, 'Email is required').email('Enter a valid email'),
  password: z.string().min(8, 'Use at least 8 characters').max(128),
})
type RegisterForm = z.infer<typeof registerSchema>

export function RegisterPage() {
  const [serverError, setServerError] = useState<string | null>(null)
  const [done, setDone] = useState<RegisterResponse | null>(null)
  const {
    register,
    handleSubmit,
    formState: { errors, isSubmitting },
  } = useForm<RegisterForm>({ resolver: zodResolver(registerSchema) })

  const onSubmit = handleSubmit(async (values) => {
    setServerError(null)
    try {
      // Registering does not sign you in: the account is activated by the link we email.
      const { data } = await api.post<RegisterResponse>('/auth/register', values)
      setDone(data)
    } catch (e) {
      setServerError(errorMessage(e))
    }
  })

  if (done)
    return (
      <Shell
        title={done.verificationRequired ? 'Check your email' : 'Account created'}
        subtitle={done.verificationRequired ? `We sent a verification link to ${done.email}.` : 'You can sign in now.'}
        footer={
          <Link to="/login" className="text-accent hover:underline">
            Go to sign in
          </Link>
        }
      >
        {done.verificationRequired ? (
          <div className="space-y-3 text-xs text-muted">
            <p>Open the link in that email to activate your account, then sign in. The link expires in 24 hours.</p>
            <ResendVerification email={done.email} label="Didn’t get it? Send it again" />
          </div>
        ) : (
          <Link to="/login">
            <Button variant="primary" className="w-full">
              Sign in
            </Button>
          </Link>
        )}
      </Shell>
    )

  return (
    <Shell
      title="Create your account"
      subtitle="You’ll be the owner of a new organization."
      footer={
        <>
          Already have an account?{' '}
          <Link to="/login" className="text-accent hover:underline">
            Sign in
          </Link>
        </>
      }
    >
      <form onSubmit={onSubmit} noValidate className="space-y-3">
        <Field label="Your name" autoComplete="name" error={errors.displayName?.message} {...register('displayName')} />
        <Field label="Organization name" autoComplete="organization" error={errors.organizationName?.message} {...register('organizationName')} />
        <Field label="Work email" type="email" autoComplete="email" error={errors.email?.message} {...register('email')} />
        <Field label="Password" type="password" autoComplete="new-password" error={errors.password?.message} {...register('password')} />
        {serverError && (
          <p role="alert" className="text-xs text-red-500">
            {serverError}
          </p>
        )}
        <Button type="submit" variant="primary" loading={isSubmitting} className="w-full">
          Create account
        </Button>
      </form>
    </Shell>
  )
}

/** Asks the API to email a fresh verification link. The API answers the same way whether or not the address exists. */
function ResendVerification({ email, label = 'Resend verification email' }: { email: string; label?: string }) {
  const [state, setState] = useState<'idle' | 'sending' | 'sent' | 'error'>('idle')
  const send = async () => {
    setState('sending')
    try {
      await api.post('/auth/resend-verification', { email })
      setState('sent')
    } catch {
      setState('error')
    }
  }
  if (state === 'sent') return <p className="text-xs text-muted">If that account still needs verifying, a new link is on its way.</p>
  return (
    <div className="space-y-1">
      <Button type="button" onClick={send} loading={state === 'sending'} className="w-full">
        {label}
      </Button>
      {state === 'error' && (
        <p role="alert" className="text-xs text-red-500">
          Could not send it right now. Try again in a minute.
        </p>
      )}
    </div>
  )
}

/** Landing page of the emailed link: /verify-email?token=… */
export function VerifyEmailPage() {
  const [params] = useSearchParams()
  const token = params.get('token')
  const [state, setState] = useState<'verifying' | 'ok' | 'error'>(token ? 'verifying' : 'error')
  const [message, setMessage] = useState('This verification link is invalid or has expired.')
  const started = useRef(false)

  useEffect(() => {
    if (!token || started.current) return
    started.current = true
    api
      .post('/auth/verify-email', { token })
      .then(() => setState('ok'))
      .catch((e) => {
        setMessage(errorMessage(e))
        setState('error')
      })
  }, [token])

  return (
    <Shell
      title={state === 'ok' ? 'Email verified' : state === 'verifying' ? 'Verifying your email…' : 'Verification failed'}
      subtitle={state === 'ok' ? 'Your account is active.' : state === 'verifying' ? 'One moment.' : message}
      footer={
        state === 'error' ? (
          <>
            Sign in to request a new link, or{' '}
            <Link to="/register" className="text-accent hover:underline">
              create an account
            </Link>
          </>
        ) : null
      }
    >
      <Link to="/login">
        <Button variant="primary" className="w-full" disabled={state === 'verifying'}>
          Go to sign in
        </Button>
      </Link>
    </Shell>
  )
}

// ------------------------------------------------------------------ password recovery

const forgotSchema = z.object({ email: z.string().min(1, 'Email is required').email('Enter a valid email') })

export function ForgotPasswordPage() {
  const [sent, setSent] = useState(false)
  const [serverError, setServerError] = useState<string | null>(null)
  const {
    register,
    handleSubmit,
    formState: { errors, isSubmitting },
  } = useForm<z.infer<typeof forgotSchema>>({ resolver: zodResolver(forgotSchema) })

  const onSubmit = handleSubmit(async (values) => {
    setServerError(null)
    try {
      await api.post('/auth/forgot-password', values)
      setSent(true)
    } catch (e) {
      setServerError(errorMessage(e))
    }
  })

  return (
    <Shell
      title={sent ? 'Check your email' : 'Reset your password'}
      subtitle={sent ? 'If an account exists for that address, a reset link is on its way. It expires in an hour.' : 'Enter your email and we’ll send you a link to choose a new password.'}
      footer={
        <Link to="/login" className="text-accent hover:underline">
          Back to sign in
        </Link>
      }
    >
      {!sent && (
        <form onSubmit={onSubmit} noValidate className="space-y-3">
          <Field label="Email" type="email" autoComplete="email" error={errors.email?.message} {...register('email')} />
          {serverError && (
            <p role="alert" className="text-xs text-red-500">
              {serverError}
            </p>
          )}
          <Button type="submit" variant="primary" loading={isSubmitting} className="w-full">
            Send reset link
          </Button>
        </form>
      )}
    </Shell>
  )
}

const passwordRule = z.string().min(8, 'Use at least 8 characters').max(128)
const resetSchema = z
  .object({ password: passwordRule, confirm: z.string() })
  .refine((v) => v.password === v.confirm, { message: 'Passwords do not match', path: ['confirm'] })

/** Landing page of the emailed link: /reset-password?token=… */
export function ResetPasswordPage() {
  const [params] = useSearchParams()
  const token = params.get('token')
  const [done, setDone] = useState(false)
  const [serverError, setServerError] = useState<string | null>(null)
  const {
    register,
    handleSubmit,
    formState: { errors, isSubmitting },
  } = useForm<z.infer<typeof resetSchema>>({ resolver: zodResolver(resetSchema) })

  const onSubmit = handleSubmit(async (values) => {
    setServerError(null)
    try {
      await api.post('/auth/reset-password', { token, newPassword: values.password })
      setDone(true)
    } catch (e) {
      setServerError(errorMessage(e))
    }
  })

  if (!token)
    return (
      <Shell title="Link not valid" subtitle="This reset link is incomplete." footer={<Link to="/forgot-password" className="text-accent hover:underline">Request a new link</Link>}>
        <Link to="/login">
          <Button className="w-full">Back to sign in</Button>
        </Link>
      </Shell>
    )

  return (
    <Shell
      title={done ? 'Password changed' : 'Choose a new password'}
      subtitle={done ? 'You were signed out everywhere. Sign in with your new password.' : 'Pick a password you don’t use anywhere else.'}
      footer={
        serverError ? (
          <Link to="/forgot-password" className="text-accent hover:underline">
            Request a new link
          </Link>
        ) : null
      }
    >
      {done ? (
        <Link to="/login">
          <Button variant="primary" className="w-full">
            Go to sign in
          </Button>
        </Link>
      ) : (
        <form onSubmit={onSubmit} noValidate className="space-y-3">
          <Field label="New password" type="password" autoComplete="new-password" error={errors.password?.message} {...register('password')} />
          <Field label="Confirm new password" type="password" autoComplete="new-password" error={errors.confirm?.message} {...register('confirm')} />
          {serverError && (
            <p role="alert" className="text-xs text-red-500">
              {serverError}
            </p>
          )}
          <Button type="submit" variant="primary" loading={isSubmitting} className="w-full">
            Set new password
          </Button>
        </form>
      )}
    </Shell>
  )
}

// ------------------------------------------------------------------ team invitation

const newAccountSchema = z.object({ displayName: z.string().trim().min(1, 'Your name is required').max(120), password: passwordRule })

/** Landing page of the emailed invitation: /accept-invite?token=… Works signed out (new or existing account) and signed in. */
export function AcceptInvitePage() {
  const [params] = useSearchParams()
  const token = params.get('token') ?? ''
  const location = useLocation()
  const navigate = useNavigate()
  const { status, user, setSession, clear } = useAuth()
  const [preview, setPreview] = useState<InvitationPreview | null>(null)
  const [error, setError] = useState<string | null>(token ? null : 'This invitation link is incomplete.')
  const [busy, setBusy] = useState(false)
  const [created, setCreated] = useState(false)
  const {
    register,
    handleSubmit,
    formState: { errors },
  } = useForm<z.infer<typeof newAccountSchema>>({ resolver: zodResolver(newAccountSchema) })

  useEffect(() => {
    if (!token) return
    api
      .get<InvitationPreview>('/invitations/preview', { params: { token } })
      .then((r) => setPreview(r.data))
      .catch((e) => setError(errorMessage(e)))
  }, [token])

  // Signed in as the invited address: accept, then move the session into the new organization.
  async function joinAsSignedInUser() {
    setBusy(true)
    setError(null)
    try {
      const { data } = await api.post<{ organizationId: string }>('/invitations/accept', { token })
      const switched = await api.post<AuthResponse>('/auth/switch-organization', { organizationId: data.organizationId })
      setSession(switched.data)
      navigate('/overview', { replace: true })
    } catch (e) {
      setError(errorMessage(e))
      setBusy(false)
    }
  }

  const createAccount = handleSubmit(async (values) => {
    setBusy(true)
    setError(null)
    try {
      await api.post('/invitations/accept-new-account', { token, ...values })
      setCreated(true)
    } catch (e) {
      setError(errorMessage(e))
    } finally {
      setBusy(false)
    }
  })

  const here = location.pathname + location.search
  const loginLink = (
    <Link to="/login" state={{ from: here }}>
      <Button variant="primary" className="w-full">
        Sign in to accept
      </Button>
    </Link>
  )

  if (error && !preview)
    return (
      <Shell title="Invitation not available" subtitle={error} footer={<Link to="/login" className="text-accent hover:underline">Go to sign in</Link>}>
        <p className="text-xs text-muted">Ask the person who invited you to send a new invitation.</p>
      </Shell>
    )
  if (!preview || status === 'loading') return <Shell title="Loading invitation…" subtitle="One moment." footer={null}><Button disabled className="w-full">Please wait</Button></Shell>

  const title = `Join ${preview.organizationName}`
  const subtitle = `${preview.invitedBy} invited ${preview.email} to join as ${preview.role}.`

  if (created)
    return (
      <Shell title="Account created" subtitle={`You can now sign in to ${preview.organizationName}.`} footer={null}>
        <Link to="/login" state={{ from: '/overview' }}>
          <Button variant="primary" className="w-full">
            Go to sign in
          </Button>
        </Link>
      </Shell>
    )

  if (status === 'authenticated') {
    if (user?.email.toLowerCase() !== preview.email.toLowerCase())
      return (
        <Shell title={title} subtitle={subtitle} footer={null}>
          <p className="mb-3 text-xs text-muted">
            You are signed in as {user?.email}, but this invitation is for {preview.email}. Sign out, then open the link again.
          </p>
          <Button
            className="w-full"
            onClick={async () => {
              try {
                await api.post('/auth/logout')
              } finally {
                clear()
              }
            }}
          >
            Sign out
          </Button>
        </Shell>
      )
    return (
      <Shell title={title} subtitle={subtitle} footer={null}>
        {error && (
          <p role="alert" className="mb-3 text-xs text-red-500">
            {error}
          </p>
        )}
        <Button variant="primary" className="w-full" loading={busy} onClick={joinAsSignedInUser}>
          Join {preview.organizationName}
        </Button>
      </Shell>
    )
  }

  return (
    <Shell title={title} subtitle={subtitle} footer={null}>
      {preview.accountExists ? (
        <div className="space-y-3">
          <p className="text-xs text-muted">{preview.email} already has a dSecure account. Sign in with it to accept.</p>
          {loginLink}
        </div>
      ) : (
        <form onSubmit={createAccount} noValidate className="space-y-3">
          <Field label="Email" value={preview.email} readOnly disabled />
          <Field label="Your name" autoComplete="name" error={errors.displayName?.message} {...register('displayName')} />
          <Field label="Password" type="password" autoComplete="new-password" error={errors.password?.message} {...register('password')} />
          {error && (
            <p role="alert" className="text-xs text-red-500">
              {error}
            </p>
          )}
          <Button type="submit" variant="primary" loading={busy} className="w-full">
            Create account and join
          </Button>
        </form>
      )}
    </Shell>
  )
}
