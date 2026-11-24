# NuRavenCorpLLM - Instructional Guide

This repository contains the NuRaven full-stack AI platform:
- **Backend:** ASP.NET Core (`NuRavenCorpLLM.Server`)
- **Frontend:** React/Vite (`nuravencorpllm.client`)
- **Pipelines:** training/eval scripts and model artifacts
- **Integrations:** WiseRavenShare journalism suite + Neurocentric bridge

## 1. Architecture at a Glance

### Backend (`NuRavenCorpLLM.Server`)
- Assistant orchestration (Gideon): chat, RAG, safety, persona, tool loops
- Image generation endpoint with provider-agnostic service and local fallback
- Journalism APIs:
  - draft assist
  - publish
  - feed
  - comments
  - moderation/transparency
- Neurocentric pipeline routes (`/api/neurocentric/pipeline/*`, `/agent/neurocentric/pipeline/*`)
- Cross-app auth token exchange (`/api/auth/cross-app-token`)

### Frontend (`nuravencorpllm.client`)
- Main app shell, auth, AI modules, journalism pages
- Route integration for journalism and assistant workflows

### Data/Training
- SQL migrations under `infra/sql/journalism`
- Model training and evaluation scripts at repo root and `training/`

## 2. Prerequisites

- .NET SDK (project targets .NET 10 in current server project)
- Node.js + npm
- PostgreSQL-compatible database connection
- Optional local model endpoint (Ollama/OpenAI-compatible)

## 3. Configuration

Configure via `NuRavenCorpLLM.Server/appsettings*.json` and environment variables.

Key sections:
- `ConnectionStrings` (database)
- `OpenAI` and `AI` (model routing, image model/provider)
- `Assistant` (system prompt/capabilities/fallback options)
- `NeurocentricPipeline` (bridge endpoint + key)
- `Journalism` (feed settings, ZIP table)
- `JournalismBotSimulation` (test-bot scheduler)

Prefer environment variables for secrets in deployment environments.

## 4. Local Run

### Backend
```powershell
dotnet build .\NuRavenCorpLLM.Server\NuRavenCorpLLM.Server.csproj
dotnet run --project .\NuRavenCorpLLM.Server\NuRavenCorpLLM.Server.csproj
```

Default local URL from launch settings:
- `http://localhost:5011`

### Frontend
```powershell
cd .\nuravencorpllm.client
npm install
npm run dev
```

## 5. Journalism Suite Setup

1. Apply SQL migrations in order:
   - `infra/sql/journalism/01_journalism_schema.sql`
   - `infra/sql/journalism/02_journalism_upvotes.sql`
   - `infra/sql/journalism/03_journalism_comments.sql`
   - `infra/sql/journalism/04_bot_transparency.sql`
2. Set `Journalism:ZipTable` to your ZIP reference table.
3. Verify:
   - `POST /api/journalism/assist`
   - `POST /api/journalism/publish`
   - `GET /api/journalism/feed`
   - `POST /api/journalism/feed/{id}/comment`

## 6. Gideon Capability Routing

Current behavior includes:
- coding copilot-style assistance
- writing/document support
- logic/reasoning
- image generation
- Neurocentric escalation fallback when primary path fails/weakens

## 7. Test Bot Simulation (Transparent)

Use `JournalismBotSimulation` settings:
- `Enabled`
- `BotCount`
- `PostingIntervalHours`
- `ActiveWindowHours`
- `RestWindowHours`
- `RepliesPerDay`
- `MinimumPostsPerDay`
- `EmailDomain`

Admin status endpoint:
- `GET /api/admin/journalism/bot-simulation/status`

This simulation is intended for transparent test traffic and tabulator validation.

## 8. Deployment

Current flow in this repo is push-based:
1. Commit changes to `master`
2. Push to `origin/master`
3. Platform pipeline/deploy hooks pick up the update

### NeuroCentricAI container bridge (DigitalOcean)

NuRavenCorpLLM is wired to call NeuroCentricAI through the `NeurocentricPipeline` settings.  
Set these runtime env vars in the NuRavenCorpLLM app:

- `NeurocentricPipeline__BaseUrl` (example: `https://<your-neurocentric-service>/`)
- `NeurocentricPipeline__FeedPath=/api/pipeline/feed`
- `NeurocentricPipeline__HealthPath=/api/pipeline/health`
- `NeurocentricPipeline__ApiKey=<shared X-NR-App-Key>`

Set the same shared key in NeuroCentricAI as `CrossApp__ApiKey` so both containers trust each other.

Recommended post-deploy smoke checks:
- `GET /api/neurocentric/pipeline/health`
- assistant conversation/send path
- journalism publish/feed/comments
- bot simulation status (if enabled)

## 9. Troubleshooting Quick Notes

- **No DB connection:** bot simulation and journalism DB operations will skip/fail.
- **Embedding 404s:** ensure configured model endpoint supports embeddings.
- **Route fallback to SPA:** verify ingress/proxy forwards `/api/*` and `/agent/*`.
- **Cross-app auth failures:** validate `X-NR-App-Key` and configured key source.
