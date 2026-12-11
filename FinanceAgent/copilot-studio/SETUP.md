# Setting up the Copilot Studio agent (later, at work)

This is for when you move from the local demo to your company's Microsoft 365. The local demo doesn't need any of it.

Copilot Studio's screens change often, so menu names below may differ slightly. The settings themselves stay the same.

## What's in this folder

| File | Use |
|---|---|
| `agent-instructions.txt` | Paste into the agent's **Instructions** box (about 3,800 characters; the limit is 8,000) |
| `finance-agent.swagger.json` | Connector definition for work-account (Entra ID) sign-in |
| `finance-agent.demo.swagger.json` | Connector definition for testing with sample users only |

Both connector files say `YOUR-APP.azurewebsites.net`. Regenerate them with your app's address:
`dotnet run --project ../src/FinanceAgent.Api -- --export-connector . --host your-app.azurewebsites.net`

## Agent settings

**Name:** Finance Agent

**Description** (people see it, and Microsoft 365 Copilot uses it to decide when to call the agent):
> Answers questions about Bramblewood Construction Group's finances: results and margins, cash, receivables and collections, vendor bills, project costs and backlog, and the sales pipeline. Uses live figures and shows each person only what their role allows.

**Instructions:** paste `agent-instructions.txt`.

**Suggested prompts:**

| Title | Prompt |
|---|---|
| Weekly update | Give me my weekly update |
| Year vs last year | How are we doing this year compared with last year? |
| Over budget | Which projects are over budget? |
| Collections | Which invoices are more than 60 days overdue? |
| Cash | How much cash do we have, and what's due to vendors in the next 14 days? |
| Pipeline | What's in the pipeline and what's our win rate? |

**Settings:**

| Setting | Value | Why |
|---|---|---|
| Orchestration | Generative (on) | Lets the agent choose tools from their descriptions |
| Knowledge sources | None | All answers should come from the tools |
| Use general knowledge / web search | Off | Stops it answering financial questions from outside data |
| Authentication | Authenticate with Microsoft | Needed so each user's identity reaches the tools |
| Tool credentials | **End user credentials** on every tool | Each person sees only their own access level |
| Content moderation | High | |

## Steps

1. **Host the app** somewhere your company approves (for example Azure App Service), with HTTPS.
2. **Register two apps in Microsoft Entra ID** (IT usually does this):
   - *Finance Agent API*: under **Expose an API**, set the Application ID URI to `api://<client-id>` and add a scope `access_as_user`. Under **Authentication**, add a **Single-page application** platform with the redirect URI `https://<your-app>/`.
   - *Finance Agent Connector*: create a client secret, and under **API permissions** add *Finance Agent API → access_as_user* and grant admin consent.
3. **Configure the app** (`appsettings.json` or App Service settings): `Auth:Mode` = `EntraId`, `Auth:EntraId:TenantId`, `Auth:EntraId:ClientId` (the API app). In **Users & access**, set each person's email to match their work account.
4. **Create the custom connector** (Copilot Studio → Tools → Add a tool → New tool → Custom connector): import `finance-agent.swagger.json`. On **Security**, choose OAuth 2.0, identity provider *Azure Active Directory*, the connector app's client ID and secret, and resource URL `api://<API client id>`. Save, then copy the **Redirect URL** it shows into the connector app registration's redirect URIs. Test with **whoAmI**.
5. **Create the agent** with the settings above, and add all 17 connector actions as tools with end-user credentials.
6. **Test** in the test pane as a few different people, including a project manager asking about cash (it should refuse).
7. **Publish** to Teams and Microsoft 365 Copilot. To show the chat inside the dashboard, put the agent's web channel URL in `CopilotStudio:EmbedUrl`; the stand-in agent then steps aside.

**Weekly digest by email or Teams:** in Power Automate, a scheduled flow (for example Monday 7 am) can call the connector's **getWeeklyDigest** action and post the sections to a Teams channel. It runs with the access of the flow's connection owner, so use an account whose access suits the channel's audience.
