BID TRACKER  (version 1.0.0)
============================

For general contractors. Tracks the bid packages you send out on BuildingConnected and SmartBid:
who you invited, who viewed, who's bidding, who declined, who hasn't answered, and which bids
have come in. Shows it all on one dashboard sorted by bid date, flags bid packages with low
coverage, and saves spreadsheets in a folder on your PC.

  * BuildingConnected is read through Autodesk's official API, with your own login.
  * SmartBid has no public API, so the tracker reads the bidder lists you export from SmartBid.
  * Every sync compares with the last one and flags what's NEW (a bidder invited, a bid package
    added), what CHANGED (response, bid amount, bid date) and what was REMOVED.
  * It only reads. It never changes anything in BuildingConnected or SmartBid.
  * Nothing else to install: it uses the PowerShell that's built into Windows 10 and 11.


INSTALL (no administrator rights needed)
----------------------------------------
1. Right-click the zip > Extract All.
2. Double-click Install.cmd in the extracted folder.
   If Windows shows "Windows protected your PC", click More info > Run anyway
   (this appears for any downloaded program that isn't digitally signed).
3. The settings window opens.
Installing a newer version over an older one keeps your settings and login.

It installs to %LOCALAPPDATA%\BidTracker and adds Start Menu shortcuts:
  * Bid Tracker             - opens the dashboard
  * Bid Tracker Settings    - set up BuildingConnected and SmartBid, choose projects
  * Sync now                - check for changes immediately
  * Uninstall Bid Tracker   - remove it (also listed in Settings > Apps)


SET UP BUILDINGCONNECTED (one time, about 5 minutes)
---------------------------------------------------
Autodesk only opens the BuildingConnected API to BuildingConnected Pro accounts.

1. Go to aps.autodesk.com, sign in with the Autodesk account you use for BuildingConnected,
   and create an application (Applications > Create application, type "Traditional Web App").
   It's free.
2. In the application, set the Callback URL to:
       http://localhost:8766/callback
   and make sure the BuildingConnected API is ticked under the APIs the app can use.
3. Copy the app's Client ID and Client Secret into Bid Tracker Settings and click
   "Log in to BuildingConnected". Your browser opens the Autodesk login. Log in and click Allow.
4. The project list fills with your BuildingConnected projects. Tick the ones to track.
   Use Find to search, and "Show closed projects" for older jobs. Click "Reload list" after
   you create a new project in BuildingConnected.

The login renews itself. If you don't use the tracker for about two weeks, Autodesk asks you to
log in again; the dashboard and the settings window say so.


SET UP SMARTBID
---------------
1. In Bid Tracker Settings, tick "Track SmartBid". The default exports folder is
   Documents\Bid Tracker\SmartBid exports ("Open folder" opens it).
2. In SmartBid, open a project's bidder list (for example "All Bidders List") and export it to
   Excel. Save the file in the exports folder. One file per project.
3. To update a project, export again and save over the old file (same file name).
   To stop tracking a project, delete its file.

The tracker reads .xlsx and .csv files, and .xls files that SmartBid saves as web pages. A real
old-style .xls is converted through Excel if Excel is installed; otherwise save it as .xlsx.
It finds the columns by their headings. It needs a Company (or Bidder) column, and reads these
when they're there: Trade / Bid Package, Contact, Email, Phone, Response / Bid Status, Last
Viewed, Bid Amount, Bid Date, Project. If there's no Trade column, a row with a single value
(like "Electrical") above a group of bidders is read as the trade. The project name comes from
a Project column, the title at the top of the sheet, or the file name.
If a file can't be read, the dashboard says why; the other files are still read.


SAVE, SCHEDULE AND SYNC
-----------------------
Choose where to save the files (default Documents\Bid Tracker), how often to sync (default every
60 minutes), and click Save. This creates a Windows scheduled task that runs in the background
while you're signed in. Then click "Sync now", and "Open dashboard".

The first sync is saved as the starting point, so nothing is flagged as new until the second
sync. When you add a project later, its first sync is also just a starting point.


THE DASHBOARD
-------------
Start menu > Bid Tracker. It opens in your web browser (it's a file on your PC, not a website).
  * Overview: bids due in the next 7 days, low-coverage bid packages, bids received, bidding,
    declined and no-reply counts, upcoming bid dates with a bar showing how bidders responded,
    and the latest bidder activity.
  * Bid packages: every bid package with its counts. Click a row to see its bidders.
  * Bidders: every invited company with its response, contact details, bid amount and when
    they last viewed. Filter by response, project or source, or search.
  * Changes: everything the tracker has seen change.
"Low coverage" means a bid package due within 7 days with fewer than 3 companies that have bid
or said they'll bid. Change the 3 with LowCoverage in data\config.json.
Responses are grouped the same way for both sources: Bid submitted, Bidding, Undecided,
Declined, Viewed, No response. The Bidders tab also shows the source's own wording.
The dashboard refreshes itself every 5 minutes and warns you if the data is old.


FILES
-----
In the folder you chose (default Documents\Bid Tracker):
    Dashboard.html                    the dashboard
    All Bidders.csv                   every invited company on every bid package, with a Change column
    All Bid Packages.csv              every bid package with its response counts
    Projects\<number> <name>\Bidders.csv   the same, one folder per project
    Changes\Changes <date> <time>.csv only what changed in that sync
    Changes\Change History.csv        every change ever detected
    SmartBid exports\                 where you save SmartBid exports
The CSV files open in Excel. If one is open in Excel during a sync, the tracker saves a copy
with the time in its name instead.

In %LOCALAPPDATA%\BidTracker\:
    app\                  program files
    data\config.json      your settings
    data\bc-token.dat     BuildingConnected login, encrypted for your Windows account only
    data\state.json       what each bidder looked like at the last sync (delete it to start fresh)
    data\bc-sample.json   one example of each kind of record BuildingConnected sent, to help fix
                          a column that looks wrong (it contains project data; it stays on your PC)
    data\logs\            one log per day, kept for 30 days ("Open log" button)


TROUBLESHOOTING
---------------
"Not logged in" / "login expired"     Open Settings and click "Log in to BuildingConnected".
"refused access (403)"                Your account needs BuildingConnected Pro, or the Autodesk
                                      app doesn't have the BuildingConnected API turned on.
"Port 8766 is in use"                 Change "Port" in data\config.json, and the Callback URL in
                                      your Autodesk app to match.
A BuildingConnected column is blank or wrong
                                      Autodesk may name a field differently than expected. Send
                                      data\bc-sample.json (or the field names in it) to whoever
                                      maintains the tracker.
"couldn't find the column headings"   The SmartBid file needs a heading row with a Company or
                                      Bidder column. Check the export, or rename the heading.
A bid package link opens the wrong BuildingConnected page
                                      Change BcLinkPattern in data\config.json.
Nothing happens on schedule           Open Task Scheduler and look for "Bid Tracker Sync".
Scripts blocked by policy             Some company PCs only allow signed PowerShell scripts.
                                      Ask IT to allow it.
Something else                        Click "Open log" in Settings.


UNINSTALL
---------
Start Menu > Bid Tracker > Uninstall Bid Tracker, or Settings > Apps.
Nothing in BuildingConnected or SmartBid is changed. Your spreadsheets stay in your export folder.


FOR DEVELOPERS
--------------
tests\run-tests.sh runs the real scripts against a fake BuildingConnected API (tests\fake_bc.py)
and sample SmartBid exports (tests\make_smartbid_samples.py), then checks the results
(tests\check_results.py). GitHub Actions runs it on PowerShell 7 and Windows PowerShell 5.1 and
builds the BidTracker zip (.github\workflows\bidtracker.yml).
