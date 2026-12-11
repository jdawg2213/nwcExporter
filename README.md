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

## Sending files to Autodesk Construction Cloud

Use **Autodesk Desktop Connector** to upload the exports to Autodesk Docs automatically.

1. Install Desktop Connector, sign in, and add the project under **Select Projects**.
2. In File Explorer, open the **Autodesk Docs** drive and go to the project folder where the NWC files belong, for example `Project Files\Models\NWC`.
3. In NWC Exporter, set **Export folder** to that folder.

Desktop Connector uploads each file after it is written. Every export uses the same file names, so Autodesk Docs saves the new file as the next version of the existing one.

- Keep the full path, including the file name, under 244 characters, or the upload may fail.
- If a teammate has locked a file in Autodesk Docs, your new version can't upload until they unlock it.
- Deleting a file in this folder deletes it from Autodesk Docs too. You can restore it from **Deleted Items** in Autodesk Docs.
- Check the Desktop Connector tray icon or home screen to see when the uploads are done.

## How it's built

Every push to `main` triggers a GitHub Actions build (`.github/workflows/build.yml`) that:
1. compiles the add-in four times, once for each Revit version: .NET Framework 4.8 for 2022–2024 and .NET 8 for 2025;
2. packages all four builds into `NwcExporter-Setup.exe` with Inno Setup (`installer/NwcExporter.iss`);
3. publishes the installer as a new release.

To build on your own PC instead, install the .NET 8 SDK and the .NET Framework 4.8 Developer Pack. Close Revit, then run `NwcExporter\build-all.bat`. It builds the add-in for each installed Revit version and installs it directly.
