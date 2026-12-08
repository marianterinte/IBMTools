export async function loadDishes(fetcher = fetch) {
  const response = await fetcher('/api/dishes')
  if (!response.ok) throw new Error('The dishes could not be loaded.')
  const dishes = await response.json()
  if (!Array.isArray(dishes)) throw new Error('The API returned an invalid dish list.')
  return dishes
}
