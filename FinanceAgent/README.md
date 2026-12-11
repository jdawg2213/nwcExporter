# Finance Agent

A financial dashboard with role-based access and an agent that answers questions about the numbers. It ships with three years of made-up data for a fictitious general contractor, **Bramblewood Construction Group**, so you can demo everything on one computer.

- **Dashboards:** each person builds their own (add, remove, reorder and resize widgets), with a date-range filter, hover details and a table view for every chart.
- **Access levels:** Admin, Finance, Project manager and Sales each see a different slice. Project managers see only their own projects. The server enforces this for the dashboards and the agent alike.
- **Agent:** ask questions in plain English ("How are we doing this year vs last year?", "Which projects are over budget?", "What about 2025?"). On your computer this is a **stand-in agent** that needs no AI service and no internet. At work, a Copilot Studio agent can take its place and call the same tools.
- **Sample data:** 36 months (December 2023 to November 2026) of projects, invoices, vendor bills, job costs, overhead, cash and CRM opportunities, with planted problems for the agent to find.

Nothing here connects to a real system or needs a Microsoft account.

---

## Run it on your computer

You need about 10 minutes the first time. These steps are for Windows; Mac notes are at the end.

### 1. Install the .NET 8 SDK (one time)

1. Go to **https://dotnet.microsoft.com/download/dotnet/8.0**.
2. Under **SDK 8.0.x**, download the **Windows x64** installer and run it. (If you already build the NWC Exporter on this PC, you have it.)
3. Check it worked: open **Command Prompt** and type `dotnet --list-sdks`. You should see a line starting with `8.0`.

### 2. Get the code

Either:

- **Download a ZIP:** on GitHub, open this repository, switch to the branch `claude/determined-einstein-x024aj`, click **Code → Download ZIP**, and unzip it somewhere like `Documents\FinanceAgent-demo`. Or:
- **Use git:** `git clone -b claude/determined-einstein-x024aj https://github.com/jdawg2213/nwcExporter.git`

The app is in the **`FinanceAgent`** folder.

### 3. Start it

Open the `FinanceAgent` folder and double-click **`start-demo.bat`**.

A black window opens. The first start takes a minute or two while it downloads packages and builds; then your browser opens at **http://localhost:5048**. (If the browser opens before the app is ready, wait until the window says `Now listening on: http://localhost:5048` and refresh.)

Keep the black window open while you use the app. Close it to stop.

> Windows may ask whether to allow `dotnet` through the firewall. You can click **Cancel**: the app only listens on your own computer (`localhost`), so it doesn't need network access.

### 4. Try it

1. **Choose a sample user.** Each one has a different role:

   | Person | Role | Sees |
   |---|---|---|
   | Dana Whitfield | Admin | Everything, plus Users & access |
   | Alex Moreno, Priya Raman | Finance | All financials, receivables, payables, projects, pipeline |
   | Marcus Chen, Elena Novak, Sam Okafor, Grace Lindqvist | Project manager | Only their own projects: progress, job costs, margins, invoices |
   | Jordan Ellis, Riley Park | Sales | Pipeline and the project list, without costs or margins |

2. **Dashboards:** change the date range, hover over charts, click **Table view**, then **Edit dashboard** to add, remove, move or resize widgets, or **+ New** to make another dashboard. Changes are saved per person.
3. **Ask the agent:** try the suggested questions, then your own:
   - "How are we doing this year vs last year?" then "what about 2025?"
   - "Which projects are over budget?" then "tell me about the Tidewater lab"
   - "Which invoices are more than 90 days overdue?"
   - "Which customers pay slowly?"
   - "Give me my weekly update"

   Open **Tools used** under an answer to see what the agent looked up, as Copilot shows it.
4. **Switch user** (top right) to **Grace Lindqvist** and ask "How much cash do we have?": she's refused because project managers can't see company financials. Ask about her projects instead.
5. As **Dana** (Admin), open **Users & access** to change someone's role, then switch to that person and see the difference.

### Things to know

- **Start over:** stop the app, delete `src\FinanceAgent.Api\financeagent.db`, and start it again. That rebuilds the sample data and resets everyone's dashboards.
- **Look at the raw data in Excel:** the `sample-data` folder has every table as a CSV file.
- **Port in use?** If something else uses port 5048, change `5048` in `src\FinanceAgent.Api\Properties\launchSettings.json`.
- **Mac or Linux:** install the .NET 8 SDK for your system from the same page, then in a terminal run `./start-demo.sh` from the `FinanceAgent` folder and open http://localhost:5048.
- **Visual Studio:** open `FinanceAgent.sln` and press F5.

---

## How the stand-in agent works

It reads your question, matches it to one of the 17 tools (P&L, monthly trend, cash, receivables, projects, pipeline and so on), and picks out details such as the period ("Q3 2025", "last quarter", "July"), a project code or name, a customer, a stage or a number of days. It then calls the tool as the signed-in user and writes the answer from the exact figures. It remembers the last question, so follow-ups like "what about 2025?" or "what's the cost breakdown on it?" work.

How it compares with Copilot Studio:

| | Stand-in agent (this demo) | Copilot Studio agent (later) |
|---|---|---|
| Runs | On your computer, offline | In Microsoft 365 |
| Understands | Keywords and common phrasings | Free-form language |
| Tools and data | The same 17 tools | The same 17 tools |
| Access levels | Enforced by the server | Enforced by the server, the same way |
| Wording | Templates | Written by the AI |

Figures are identical either way: the service calculates every number, and the agent only presents it. The code is in `src/FinanceAgent.Api/Agent/DemoAgent.cs`.

## What's in the folder

```
FinanceAgent/
├─ start-demo.bat / start-demo.sh     double-click to run
├─ src/FinanceAgent.Api/              the app (ASP.NET Core 8, SQLite)
│  ├─ Data/                           data model and the sample-data generator
│  ├─ Services/                       all calculations, findings and the weekly digest
│  ├─ Security/                       roles, permissions and sign-in
│  ├─ Api/                            the agent tools (one list drives the endpoints and the OpenAPI file)
│  ├─ Agent/                          the stand-in agent
│  └─ wwwroot/                        the web pages (plain HTML/CSS/JS, no build step)
├─ tests/                             38 automated tests (access rules, math, agent)
├─ sample-data/                       the sample tables as CSV
└─ copilot-studio/                    agent instructions and connector files for Copilot Studio
```

Run the tests with `dotnet test` from the `FinanceAgent` folder.

## Moving to Copilot Studio later

When you're ready to try it at work, `copilot-studio/SETUP.md` covers hosting the app, switching sign-in to work accounts, and creating the Copilot Studio agent with the files in that folder.
