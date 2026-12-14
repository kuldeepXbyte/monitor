/// <reference types="vitest/config" />
import tailwindcss from '@tailwindcss/vite'
import react from '@vitejs/plugin-react'
import { defineConfig } from 'vite'

// The browser only ever talks to its own origin; /api is proxied to the .NET API.
// That keeps the httpOnly refresh cookie first-party (SameSite=Strict) and avoids CORS entirely.
export default defineConfig({
  plugins: [react(), tailwindcss()],
  // Production bundles ship minified and WITHOUT source maps, so customers' browsers never receive readable source.
  build: { sourcemap: false },
  server: {
    port: 3000,
    strictPort: true,
    proxy: { '/api': { target: process.env.API_TARGET ?? 'http://localhost:5157', changeOrigin: false } },
  },
  test: {
    environment: 'jsdom',
    setupFiles: ['./src/test/setup.ts'],
    globals: true,
  },
})
