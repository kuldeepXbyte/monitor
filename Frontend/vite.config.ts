/// <reference types="vitest/config" />
import tailwindcss from '@tailwindcss/vite'
import react from '@vitejs/plugin-react'
import { createReadStream, existsSync } from 'node:fs'
import path from 'node:path'
import { defineConfig, type Plugin } from 'vite'

/** Development copy of what nginx does in Docker: serves the built agent packages (scripts/publish-agent.ps1) at /downloads/. */
const agentDownloads: Plugin = {
  name: 'agent-downloads',
  configureServer(server) {
    server.middlewares.use('/downloads', (req, res) => {
      const file = path.resolve(__dirname, '../dist/agent', path.basename((req.url ?? '').split('?')[0]))
      if (!existsSync(file) || file.endsWith('agent')) {
        // Without this the single-page fallback would answer 200 with HTML, and an installer would unpack that.
        res.statusCode = 404
        res.end('Not found. Build the agent packages with scripts/publish-agent.ps1.')
        return
      }
      res.setHeader('Content-Type', 'application/octet-stream')
      createReadStream(file).pipe(res)
    })
  },
}

// The browser only ever talks to its own origin; /api is proxied to the .NET API.
// /v1 (OpenTelemetry ingestion) is proxied too, so telemetry sent to this address also arrives, as it does behind nginx.
// That keeps the httpOnly refresh cookie first-party (SameSite=Strict) and avoids CORS entirely.
export default defineConfig({
  plugins: [react(), tailwindcss(), agentDownloads],
  // Production bundles ship minified and WITHOUT source maps, so customers' browsers never receive readable source.
  build: { sourcemap: false },
  server: {
    port: 3000,
    strictPort: true,
    proxy: Object.fromEntries(['/api', '/v1'].map((path) => [path, { target: process.env.API_TARGET ?? 'http://localhost:5157', changeOrigin: false }])),
  },
  test: {
    environment: 'jsdom',
    setupFiles: ['./src/test/setup.ts'],
    globals: true,
  },
})
