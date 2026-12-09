# Gideon UI - Cloudflare Worker

This is the Cloudflare Worker configuration for serving the Gideon UI application at `gideon.wiserraven.org`.

## Overview

The Gideon UI Cloudflare worker:
- Serves static assets from the built nuravencorpllm.client application
- Proxies API requests to the NuRavenCorpLLM backend
- Handles preflight CORS requests
- Routes requests to `/api`, `/hubs`, `/agent`, and `/v1` to the backend

## Deployment

### Prerequisites
- Wrangler CLI installed (`npm install -g wrangler`)
- Cloudflare account with appropriate permissions
- Built client assets (`npm run build` in `../../nuravencorpllm.client`)

### Environment Variables

Set the following in `wrangler.jsonc` or via Cloudflare dashboard:

- `API_ORIGIN`: The origin URL of the NuRavenCorpLLM backend API
  - Development: `http://localhost:7229`
  - Production: `https://nuravencorpllm-api-wiserraven.ondigitalocean.app`

### Build & Deploy

```bash
# Build the client first
cd ../../nuravencorpllm.client
npm run build
cd ../../cloudflare/gideon-ui

# Deploy to Cloudflare
wrangler deploy
```

## Routing

The worker routes requests as follows:

1. **API Requests** (paths starting with `/api`, `/hubs`, `/agent`, `/v1`):
   - Forward to `API_ORIGIN`
   - Special handling for legacy `/ai` POST requests (mapped to `/api/ai/command`)

2. **Preflight Requests** (OPTIONS method):
   - Return 204 with CORS headers

3. **Static Assets** (all other paths):
   - Serve from the ASSETS binding (built client files)
   - Fallback to `index.html` for SPA routing

## Troubleshooting

### API requests return 500
Check that `API_ORIGIN` is set correctly and the backend is reachable:
```bash
curl -I https://nuravencorpllm-api-wiserraven.ondigitalocean.app/api/health
```

### Static assets not loading
Verify that the client has been built:
```bash
ls -la ../../nuravencorpllm.client/dist/
```

### CORS errors in browser
The worker should handle preflight requests. If you see CORS errors, check the browser's Network tab for the OPTIONS request response.

## Configuration

See `wrangler.jsonc` for the full configuration. Key settings:

```jsonc
{
  "name": "gideon-ui",
  "site": {
    "bucket": "../../nuravencorpllm.client/dist"
  },
  "routes": [
    { "pattern": "gideon.wiserraven.org/*", "zone_name": "wiserraven.org" }
  ]
}
```

The site bucket path is relative to the wrangler.jsonc file location (`cloudflare/gideon-ui/`).
