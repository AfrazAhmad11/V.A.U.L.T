import axios from 'axios'

/**
 * API Service Layer
 * 
 * Centralized configuration for all outgoing HTTP requests.
 * Features:
 * 1. Automatic JWT injection from LocalStorage.
 * 2. Unified BaseURL management for easy deployment switching.
 * 3. Error interceptor hooks (placeholder for global error handling).
 */
export const BACKEND_URL = (import.meta.env.VITE_BACKEND_URL ||
  (import.meta.env.DEV ? 'http://localhost:5223' : '')).replace(/\/$/, '')
export const PUBLIC_DEMO = import.meta.env.VITE_PUBLIC_DEMO === 'true'
export const PREVIEW_ONLY = import.meta.env.VITE_PREVIEW_ONLY === 'true'

const API = axios.create({
  baseURL: BACKEND_URL + '/api',
  timeout: 90000, // Allow a free Render instance to wake; never retry writes automatically.
})

// Attach JWT token to every request automatically
API.interceptors.request.use((config) => {
  const token = localStorage.getItem('token')
  if (token) {
    config.headers.Authorization = `Bearer ${token}`
  }
  return config
})

export default API
