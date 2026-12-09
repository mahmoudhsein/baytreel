# Azure runbook: enter the keys and admin emails (azure-secrets.ps1)

A plain-language checklist for running `deploy/azure/azure-secrets.ps1` from the Azure portal's
Cloud Shell. Steps marked **(not confirmed from the repo)** come from general Azure knowledge, not
from this repository; check them on screen.

## What the script does

It asks for the admin emails, an admin password, the email (SMTP) settings, the Cloudflare R2
storage settings and the Anthropic key, then saves them into the staging apps
(`baytreel-stg-api` and `baytreel-stg-worker`) and restarts them. It is safe to run again: press
**Enter** on any question to keep the value already saved. Secret answers are hidden while you type.

## Before you start (the script needs the staging apps to exist)

`deploy/azure/azure-setup.ps1` must have been run once already. If the script fails right away at
"containerapp show", that setup has not been done (see `deploy/azure/README.md`).

Have these ready:

- Your admin email(s).
- A first admin password, **at least 10 characters**.
- SMTP details: host, port, user name, password or API key, sender address. The defaults are Resend
  (`smtp.resend.com`, `587`, `resend`, `no-reply@baytreel.com`).
- Cloudflare: the 32-character account ID, the bucket name (default `baytreel-staging`), the R2
  Access Key ID (20+ characters) and Secret Access Key (40+ characters).
- The Anthropic API key (40+ characters).

## Steps

1. Open https://portal.azure.com and sign in with the account that owns the BaytReel subscription.
   **(not confirmed from the repo)**
2. Click the **Cloud Shell** icon (the `>_` button in the top bar). Choose **PowerShell** if asked.
   The first time it may ask you to create storage; accept. **(not confirmed from the repo)**
3. You are already signed in to Azure in Cloud Shell, so `az login` is normally not needed.
   **(not confirmed from the repo)**
4. Get the repo into Cloud Shell (first time only):
   ```powershell
   git clone https://github.com/mahmoudhsein/baytreel
   ```
   If the repo is private, git asks for a login; use your GitHub username and a personal access
   token as the password. **(not confirmed from the repo)** Next times, skip the clone and run
   `cd baytreel; git pull` instead.
5. Go into the folder:
   ```powershell
   cd baytreel
   ```
6. Run the script:
   ```powershell
   .\deploy\azure\azure-secrets.ps1
   ```
7. Answer each question. Press **Enter** to keep a value that is already set or to accept the
   default shown in `[brackets]`.
   - **First admin email**, **Second admin email (optional)**.
   - **First admin password** (10+ characters, hidden). It only works for admins who have no
     password yet; change it later under "Your account" after signing in.
   - **SMTP host / port / user name / password / sender address.**
   - **Cloudflare account ID** (exactly 32 letters and digits). This one is asked again until it is set.
   - **Bucket name**, **Access Key ID**, **Secret Access Key**.
   - **Anthropic API key.**
8. **Pasting into hidden prompts:** use **right-click** (or the paste option of the shell), not
   Ctrl+V. If a value is too short the script warns you and asks again.
9. At the end you should see a green line starting with `Saved:` listing the settings changed, and
   `The api and worker restart with the new settings.` If it says `Nothing changed.`, you pressed
   Enter on everything and nothing was saved.

## How to check it worked

1. The green `Saved:` line above, with no red error before it.
2. Open the API address that `azure-setup.ps1` printed and sign in with an admin email and the
   first admin password. (The script itself does not print the address.)
3. In the portal: **Container Apps** > `baytreel-stg-api` > **Revisions**; the newest revision
   should show as running. **(not confirmed from the repo)**

## Redeploy or restart

- Changing values with this script already restarts the api and worker (it creates a new revision).
- To release the latest code: open the repo on GitHub > **Actions**, open the latest run on `main`
  and choose **Re-run all jobs**, or push a change to `main`. The `deploy` job builds the images,
  runs the database migration, releases the worker and the API, and checks `/health/ready`
  (`deploy/azure/README.md`, step 4).
- To change one value later, run the script again and answer only that question; press Enter on
  the rest.

## If something goes wrong

- `containerapp show failed`: the staging apps do not exist yet, or you are in the wrong
  subscription. Run `az account show` to see which one you are in. **(not confirmed from the repo)**
- Warning that a value is "only N characters": paste again with right-click.
- Script cannot be found: you are in the wrong folder; run `cd baytreel`
  from the Cloud Shell home folder.
- Do not paste keys into chat, GitHub or files. The script sends them straight to Azure.
