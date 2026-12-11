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

## IssueBridge: Procore and ACC issues in Navisworks

**IssueBridge.exe** is a separate Windows tool, in **IssueBridge.zip** on the Releases page. Double-click it to open its window. It opens as a Microsoft Edge app window, with no browser tabs or address bar.

1. Choose the **Procore coordination issues** or **ACC issues** tab.
2. Pick the company (or ACC account) and project from the lists, then click **Load issues**.
3. Search, filter by status, and tick the issues you want. If none are ticked, an action applies to every issue shown.
4. Click one of:
   - **Export to Navisworks** saves a viewpoints XML file to your Downloads folder.
   - **Copy to ACC…** (Procore tab) lets you choose the ACC project and issue type. Click **Preview** to see what would be created and what is already in ACC, then click **Create**.

**In Navisworks**, open **View → Windows → Saved Viewpoints**, right-click in the window, choose **Import Viewpoints** and pick the XML file. Each issue becomes a saved viewpoint named `#number title`, in a folder for its status. Its comments hold the issue's details (status, assignee, due date, location, description) and the issue's comment thread.

- An issue with a saved camera opens at that camera.
- An ACC issue with only a 3D pushpin gets a camera that looks at the pin from 25 ft away. Its comment says so.
- An issue with no 3D location is left out, and the **Viewpoint** column shows this before you export.

**Copying Procore issues to ACC** sets the title, description, due date, location text and status. It assigns the issue to the ACC project member with the same email as the Procore assignee, and copies the comments. Each ACC description ends with `[Procore <project>/<issue>]`. IssueBridge uses that marker to skip issues it has already copied, so it is safe to run again. It doesn't add pushpins in ACC.

IssueBridge closes itself a few minutes after you close its window. For scripts, the same actions are available as commands: run `IssueBridge help` in a command prompt.

### Setup (once)

1. **Procore:** create an app at developers.procore.com and add `http://localhost:8765/callback` as its redirect URI.
2. **ACC:** create an app at aps.autodesk.com of type *Desktop, Mobile, Single-Page App*, and add the callback URL `http://localhost:8765/callback`. An ACC account admin must also add its client ID under **Account Admin → Custom Integrations**.
3. Open IssueBridge, click the gear icon (**Settings**) and paste the client IDs (and the Procore secret).
4. Click **Sign in** for each service. Your browser opens so you can sign in with your own account. The sign-ins are saved, encrypted to your Windows account, in `%APPDATA%\IssueBridge`.

Settings are saved to `issuebridge.json`, next to the exe or in `%APPDATA%\IssueBridge`. You can give a filled-in copy to teammates; each of them then signs in as themselves.

### Lining up coordinates

Cameras are written in the source's coordinates. If viewpoints land in the wrong place:
- In **Settings → Navisworks**, set the model units to match your Navisworks model.
- Use **Scale** to convert units (for example `0.3048` for feet to metres).
- Use **Offset** for a shift between coordinate systems, such as internal origin versus shared coordinates.

ACC cameras are stored relative to the model's global offset, and IssueBridge adds that offset back (`accAddGlobalOffset`).

### If Procore issues come through without viewpoints

Procore's field names for coordination issue cameras aren't published in one fixed format. IssueBridge looks for any camera inside each issue: eye and target, eye and direction, BCF-style `camera_view_point`/`camera_direction`, or a position with a rotation. Run `IssueBridge procore-dump --procore-project 12345` in a command prompt. It saves Procore's raw data to a JSON file and tells you how many issues have a camera it can read. If the count is 0, share that file so the field mapping can be adjusted. If Procore returns 404, check the endpoint under **Settings → Procore → Advanced**.

## How it's built

Every push to `main` triggers a GitHub Actions build (`.github/workflows/build.yml`) that:
1. compiles the add-in four times, once for each Revit version: .NET Framework 4.8 for 2022–2024 and .NET 8 for 2025;
2. packages all four builds into `NwcExporter-Setup.exe` with Inno Setup (`installer/NwcExporter.iss`);
3. runs the IssueBridge tests and builds `IssueBridge.zip` (a single self-contained `IssueBridge.exe`);
4. publishes both as a new release.

To build on your own PC instead, install the .NET 8 SDK and the .NET Framework 4.8 Developer Pack. Close Revit, then run `NwcExporter\build-all.bat`. It builds the add-in for each installed Revit version and installs it directly.
