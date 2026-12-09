# Gideon UI Deployment Guide

This guide explains how to deploy Gideon UI to `gideon.wiseraven.org` using Cloudflare Workers and DigitalOcean App Platform.

## Quick Start

### Prerequisites
- Node.js 18+ installed
- Wrangler CLI installed: `npm install -g wrangler`
- Cloudflare account access
- DigitalOcean account for backend API

### Deploy in 3 Steps

**Windows (PowerShell):**
```powershell
.\Deploy-Gideon.ps1 -Environment production
```

**macOS/Linux (Bash):**
```bash
chmod +x ./deploy-gideon.sh
./deploy-gideon.sh production
```

**Manual Steps:**
```bash
# 1. Build client
cd nuravencorpllm.client
npm install && npm run build
cd ..

# 2. Deploy to Cloudflare
cd cloudflare/gideon-ui
wrangler deploy --env production
cd ../..

# 3. Verify
curl -I https://gideon.wiseraven.org/
```

## Architecture

```
┌─────────────────────────────────────────────────────────────┐
│                    Browser                                  │
│            https://gideon.wiseraven.org                    │
└───────────────────────┬─────────────────────────────────────┘
                        │
                        │ HTTPS Request
                        ▼
┌──────────────────────────────────────────────────────────────┐
│        Cloudflare Worker (gideon-ui)                         │
│  ┌────────────────────────────────────────────────────────┐  │
│  │ Static Assets (index.html, JS, CSS, images)           │  │
│  │ From: cloudflare/gideon-ui/dist (built from client)   │  │
│  └────────────────────────────────────────────────────────┘  │
│  ┌────────────────────────────────────────────────────────┐  │
│  │ Request Router                                         │  │
│  │  • /api/* → Backend API                               │  │
│  │  • /hubs/* → WebSocket/SignalR hub                    │  │
│  │  • /agent/* → Agent endpoints                         │  │
│  │  • /v1/* → OpenAI-compatible endpoints                │  │
│  │  • /* → Static assets (with index.html SPA fallback)  │  │
│  └────────────────────────────────────────────────────────┘  │
└──────────────────┬──────────────────────────────────────────┘
                   │ API Proxy
                   ▼
        ┌──────────────────────────────┐
        │ DigitalOcean App Platform    │
        │ nuravencorpllm-api           │
        │ https://                     │
        │ nuravencorpllm-api-wiserraven│
        │ .ondigitalocean.app          │
        │                              │
        │ • Authentication             │
        │ • Conversations              │
        │ • LLM Operations             │
        │ • RAG/Knowledge Base         │
        └──────────────────────────────┘
```

## Component Details

### Frontend (Cloudflare)

**Location:** `cloudflare/gideon-ui/`

**Components:**
- `wrangler.jsonc` — Worker configuration
- `src/index.ts` — Request routing and proxy logic
- `dist/` — Static assets from client build

**Domain:** `gideon.wiseraven.org`

**DNS Configuration:** ALIAS/CNAME to Cloudflare edge network

### Client Application

**Location:** `nuravencorpllm.client/`

**Build:** `npm run build` generates `dist/` directory

**Technology:**
- React 19
- Vite (build tool)
- React Router (SPA routing)
- TanStack React Query (data fetching)
- Zustand (state management)

**Environment:** `.env.production`
```env
VITE_API_URL=https://nuravencorpllm-api-wiserraven.ondigitalocean.app
VITE_DISABLE_HTTPS_CERTS=true
```

### Backend API

**Location:** `NuRavenCorpLLM.Server/`

**Configuration:** `do_app_spec.yaml`

**Component Name:** `nuravencorpllm-api`

**Service Details:**
```yaml
docker_path: NuRavenCorpLLM.Server/Dockerfile
port: 8080 (internal)
url: https://nuravencorpllm-api-wiserraven.ondigitalocean.app
health_check: /api/health
auto_deploy: true (on main branch push)
```

**Key Endpoints:**
- `POST /api/auth/login` — User authentication
- `POST /api/conversations` — Create conversation
- `GET /api/conversations/{id}/messages` — Get messages
- `POST /api/conversations/{id}/messages` — Send message
- `GET /api/health` — Health check

## Deployment Workflow

### 1. Local Development

```bash
# Start client dev server
cd nuravencorpllm.client
npm install
npm run dev

# Backend proxied to localhost:7229 (see vite.config.js)
# API calls go to http://localhost:7229/api
```

### 2. Build for Production

```bash
cd nuravencorpllm.client
npm install
npm run build

# Output: dist/ directory with optimized assets
# index.html, JS chunks, CSS, etc.
```

### 3. Deploy to Cloudflare

```bash
cd cloudflare/gideon-ui
wrangler deploy --env production

# Verifies:
# • Site bucket path correct
# • API_ORIGIN environment variable set
# • Route pattern matches gideon.wiseraven.org
```

### 4. Verify Deployment

```bash
# Check static assets load
curl -I https://gideon.wiseraven.org/

# Check API proxy
curl -I https://gideon.wiseraven.org/api/health

# Test in browser
# Navigate to https://gideon.wiseraven.org/
# Check Network tab for successful /api calls
```

## Configuration

### Cloudflare Worker (`wrangler.jsonc`)

