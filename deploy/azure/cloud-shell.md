# Enter settings from Azure Cloud Shell

How to run `azure-secrets.ps1` in the browser, with nothing installed on your computer. The example
turns on WhatsApp voice notes.

## 1. Copy the Speech key

1. In [portal.azure.com](https://portal.azure.com), search for the Speech resource
   `homereel-speech-1d27bd` (France Central) and open it.
2. Open **Keys and Endpoint** and copy **KEY 1**.

Never put the key in a chat, an email or a file.

## 2. Open Cloud Shell

1. In the portal, click the Cloud Shell icon (`>_`) in the top bar.
2. Choose **PowerShell**. If it opens as Bash, use **Switch to PowerShell**.
3. If it asks about storage, "No storage account required" is fine. Pick your subscription.

## 3. Get the code

Sign in to GitHub. Choose **GitHub.com**, **HTTPS**, **Yes**, **Login with a web browser**, then open
the link it shows and enter the code.

```powershell
gh auth login
```

Then download the code:

```powershell
gh repo clone mahmoudhsein/baytreel
cd baytreel
```

If it says the folder already exists, update it instead:

```powershell
cd ~/baytreel
git pull
```

## 4. Run the script

```powershell
./deploy/azure/azure-secrets.ps1
```

It asks one question at a time. **Press Enter at every question**, which keeps what is already saved,
except these two:

| Question | What to do |
| --- | --- |
| `Speech endpoint (https://...)` | Paste `https://homereel-speech-1d27bd.cognitiveservices.azure.com/` |
| `Speech key (paste with right-click)` | Right-click, **Paste**, then Enter. The key stays hidden. |

Warnings that some other setting "is still empty" are fine. If it asks to install the `containerapp`
extension, answer **Y**.

At the end it shows a green **Saved:** line that includes `Speech__Endpoint` and `Speech__Key`.

## 5. Check with a voice note

1. Wait two or three minutes for the app to restart.
2. From another phone, send a short voice note to the agency's WhatsApp number, for example
   "I want an apartment for rent in Dbayeh".
3. In BaytReel, open the lead. The message shows the words you said, marked
   **Voice note (transcribed)**.

If the reply asks you to type instead, run the script again and paste the key again.

## If something goes wrong

- **The resource group or app is not found:** Cloud Shell is on the wrong subscription. Run
  `az account list -o table`, then `az account set --subscription "<name>"`, and run the script again.
- **The key is refused as too short:** it was not pasted. Use right-click, **Paste**.
