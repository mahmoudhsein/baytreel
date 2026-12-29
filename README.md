# BaytReel for agencies

AI tools for real-estate agencies in Lebanon:

- **BaytReel Fix**: finds and proposes fixes for problems in an agency's published listings, for staff to approve.
- **BaytReel Studio**: new listings from agents' written and voice notes, social posts and reels, and paperwork drafts.
- **BaytReel Assistant**: answers leads on the agency's WhatsApp number and website chat, and hands them to agents.

Status: Phase 0 (foundation). The design and phase plan are in [docs/architecture.md](docs/architecture.md).

## Local development

Needs the .NET 10 SDK, Node 22.18+ (or 24) and Docker.

```bash
docker compose up -d                          # PostgreSQL 17 with pgvector, SeaweedFS (S3)
dotnet run --project core/BaytReel.Api        # API on http://localhost:5080
dotnet run --project core/BaytReel.Worker     # background worker
dotnet test                                   # .NET tests (integration tests use Testcontainers)
cd web && npm install && npm run dev          # web app on http://localhost:5173
cd web && npm run lint && npm test && npm run build
```

The API and worker connect as `baytreel_app`, a role without table ownership or `BYPASSRLS`
(created by `dev/postgres-init.sql`), so row-level security applies to them. Container images are
built from `deploy/docker/`; staging on Azure is set up with the scripts in
[deploy/azure](deploy/azure/README.md) and deployed from `main` by CI.
