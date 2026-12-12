# OpenScanner web client

The dashboard uses React, TypeScript and Vite. Follow the [development guide](../docs/development.md#client-development) to start the server and client together.

Run these commands from `client/` after `npm ci`.

| Command | Purpose |
|---|---|
| `npm run dev` | Start Vite with API and WebSocket requests forwarded to port 5212. |
| `npm run build` | Type-check and build the production client. |
| `npm run lint` | Run ESLint. |
| `npm test -- --run` | Run Vitest once. |
| `npm run test:e2e` | Run Playwright tests. |

See [Screenshots](../docs/development.md#screenshots) to refresh the images used in the README and user guide.
