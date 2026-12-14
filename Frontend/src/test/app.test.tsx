import { render, screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import axios from 'axios'
import { MemoryRouter } from 'react-router-dom'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { api, refreshSession } from '../lib/api'
import type { AuthResponse } from '../lib/types'
import { LoginPage } from '../pages/AuthPages'
import LandingPage from '../pages/LandingPage'
import { useAuth } from '../store/auth'
import { useUi } from '../store/ui'

const session: AuthResponse = {
  accessToken: 'tok',
  expiresAt: new Date(Date.now() + 900_000).toISOString(),
  user: { id: 'u1', email: 'a@b.co', displayName: 'Ann', organizationId: 'o1', organizationName: 'Acme', role: 'Owner', mfaEnabled: false },
}

beforeEach(() => {
  vi.restoreAllMocks()
  useAuth.setState({ accessToken: null, user: null, status: 'anonymous' })
  useUi.getState().setTheme('dark')
})

describe('LoginPage', () => {
  const setup = () =>
    render(
      <MemoryRouter>
        <LoginPage />
      </MemoryRouter>,
    )

  it('validates fields before calling the API', async () => {
    const post = vi.spyOn(api, 'post')
    setup()
    await userEvent.type(screen.getByLabelText('Email'), 'not-an-email')
    await userEvent.click(screen.getByRole('button', { name: 'Sign in' }))
    expect(await screen.findByText('Enter a valid email')).toBeInTheDocument()
    expect(screen.getByText('Password is required')).toBeInTheDocument()
    expect(post).not.toHaveBeenCalled()
  })

  it('shows the server message on failure and stores the session on success', async () => {
    const post = vi
      .spyOn(api, 'post')
      .mockRejectedValueOnce(Object.assign(new axios.AxiosError('x'), { isAxiosError: true, response: { status: 401, data: { title: 'Invalid email or password.' } } }))
      .mockResolvedValueOnce({ data: session })
    setup()
    await userEvent.type(screen.getByLabelText('Email'), 'a@b.co')
    await userEvent.type(screen.getByLabelText('Password'), 'wrong')
    await userEvent.click(screen.getByRole('button', { name: 'Sign in' }))
    expect(await screen.findByRole('alert')).toHaveTextContent('Invalid email or password.')

    await userEvent.clear(screen.getByLabelText('Password'))
    await userEvent.type(screen.getByLabelText('Password'), 'right-password')
    await userEvent.click(screen.getByRole('button', { name: 'Sign in' }))
    await waitFor(() => expect(useAuth.getState().status).toBe('authenticated'))
    expect(useAuth.getState().accessToken).toBe('tok')
    expect(post).toHaveBeenCalledTimes(2)
  })
})

describe('LandingPage', () => {
  it('presents the public workspace entry points', () => {
    render(
      <MemoryRouter>
        <LandingPage />
      </MemoryRouter>,
    )
    expect(screen.getByRole('heading', { name: /See the whole system/i })).toBeInTheDocument()
    expect(screen.getAllByRole('link', { name: /Create your workspace|Start with NexGuard|Start free/i }).length).toBeGreaterThan(0)
  })

  it('switches the landing page between light and dark themes', async () => {
    useUi.getState().setTheme('light')
    render(
      <MemoryRouter>
        <LandingPage />
      </MemoryRouter>,
    )

    await userEvent.click(screen.getByRole('button', { name: 'Switch to dark theme' }))
    expect(document.documentElement).toHaveClass('dark')

    await userEvent.click(screen.getByRole('button', { name: 'Switch to light theme' }))
    expect(document.documentElement).not.toHaveClass('dark')
  })
})

describe('refreshSession', () => {
  it('shares one in-flight request between concurrent callers (refresh tokens rotate)', async () => {
    const post = vi.spyOn(axios, 'post').mockResolvedValue({ data: session })
    const [a, b, c] = await Promise.all([refreshSession(), refreshSession(), refreshSession()])
    expect(post).toHaveBeenCalledTimes(1)
    expect(a).toBe(b)
    expect(b).toBe(c)
    expect(useAuth.getState().status).toBe('authenticated')
  })

  it('marks the user anonymous when the refresh cookie is rejected', async () => {
    vi.spyOn(axios, 'post').mockRejectedValue(new Error('401'))
    expect(await refreshSession()).toBeNull()
    expect(useAuth.getState().status).toBe('anonymous')
  })
})
