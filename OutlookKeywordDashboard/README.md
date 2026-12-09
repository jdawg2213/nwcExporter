# Outlook Email Dashboard

This folder has two ways to sort your email onto one dashboard. Use either or both:

| | **Keyword scan** (this page) | **Email agent** ([`email-agent/SETUP.md`](email-agent/SETUP.md)) |
|---|---|---|
| How it sorts | Exact words you list | A Copilot prompt reads each email and picks its type |
| Uses AI | No | Yes, Microsoft Copilot only (check with IT) |
| Outlook version | Classic Outlook desktop app | Any: classic, new or web |
| Runs | When you run it, or on a daily schedule while you're signed in | In Microsoft 365, the moment each email arrives |
| Changes your mail | No, it only reads | Tags, flags and moves each email |
| Emails covered | Past emails, back as far as you set | Only emails that arrive after you turn it on |

Both open in **Email Dashboard.html**. The rest of this page covers the keyword scan.

## Keyword scan

A small Windows program that searches your Outlook email for keywords you choose. It shows every match on a dashboard, and can email you a daily summary of new matches.

It uses **no AI**. It matches the exact words in your list and nothing more. It reads your mail only through the Outlook app on your own PC, and sends nothing anywhere except the optional summary email to you.

### What you need

- Windows with the **classic Outlook desktop app**, signed in to your mailbox. This doesn't work with "new Outlook" or Outlook on the web. If Outlook has a **New Outlook** toggle in the top-right corner, keep it off.
- Nothing to install. It uses PowerShell, which comes with Windows.

### Use it

1. Copy the `OutlookKeywordDashboard` folder somewhere on your PC, such as `Documents`.
2. Open `keywords.json` in Notepad and set your keywords (see below).
3. Double-click **Run Dashboard.bat**.

It scans your mail and then opens the dashboard in your browser. The dashboard shows:

- totals: matching emails, emails that are new since the last run, unread emails, and the top keyword
- a chart of emails for each keyword (click a bar to filter by it) and a chart of emails over time
- a list of every matching email, with the keyword highlighted in the subject and the surrounding text
- a search box, filters for new or unread emails, and a **Download CSV** button

Each run saves its results in the `output` folder:

| File | What it is |
|---|---|
| `dashboard.html` | The dashboard. Open it anytime; it shows the results of the last scan. |
| `matches.csv` | Every matching email, ready for Excel or Copilot. |
| `seen-ids.txt` | Which emails it has already reported, so it knows what's new. Delete this file to start fresh. |

**If Outlook asks "A program is trying to access e-mail address information":** choose **Allow** to let the scan run. Outlook shows this warning when it thinks your antivirus is out of date. If it appears every time, ask IT about Outlook's "programmatic access" setting.

### Settings (`keywords.json`)

```json
"keywords": [
  { "name": "Invoices", "terms": ["invoice", "payment", "pay app"] },
  { "name": "Urgent",   "terms": ["urgent", "asap"] }
]
```

Each entry is one row on the dashboard. `name` is the label you see, and `terms` are the words or phrases to look for. An email matches when it contains any of the terms. Capital letters don't matter.

| Setting | What it does | Default |
|---|---|---|
| `daysBack` | How many days back to search | `30` |
| `folders` | Folders to search, such as `["Inbox", "Sent Items"]`. Use `/` for subfolders: `"Inbox/Projects"` | `["Inbox"]` |
| `includeSubfolders` | Also search folders inside those folders | `true` |
| `accounts` | `"default"` searches your main mailbox only; `"all"` searches every mailbox in Outlook, including shared ones | `"default"` |
| `searchIn` | Where to look: any of `"subject"`, `"body"`, `"sender"` | all three |
| `matchWholeWord` | `true` means "RFI" won't match inside "RFID" | `true` |
| `maxEmailsPerFolder` | Stops after this many emails in a folder, newest first | `5000` |
| `emailReport.to` | Where to send the summary. Leave it blank to send it to yourself | `""` |
| `emailReport.onlyWhenNewMatches` | Skip the email on days with nothing new | `true` |
| `emailReport.attachDashboard` | Attach the dashboard to the email | `true` |

If you edit the file in Notepad, keep the quotes, commas and brackets as they are. If the program reports an error after an edit, the cause is usually a missing comma.

### Get a daily email

To have Windows run the scan every morning and email you the new matches:

1. Open the folder, then right-click an empty area and choose **Open in Terminal**. On older Windows, Shift + right-click and choose **Open PowerShell window here**.
2. Run:

   ```powershell
   powershell -ExecutionPolicy Bypass -File .\Install-DailySchedule.ps1 -Time "7:45AM"
   ```

To turn it off, run the same command with `-Remove` in place of `-Time "7:45AM"`.

The scan runs only while you're signed in to Windows, because it uses your Outlook. If your PC is off at the scheduled time, the scan runs the next time you sign in.

You can also send a one-off report from the terminal: `.\Run-Dashboard.ps1 -EmailReport`.

### Using it with Microsoft 365 Copilot

This program doesn't connect to Copilot or any other AI. When you want a written summary, give Copilot the results file yourself:

1. Run the scan.
2. In Microsoft 365 Copilot, attach `output\matches.csv`.
3. Ask something like:
   - "Summarize these emails by keyword and list anything that looks like it needs a reply this week."
   - "Which RFIs and change orders came in this week, and who sent them?"
   - "Make a short status update from these emails that I can send to my PM."

Copilot sees only the file you attach, which holds the matching emails' sender, subject, keywords and a short excerpt.

### How it works

`Run-Dashboard.ps1` opens Outlook in the background and reads the emails in the chosen folders from the last `daysBack` days. For each email, it checks the subject, body and sender against your terms. Matching emails go into `output\dashboard.html`, which is built from `Email Dashboard.html`, and into `matches.csv`. If you open `Email Dashboard.html` directly, it shows sample data until you open an email agent log.
