# Azure staging

Staging runs on Azure Container Apps (architecture §10). `main` deploys there automatically once
these steps are done; the CI `deploy` job skips itself until then.

## What you need first

- An Azure subscription where you can create resources, the Azure CLI (`az`) and PowerShell.
- The GitHub CLI (`gh`) signed in, so the setup script can set the deploy variables (optional; it
  prints them otherwise).
- A Cloudflare R2 bucket for staging (e.g. `baytreel-staging`, in the same Cloudflare account as
  HomeReel) and a new R2 API token with read and write on that bucket only.
- An email provider with SMTP for sign-in codes (Resend is the default the secrets script offers;
  Azure Communication Services or any other works), with the sending domain (e.g. `baytreel.com`)
  verified there (SPF and DKIM records), and its SMTP password or API key.
- A new Anthropic API key for staging (same account as HomeReel), with a monthly limit set on it.
- An Azure AI Speech resource (HomeReel's works) for WhatsApp voice notes: its endpoint and a key.

## Steps

```powershell
az login
.\deploy\azure\azure-setup.ps1      # resources, generated secrets, GitHub deploy login (10-15 minutes)
.\deploy\azure\azure-secrets.ps1    # email (SMTP), R2, Anthropic and Speech keys, and the admin emails
```

1. Run the setup script. It creates the resource group `baytreel-staging` with PostgreSQL 17, a
   container registry, a Container Apps environment, the `api` and `worker` apps and the `migrate`
   job, and generates the database passwords and the JWT and OTP keys straight into Azure.
2. Paste the CORS policy it prints into the R2 bucket's settings (browsers upload files straight to
   R2 with pre-signed URLs).
3. Run the secrets script and enter the provider keys and at least one admin email.
4. Re-run the latest CI run on `main` (or push to `main`). The deploy job builds and pushes the
   images, runs the `migrate` job (it creates the database roles and extensions, then applies
   migrations), releases the worker and the API, and checks `/health/ready`.
5. Open the API address the setup script printed and sign in with an admin email.

To enter or change settings from the browser instead, follow [Azure Cloud Shell](cloud-shell.md).

Both scripts are safe to run again: they keep the generated secrets, and Enter keeps a value that's
already set.

## How it fits together

| Piece | Name | Notes |
| --- | --- | --- |
| Resource group | `baytreel-staging` | Everything below lives here. |
| PostgreSQL Flexible Server | `baytreel-stg-db-<suffix>` | B1ms, 32 GB, 7-day backups; `vector`, `pg_trgm`, `unaccent` allow-listed. Owner role `baytreel_owner` (migrations only); the apps use `baytreel_app` and `baytreel_platform`, created by the migrate job. |
| Container registry | `baytreelstg<suffix>` | Pulled with a managed identity; no registry password. |
| Container app `api` | `baytreel-stg-api` | Public HTTPS, 0 to 2 replicas, serves the web app too. |
| Container app `worker` | `baytreel-stg-worker` | Exactly one replica (it polls the job queue); 0.5 CPU and 1 GiB for the headless browser website syncs use. |
| Container Apps job | `baytreel-stg-migrate` | The API image with `--migrate`, started by each deploy. |
| GitHub login | `baytreel-stg-github-deploy` | Federated (no secret), limited to pushing images and updating this resource group. |

Secrets are Container Apps secrets (referenced by `secretref:` settings) and are never printed. The
owner's connection string exists only in the migrate job. Agency WhatsApp tokens and Data Protection
keys move to Key Vault when Phase 3b needs them.
