PROCORE TRACKER  (version 2.0.1)
================================

Tracks new and changed RFIs, Submittals and Coordination Issues across the Procore projects you choose,
saves them as spreadsheets in a folder on your PC, and shows them on a dashboard.

  * You log in with YOUR OWN Procore account. The tracker only sees what you can already see in
    Procore, so you don't need admin permissions.
  * Pick as many projects as you like, and pick which modules you want (RFIs, Submittals,
    Coordination Issues). Each person's choices are their own.
  * Every sync compares Procore with the last sync and flags what's NEW, what CHANGED (status,
    ball in court, assignee, due date, priority, title, number, revision) and what was REMOVED.
  * It only reads from Procore. It never changes anything in Procore.
  * Nothing else to install: it uses the PowerShell that's built into Windows 10 and 11.


INSTALL (no administrator rights needed)
----------------------------------------
1. Right-click the zip > Extract All.
2. Double-click Install.cmd in the extracted folder.
   If Windows shows "Windows protected your PC", click More info > Run anyway
   (this appears for any downloaded program that isn't digitally signed).
3. The settings window opens.
Installing a newer version over an older one keeps your settings and login.

It installs to %LOCALAPPDATA%\ProcoreTracker and adds Start Menu shortcuts:
  * Procore Tracker            - opens the dashboard
  * Procore Tracker Settings   - log in, choose projects and modules
  * Sync now                   - check Procore for changes immediately
  * Uninstall Procore Tracker  - remove it (also listed in Settings > Apps)


SET UP
------
1. LOG IN. There are two ways. Both use your own Procore login.

   a) "Log in with Edge" (easiest - nothing to set up)
      A separate Edge window opens. Log in to Procore there as you normally would.
      The window closes by itself once you're in. The tracker keeps that login, encrypted,
      so only you on this PC can use it. When Procore's login expires (usually after a few days
      or weeks), the dashboard says so; click "Log in with Edge" again.

   b) "Log in (official API)" (most reliable, one-time setup)
      - Go to developers.procore.com, sign in with your Procore email, and click Create New App.
        It's free and doesn't need anyone's approval.
      - In the app, under OAuth credentials for the Production environment, add this redirect URI:
            http://localhost:8765/callback
      - Copy the Client ID and Client Secret into the settings window and click "Log in (official API)".
        Your browser opens Procore. Log in and click Allow.
      - Procore may require a company admin to "install" a custom app before it can read the
        company's data. If so, the tracker automatically uses the Edge login instead. To use
        the API, ask an admin to add the app once: Company Admin > App Management > Install App >
        Install Custom App, with your app's App ID. They don't need to change your permissions.

2. CHOOSE PROJECTS. After you log in, the list fills with every project you can see.
   Tick the ones to track. Use Find to search, and "Show inactive projects" for closed jobs.
   Click "Reload list" if you've just been added to a project.

3. CHOOSE MODULES. Tick RFIs, Submittals and/or Coordination Issues. Unticked modules
   are not downloaded and don't appear on the dashboard.

4. Choose where to save the files (default: Documents\Procore Tracker), how often to sync
   (default every 60 minutes), and click Save. This creates a Windows scheduled task that runs
   in the background while you're signed in.

5. Click "Sync now", then "Open dashboard".


THE DASHBOARD
-------------
Start menu > Procore Tracker. It opens in your web browser (it's a file on your PC, not a website).
  * Overview tab: totals for each module, a table of your projects (changed / open / overdue),
    and a feed of the latest changes in all selected projects.
  * One tab per module: the full list, filterable by project and status, with a search box.
    Click a title to open the item in Procore.
  * "Changes from" picks the time window: the last sync, 24 hours, 7, 30 or 90 days.
  * It refreshes itself every 5 minutes, and warns you if the data is old.
The first sync is saved as the starting point. Until the second sync, "New" and "Updated"
use Procore's own created/updated dates. When you add a project or a module later, its first
sync is also just a starting point, so existing items aren't all flagged as new.


FILES
-----
In the folder you chose (default Documents\Procore Tracker):
    Dashboard.html                    the dashboard (you can also open it from here, or send it to someone)
    All RFIs.csv, All Submittals.csv, All Coordination Issues.csv
                                      every item from every selected project, with a Change column
    Projects\<number> <name>\         the same, one folder per project
    Changes\Changes <date> <time>.csv only what changed in that sync
    Changes\Change History.csv        every change ever detected
The CSV files open in Excel. If one is open in Excel during a sync, the tracker saves a copy
with the time in its name instead. If you untick a module, its old files stay but stop updating.

In %LOCALAPPDATA%\ProcoreTracker\:
    app\                  program files
    data\config.json      your settings
    data\token.dat        API login, encrypted for your Windows account only
    data\edge-login.dat   Edge login, encrypted for your Windows account only
    data\state.json       what each item looked like at the last sync (delete it to start fresh)
    data\logs\            one log per day, kept for 30 days ("Open log" button)


THINGS TO KNOW
--------------
* Your PC must be on and signed in for the scheduled sync to run. If the PC was off at a
  scheduled time, it syncs as soon as possible afterwards.
* The Edge login reads the same data the Procore website shows you. A Procore website update
  could stop it working until the tracker is updated; the official API login doesn't have that
  problem. Check your company's rules if you're unsure about automated access.
* The Edge login uses its own Edge profile, separate from your normal Edge, so your normal
  browsing isn't affected.


TROUBLESHOOTING
---------------
"Not logged in" / "login has expired"   Open Settings and click a Log in button again.
"Procore refused the app"               A company admin needs to install your API app (see SET UP 1b),
                                        or just use "Log in with Edge".
"... not readable (you don't have access to this tool ...)"
                                        You don't have permission for that tool on that project,
                                        or it isn't turned on there. The rest still syncs.
Edge window doesn't open, or login never finishes
                                        Some company PCs block the feature the tracker uses to read
                                        the Edge login. Use the official API login instead.
"Port 8765 is in use"                   Another program uses that port. Change "Port" in
                                        data\config.json, and the redirect URI in your Procore app to match.
Nothing happens on schedule             Open Task Scheduler and look for "Procore Tracker Sync".
                                        Make sure "Sync automatically" is ticked and you clicked Save.
Scripts blocked by policy               Some company PCs only allow digitally signed PowerShell scripts.
                                        If so, the installer or sync will fail to start; ask IT to allow it.
Something else                          Click "Open log" in Settings; the log says what went wrong.


UNINSTALL
---------
Start Menu > Procore Tracker > Uninstall Procore Tracker, or Settings > Apps.
Nothing in Procore is changed. Your spreadsheets and dashboard stay in your export folder.
