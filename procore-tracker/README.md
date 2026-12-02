# Procore Tracker: RFIs, Submittals and Coordination Issues

A dashboard on your own PC that shows **what's new and what changed** in the Procore projects you choose, and saves it as spreadsheets in a folder you pick.

- You log in with **your own Procore account**. The tracker only sees what you can already see in Procore, so you don't need admin permissions.
- **Pick your projects:** tick as many as you like from every project your login can see, across companies.
- **Pick your modules:** RFIs, Submittals and Coordination Issues. Anything you untick isn't downloaded or shown. Each person's choices are saved separately on their own PC.
- **Overview tab:** one page for all your selected projects. It shows totals for each module, a table of projects with changed, open and overdue counts, and a feed of the **latest changes** across every project.
- **A tab for each module:** a full list you can filter by project, status and date range, or search. Click a title to open the item in Procore.
- Every sync compares Procore with the last sync and flags what's **new**, what **changed** (status, ball in court, assignee, due date, priority, title, number, revision) and what was **removed**.

## What gets saved

Everything goes in the export folder (`output_folder` in `config.json`, `C:\Procore Tracker` by default). Point it at a OneDrive, SharePoint or network folder if you want it backed up or shared.

| File | What's in it |
|---|---|
| `All RFIs.csv`, `All Submittals.csv`, `All Coordination Issues.csv` | Every item from every selected project, with a **Change** column |
| `Projects\<number> <name>\RFIs.csv` and so on | The same, split by project |
| `Changes\Changes <date> <time>.csv` | Only what changed in that sync |
| `Changes\Change History.csv` | Every change ever detected, newest at the bottom |
| `Dashboard.html` | An offline copy of the dashboard. Open it straight from the folder, or send it to someone |

Only the modules you've ticked are saved. If you untick a module, its existing files stay in the folder but stop being updated.

The CSV files open in Excel. If one is open in Excel during a sync, the tracker saves a copy with the time in its name instead.

## Install (once)

Nothing gets installed on your PC, and you don't need admin rights.

1. Download this folder and put it anywhere, for example `Documents\Procore Tracker App`.
2. Double-click **setup.bat**. If Python is already on your PC, setup uses it. If not, it downloads a portable copy of Python (a zip, about 11 MB) into a `.python` folder inside this folder. If Windows shows "Windows protected your PC", click **More info → Run anyway**.
3. Open **config.json** in Notepad and set `output_folder`. In JSON, write backslashes twice: `"C:\\Procore Tracker"`.

To remove the tracker, delete this folder, and `%APPDATA%\ProcoreTracker` for your login and settings.

If your network blocks downloads from python.org, install **Python 3.12** from the Microsoft Store instead (no admin needed), then run setup.bat again.

## Two ways to log in

The tracker can connect to Procore in two ways. With `"mode": "auto"` (the default), it uses the official API when it has API keys and Procore accepts them. If Procore refuses, or you haven't added keys, it uses the browser instead.

### Option A: official API (recommended)

This is Procore's supported method. It's faster and doesn't break when Procore changes its website.

