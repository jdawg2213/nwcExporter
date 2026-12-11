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

**IssueBridge.exe** is a separate Windows tool, in **IssueBridge.zip** on the Releases page. It does three things:

| Command | What it does |
|---|---|
| `IssueBridge procore-xml --procore-project 12345` | Turns Procore coordination issues (BIM / Coordination Issues tool) into a Navisworks viewpoints XML file |
| `IssueBridge acc-xml --acc-project <id>` | Turns Autodesk Construction Cloud issues into a Navisworks viewpoints XML file |
| `IssueBridge procore-to-acc --procore-project 12345 --acc-project <id>` | Creates an ACC issue for each Procore coordination issue that hasn't been copied yet |

If you double-click the exe, a menu asks for these instead. Add `--status open` to include only open issues, and `--dry-run` to `procore-to-acc` to see what it would create before it creates anything.

**In Navisworks**, open **View → Windows → Saved Viewpoints**, right-click in the window, choose **Import Viewpoints** and pick the XML file. Each issue becomes a saved viewpoint named `#number title`, in a folder for its status. Its comments hold the issue's details (status, assignee, due date, location, description) and the issue's comment thread.

- An issue with a saved camera opens at that camera.
- An ACC issue with only a 3D pushpin gets a camera that looks at the pin from 25 ft away (`pushpinViewDistance`). Its comment says so.
- An issue with no 3D location is left out, and IssueBridge lists it.

**Copying Procore issues to ACC** sets the title, description, due date, location text and status, using the `statusMap` table. It assigns the issue to the ACC project member with the same email as the Procore assignee, and copies the comments. Each ACC description ends with `[Procore <project>/<issue>]`. On later runs IssueBridge uses that marker to skip issues it has already copied, so it is safe to run again. It doesn't add pushpins in ACC.

### Setup (once)

1. Unzip IssueBridge.zip. Copy `issuebridge.sample.json` to `issuebridge.json` in the same folder.
2. **Procore:** create an app at developers.procore.com and add `http://localhost:8765/callback` as its redirect URI. Put its client ID and secret, and your company ID, in the `procore` section. To use a service account (DMSA) instead of signing in as yourself, set `authMode` to `client_credentials`.
3. **ACC:** create an app at aps.autodesk.com. Use the *Desktop, Mobile, Single-Page App* type and leave `clientSecret` empty. Add the callback URL `http://localhost:8765/callback` and put the client ID in the `acc` section. An ACC account admin must also add the client ID under **Account Admin → Custom Integrations**.
4. Run `IssueBridge login procore` and `IssueBridge login acc`. Each opens your browser once. The sign-ins are saved, encrypted to your Windows account, in `%APPDATA%\IssueBridge`.
5. Run `IssueBridge acc-types --acc-project <id>` and put the issue type that copied issues should use (for example `Clash`) in `sync.accIssueType`.

The ACC project ID is the GUID in the project's URL. The `b.` prefix is optional.

### Lining up coordinates

Cameras are written in the source's coordinates. If viewpoints land in the wrong place:
- Set `navisworks.units` to your Navisworks model's units.
- Use `navisworks.scale` to convert units (for example `0.3048` for feet to metres).
- Use `navisworks.offset` for a shift between coordinate systems, such as internal origin versus shared coordinates.

ACC cameras are stored relative to the model's global offset, and IssueBridge adds that offset back (`accAddGlobalOffset`).

### If Procore issues come through without viewpoints

Procore's field names for coordination issue cameras aren't published in one fixed format. IssueBridge looks for any camera inside each issue: eye and target, eye and direction, BCF-style `camera_view_point`/`camera_direction`, or a position with a rotation. Run `IssueBridge procore-dump --procore-project 12345`. It saves Procore's raw data to a JSON file and tells you how many issues have a camera it can read. If the count is 0, share that file so the field mapping can be adjusted. If Procore returns 404, check `procore.issuesPath`.

## How it's built

Every push to `main` triggers a GitHub Actions build (`.github/workflows/build.yml`) that:
1. compiles the add-in four times, once for each Revit version: .NET Framework 4.8 for 2022–2024 and .NET 8 for 2025;
2. packages all four builds into `NwcExporter-Setup.exe` with Inno Setup (`installer/NwcExporter.iss`);
3. runs the IssueBridge tests and builds `IssueBridge.zip` (a single self-contained `IssueBridge.exe`);
4. publishes both as a new release.

To build on your own PC instead, install the .NET 8 SDK and the .NET Framework 4.8 Developer Pack. Close Revit, then run `NwcExporter\build-all.bat`. It builds the add-in for each installed Revit version and installs it directly.
