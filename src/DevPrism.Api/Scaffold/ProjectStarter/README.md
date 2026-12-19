# .NET + React starter

This project has a minimal ASP.NET Core API (`api/`) and a React frontend with Vite (`web/`). The frontend checks `/api/health` through the Vite proxy.

Run the API with the .NET 10 SDK:

```sh
dotnet run --project api/Starter.Api.csproj -- --urls http://127.0.0.1:5080
```

In another terminal, use Node.js 24 and open the local URL reported by Vite:

```sh
cd web
npm ci
npm run dev
```