1. Go to [developers.procore.com](https://developers.procore.com), sign up with your Procore email, and click **Create New App**. This is free and doesn't need anyone's approval.
2. In the app, open **OAuth Credentials** for the **Production** environment, and add this **Redirect URI**: `http://localhost:8765/callback`
3. Copy the **Client ID** and **Client Secret** into `config.json`.
4. Double-click **start.bat** and click **Log in to Procore**. Sign in to Procore as you normally would and click **Allow**.

> **Admin install.** Procore may require a company admin to *install* a custom app before it can read that company's data. If so, the dashboard says "Procore refused the API app" and switches to the browser method. You still don't need admin **permissions**. To use the API, ask an admin to add the app once: **Company Admin → App Management → Install App → Install Custom App**, then paste your app's **App ID** from the Developer Portal. They don't need to change your permissions.

### Option B: browser (no app or admin needed)

1. Leave `client_id` empty, or set `"mode": "browser"`.
2. Double-click **start.bat** and click **Log in to Procore**. An Edge window opens. Log in to Procore there, and the window closes when it's done.

The tracker keeps its own browser profile, separate from your normal Edge, in `%APPDATA%\ProcoreTracker`. You'll need to log in again when Procore's login expires. It then reads your RFIs and Submittals through Procore's own data service, using your login.

Things to know about the browser method:

- It depends on how Procore's website works. A Procore update could break it until this tool is updated.
- Procore's terms of use may not allow automated access. Check with your company if you're unsure.
- It uses Microsoft Edge by default. To use Chrome, set `"browser_channel": "chrome"`.

## Choosing projects and modules

After you log in for the first time, the **Projects & modules** window opens by itself. You can reopen it from the button at the top of the dashboard at any time.

- Tick the modules you want to follow.
- Tick your projects. You can search the list, show inactive projects, or use **Reload list from Procore** if you've just been added to a project.
- Click **Save and sync**.

When you add a project or turn on a module, the first sync only records its current state. That way, existing items aren't all flagged as new. Changes are flagged from the next sync on.

## Daily use

- Double-click **start.bat**. The dashboard opens at `http://localhost:8765`. Keep the black window open while you use it.
- It syncs every 60 minutes while it's open (`auto_sync_minutes`, or `0` to turn this off). You can also click **Sync now**.
- **To sync when the dashboard is closed**, double-click **schedule-sync.bat** once. Windows then runs `sync.bat` every hour in the background, and writes the results to `last-sync.log`. The scheduled sync can't show a login window. If your login expires, open the dashboard and click **Log in to Procore**.

The first sync is saved as the starting point, so it doesn't flag anything as changed. Until the second sync, **New** and **Updated** use the created and updated dates from Procore.

## Settings (`config.json`)

| Setting | What it does |
|---|---|
| `mode` | `auto`, `api` or `browser` |
| `client_id`, `client_secret` | From your app on the Procore Developer Portal (Option A) |
| `output_folder` | Where the CSV files and offline dashboard are saved |
| `company_ids` | Only list projects from these companies, for example `[12345]`. Leave empty for all of them |
| `project_ids`, `modules` | Your starting choices only. After that, use **Projects & modules** in the dashboard |
| `include_inactive_projects` | `true` to include inactive projects too |
| `auto_sync_minutes` | How often the open dashboard syncs. `0` = only when you click Sync now |
| `port` | The dashboard's address. If you change it, change the Redirect URI in the Developer Portal to match |
| `browser_channel`, `browser_path` | Which browser the browser method uses |

## Privacy

- Your login token, the tracker's browser profile and your project and module choices (`settings.json`) are kept in `%APPDATA%\ProcoreTracker`, not in the export folder. To log out completely, delete that folder.
- The dashboard only accepts connections from your own PC.
- Nothing is sent anywhere except to Procore.

## For developers

`tests/fake_procore.py` is a small stand-in for Procore. It lets you test the whole flow, including API login, sync, change detection, an API refusal and the browser fallback, without a real account. To use it, set `login_url`, `api_url` and `web_url` in a test config to `http://127.0.0.1:9900`, and point the `PROCORE_TRACKER_CONFIG` and `PROCORE_TRACKER_HOME` environment variables at a test folder.

Procore endpoints used: `GET /rest/v1.0/companies`, `GET /rest/v1.0/projects?company_id=`, `GET /rest/v1.0/projects/{id}/rfis`, `GET /rest/v1.1/projects/{id}/submittals` (falls back to v1.0) and `GET /rest/v1.0/projects/{id}/coordination_issues` (falls back to `/rest/v1.0/coordination_issues?project_id=`). Requests send the `Procore-Company-Id` header.

The modules are defined in `procore_tracker/modules.py`. To add another Procore tool, such as Observations or Punch List, add an entry there with its API path and a function that turns one item into a row.
