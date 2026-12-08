import React, { useEffect, useState } from 'react'
import { createRoot } from 'react-dom/client'
import { loadDishes } from './dishes.js'

function App() {
  const [dishes, setDishes] = useState(null)
  const [failed, setFailed] = useState(false)
  useEffect(() => {
    const abort = new AbortController()
    loadDishes(path => fetch(path, { signal: abort.signal })).then(setDishes, () => {
      if (!abort.signal.aborted) setFailed(true)
    })
    return () => abort.abort()
  }, [])

  return <main>
    <h1>DishRating</h1>
    <h2>Dishes</h2>
    {failed ? <p role="alert">The dishes could not be loaded.</p> : dishes === null ? <p role="status">Loading dishes…</p>
      : dishes.length === 0 ? <p>No dishes yet.</p> : <ul>{dishes.map(dish => <li key={dish.id}>{dish.name}</li>)}</ul>}
  </main>
}

createRoot(document.getElementById('root')).render(<App />)
