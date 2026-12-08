# DishRating starter

The .NET API serves a small in-memory dish list; the React app reads it through Vite’s development proxy. There is no database or authentication in the starter.

Run `dotnet run --project api/DishRating.Api.csproj --urls http://localhost:5080` and, in a second terminal, `npm ci` followed by `npm run dev` from `web`.

Verification: `dotnet build api/DishRating.Api.csproj`, then `npm run build` and `npm test` from `web`. Prism also checks `/api/health` and `/api/dishes` against a running API in its offline bootstrap profile.
