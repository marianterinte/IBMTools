import React, { useEffect, useState } from 'react'
import { createRoot } from 'react-dom/client'

const projectName = __PROJECT_NAME__

function App() {
  const [health, setHealth] = useState('Se verifică API-ul .NET…')
  useEffect(() => {
    const controller = new AbortController()
    async function checkApi() {
      try {
        const response = await fetch('/api/health', { signal: controller.signal, cache: 'no-store' })
        const result = response.ok ? await response.json() : null
        setHealth(result?.status === 'ok' ? 'API-ul .NET răspunde' : 'API-ul .NET nu este disponibil')
      } catch {
        if (!controller.signal.aborted) setHealth('API-ul .NET nu este disponibil')
      }
    }
    void checkApi()
    return () => controller.abort()
  }, [])

  return <main style={{ maxWidth: '42rem', margin: '12vh auto', padding: '0 1.5rem', fontFamily: 'system-ui, sans-serif' }}>
    <h1>Bun venit la: {projectName}</h1>
    <p>Aplicația React rulează.</p>
    <p role="status">{health}</p>
  </main>
}

createRoot(document.getElementById('root')).render(<App />)