```jsonc
{
  "name": "gideon-ui",
  "site": {
    "bucket": "../../nuravencorpllm.client/dist"
  },
  "routes": [{
    "pattern": "gideon.wiseraven.org/*",
    "zone_name": "wiseraven.org"
  }],
  "vars": {
    "API_ORIGIN": "https://nuravencorpllm-api-wiserraven.ondigitalocean.app"
  }
}
```

### Client Environment (`.env.production`)

```env
VITE_API_URL=https://nuravencorpllm-api-wiserraven.ondigitalocean.app
VITE_DISABLE_HTTPS_CERTS=true
```

### DigitalOcean App Spec (`do_app_spec.yaml`)

```yaml
domains:
- domain: gideon.wiseraven.org
  type: ALIAS
  zone: wiseraven.org

services:
- name: nuravencorpllm-api
  source_dir: NuRavenCorpLLM.Server
  github:
    repo: NuRavenCorp/NuRavenCorpLLM
    branch: main
    deploy_on_push: true
  health_check:
    http_path: /api/health
```

## Authentication Flow

1. User navigates to `https://gideon.wiseraven.org/`
2. Cloudflare worker serves React app from static assets
3. React app renders LoginPage
4. User enters email/password
5. Frontend calls `POST /api/auth/login`
6. Cloudflare worker proxies to backend
7. Backend validates credentials, returns JWT token
8. Frontend stores token in `localStorage.accessToken`
9. Subsequent API calls include: `Authorization: Bearer ${token}`
10. Cloudflare worker passes through Authorization header
11. Backend validates token, processes request

**Key File:** `nuravencorpllm.client/src/lib/neurocentricAuth.js`

## Troubleshooting

### "Cannot read property 'API_ORIGIN' of undefined"
Cloudflare worker's `API_ORIGIN` is not set.

**Fix:**
```bash
# Update wrangler.jsonc
wrangler deploy --env production
# or manually set in Cloudflare dashboard
```

### Assets return 404
Client build missing or outdated.

**Fix:**
```bash
cd nuravencorpllm.client
rm -rf dist node_modules
npm install && npm run build
cd ../cloudflare/gideon-ui
wrangler deploy
```

### "Network error" on login
Backend API unreachable.

**Check:**
```bash
curl -I https://nuravencorpllm-api-wiserraven.ondigitalocean.app/api/health
# Should return 200 OK
```

**Fix:** Check DigitalOcean app logs:
- Dashboard → Apps → nuravencorpllm → Logs

### CORS errors in browser
Cloudflare worker not proxying correctly.

**Check:**
- Browser DevTools → Network → find failed request
- Look for `OPTIONS` preflight request
- Verify `Access-Control-Allow-Origin` header in response

### Token not persisting after refresh
localStorage might be disabled or cleared.

**Check:**
- Browser DevTools → Application → Local Storage
- Look for `accessToken` and `authUser`

**Fix:** Auto-login should handle expiration (see `AuthContext.jsx`)

## Performance Optimization

### Static Assets
- Cloudflare caches all static assets globally
- Cache-busting via hash in filename (Vite handles this)
- TTL: 1 year for versioned assets

### API Requests
- Bypass cache (Authorization header prevents caching)
- Keep-alive for database connections
- Backend on DigitalOcean (single instance, can scale)

### Bandwidth
- Gzip compression enabled by default
- Minified JS/CSS from production build
- Monitor Cloudflare Analytics → Cache → Hit Ratio

## Monitoring

### Frontend
**Cloudflare Dashboard:**
- Analytics Engine
- Request logs
- Cache hit ratio
- Real User Monitoring (RUM)

### Backend
**DigitalOcean Dashboard:**
- App Metrics (CPU, Memory, Disk)
- Logs (Runtime, Build)
- Health check status

### Application
**In-App:**
- Gideon UI should show conversation history
- API calls logged in browser console
- Errors reported to Sentry (if configured)

## Rollback

If deployment breaks production:

```bash
# 1. Revert Git commit
git revert <commit-hash>

# 2. Rebuild and redeploy
./Deploy-Gideon.ps1 -Environment production

# Or manually:
cd nuravencorpllm.client && npm run build
cd ../cloudflare/gideon-ui && wrangler deploy --env production
```

**Alternative:** Use Cloudflare rollback feature
- Dashboard → Workers → gideon-ui → Deployments
- Select previous version → Rollback

## Git Workflow

### For Developers
1. Make changes in `nuravencorpllm.client/`
2. Test locally: `npm run dev`
3. Commit to feature branch
4. Create pull request to `main`

### For Deployment
1. Merge PR to `main`
2. GitHub Actions automatically deploys backend (DigitalOcean)
3. Manually run deployment script for frontend:
   ```bash
   ./Deploy-Gideon.ps1 -Environment production
   ```

## Related Documentation

- **[Gideon Deployment Guide](../files/gideon-deployment-guide.md)** — Architecture details
- **[Cloudflare Gideon UI README](cloudflare/gideon-ui/README.md)** — Worker configuration
- **[Client Environment](nuravencorpllm.client/.env.example)** — Build variables
- **[DigitalOcean App Spec](do_app_spec.yaml)** — Backend deployment

## Support

For issues with:
- **Frontend deployment:** Check `cloudflare/gideon-ui/README.md`
- **Backend deployment:** Check `do_app_spec.yaml` and DigitalOcean logs
- **Authentication:** See `nuravencorpllm.client/src/lib/neurocentricAuth.js`
- **API requests:** Check `nuravencorpllm.client/src/services/api.js`
