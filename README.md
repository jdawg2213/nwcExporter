# NWC Exporter for Revit

A Revit add-in for **Revit 2022, 2023, 2024 and 2025**. It adds **BIM Tools → Coordination → Export NWC** to the ribbon.

- Lists every 3D view in the model, with a search box and checkboxes
- Exports each checked view as `<View Name>.nwc`. Characters Windows doesn't allow in file names are replaced with `_`
- Remembers your selected views, export folder and options for each project. Local copies of a workshared model share one set of settings
- Options: shared or internal coordinates, and include or leave out linked models
- Shows a summary when it finishes, with a button to open the export folder

## Install

1. Close Revit.
2. Download **NwcExporter-Setup.exe** from the latest release on this repo's **Releases** page.
3. Run it. If Windows shows "Windows protected your PC", click **More info → Run anyway**. The installer isn't code-signed.
4. Open Revit and click **Always Load** when it asks about NWC Exporter.

You don't need admin rights, because the installer only writes to your user profile. It installs the add-in for all four Revit versions. To remove it, go to **Windows Settings → Apps** and uninstall NWC Exporter for Revit.

**Requirement:** install the free **Navisworks NWC Export Utility** for each Revit version you use. You can download it from your Autodesk account.

## Sending files to Procore

Set the export folder to the project's folder in **Procore Drive**, and Procore Drive will upload the files. The file names stay the same on every export, so Procore keeps each upload as a new version of the file that's already there.

## Procore Sync: keep Procore documents on your PC

**Procore Sync** (`ProcoreSync-Setup.exe` on the Releases page) works like odrive, but in one direction only. It downloads a Procore project's **Documents** to a folder on your computer, then keeps that folder up to date on a schedule.

- Pick a whole project, or one folder inside it, and a local folder to save it to. You can add as many of these as you like.
- Each sync only downloads files that are new or have a new version in Procore.
- Files renamed or moved in Procore are renamed or moved on your PC too, instead of being downloaded again.
- **Your edits are never overwritten.** Suppose you edit a downloaded file, and later Procore gets a new version of it. Your copy is renamed `Name (local edit 2026-12-02 1430).ext` before the new version is downloaded. If Procore doesn't change, your edited file is left alone.
- When a file is deleted in Procore, your copy stays unless you tick the Recycle Bin option. Even then, a copy you've edited is kept. If any Procore folder can't be read during a sync, no files are treated as deleted that time.
- Automatic sync can run every 15 or 30 minutes, every 1, 2 or 4 hours, or once a day. It uses Windows Task Scheduler and runs on battery too. If the PC was asleep at sync time, it catches up when it wakes. It only runs while you're signed in to Windows.
- Your Procore sign-in and client secret are encrypted with your Windows account. Logs are kept for 30 days in `%LocalAppData%\ProcoreSync\logs`.

### One-time setup

Procore only lets apps it knows about read your data, so you register a free app for your own use first:

1. Go to **developers.procore.com** and sign in with your Procore login. Click **Create New App**.
2. In the app's OAuth settings, add this **Redirect URI**: `http://localhost:53682/callback`. Copy the app's **Client ID** and **Client Secret**. Use the production credentials, not the sandbox ones, to see your real projects.
3. Install and open **Procore Sync**. Paste the Client ID and Client Secret, then click **Sign in to Procore…**. A browser window opens. Sign in and allow access.
   - If Procore won't accept a `localhost` redirect URI, use `urn:ietf:wg:oauth:2.0:oob` in both Procore and Procore Sync instead. Procore will then show you a code to paste into Procore Sync.
4. Click **Add…**. Choose the company, the project and a Procore folder (or **All documents**), then a folder on your PC.
5. Pick a schedule and click **Turn on schedule**. **Sync now** runs a sync straight away.

If you get "Procore denied access (403)", your company may need to install the app. Ask a Procore company admin to install it as a custom app under **Company Admin → App Management**. Procore Sync can only see projects and folders that your own Procore user can see.

From a command line or another scheduler, `ProcoreSync.exe --sync` runs every enabled folder pair with no window. It exits with code 0 if the sync succeeded and 1 if anything failed.

The code is in `ProcoreSync/`:
- `ProcoreSync.Core` is the Procore API client, OAuth and the sync engine.
- `ProcoreSync.App` is the Windows app and the scheduled-task mode.
- `ProcoreSync.Tests` tests the sync engine against a simulated Procore. Run them with `dotnet test ProcoreSync/ProcoreSync.Tests`.

## How it's built

Every push to `main` triggers a GitHub Actions build (`.github/workflows/build.yml`) that:
1. compiles the add-in four times, once for each Revit version: .NET Framework 4.8 for 2022–2024 and .NET 8 for 2025;
2. packages all four builds into `NwcExporter-Setup.exe` with Inno Setup (`installer/NwcExporter.iss`);
3. runs the Procore Sync tests and publishes `ProcoreSync.exe` as one self-contained file, then packages it into `ProcoreSync-Setup.exe` (`installer/ProcoreSync.iss`);
4. publishes both installers as a new release.

To build on your own PC instead, install the .NET 8 SDK and the .NET Framework 4.8 Developer Pack. Close Revit, then run `NwcExporter\build-all.bat`. It builds the add-in for each installed Revit version and installs it directly.
