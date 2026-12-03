import { defineConfig, loadEnv } from 'vite'
import react from '@vitejs/plugin-react'

// https://vite.dev/config/
export default defineConfig(({ mode, command }) => {
  const env = { ...loadEnv(mode, process.cwd(), ''), ...process.env }
  if (command === 'build') {
    const previewOnly = env.VITE_PREVIEW_ONLY === 'true'
    if (env.VERCEL && env.VITE_PUBLIC_DEMO !== 'true') {
      throw new Error('Vercel deployment requires VITE_PUBLIC_DEMO=true.')
    }
    if (previewOnly && env.VITE_PUBLIC_DEMO !== 'true') {
      throw new Error('Frontend-only preview requires VITE_PUBLIC_DEMO=true.')
    }
    if (!previewOnly) {
      const origin = new URL(env.VITE_BACKEND_URL || 'invalid:')
      if (origin.protocol !== 'https:' || origin.pathname !== '/' ||
          origin.search || origin.hash || origin.username || origin.password ||
          origin.hostname === 'localhost' || origin.hostname === '127.0.0.1') {
        throw new Error('Production build requires VITE_BACKEND_URL as an HTTPS backend origin.')
      }
    }
  }
  return { plugins: [react()] }
})
