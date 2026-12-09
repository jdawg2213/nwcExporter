# Set up the email agent

The email agent runs in Microsoft 365, not on your PC. It works the same whether you use classic Outlook, new Outlook or Outlook on the web. It runs even when your PC is off.

Each time a new email arrives in your Inbox, the agent:

1. sends the email to a **Copilot prompt**, which decides its type (RFI, Submittal, Invoice and so on), its priority, whether it needs a reply, and a one-line summary
2. tags the email in Outlook with its type as a category
3. flags the email for follow-up if it needs a reply
4. moves the email to that type's folder, such as `Inbox/RFI`
5. adds a row for the email to `EmailAgentLog.xlsx` in your OneDrive

**Email Dashboard.html** reads that Excel file and shows all of your sorted emails by type.

The agent only handles emails that arrive after you turn it on. For older emails in classic Outlook, use the keyword scan (`Run Dashboard.bat`).

## Before you start: check with IT

You need:

- a Microsoft 365 work account with **Power Automate**. Most work accounts include it; you can check at make.powerautomate.com.
- permission to use **AI prompts** in Power Automate. In Power Automate, the "Run a prompt" step is Microsoft's Copilot technology (AI Builder). Depending on your company's licences, it may need AI Builder credits, Copilot Studio credits or a Power Automate Premium licence.

Ask IT: *"Can I use the 'Run a prompt' AI action in Power Automate, under our Copilot approval, to sort my own email?"* It's the only AI step in this setup. Every other step is ordinary Outlook and Excel automation.

Microsoft renames these menus fairly often. If a name below doesn't match what you see, search for the closest one.

## Step 1: Put the log file in OneDrive

1. In OneDrive, create a folder called `EmailAgent`.
2. Upload `EmailAgentLog.xlsx` from this folder into it. Don't rename the columns or the table. The table must stay named `EmailLog`, because the dashboard and the flow both look for those names.
3. So the dashboard can read the file on your PC: make sure OneDrive syncs that folder. It's synced if `EmailAgent` appears under OneDrive in File Explorer. If not, download the file whenever you want to view the dashboard.

## Step 2: Create the folders and categories in Outlook

1. Under your Inbox, create one folder for each type: `RFI`, `Submittal`, `Change order`, `Invoice`, `Schedule`, `Urgent`. Emails of type **Other** stay in the Inbox.
2. This step is optional. In Outlook, create color categories with the same names, so the tags show in color. If you skip it, the tags still appear, just without color.

## Step 3: Create the Copilot prompt

1. Go to make.powerautomate.com, then **AI hub** (or **AI models**) → **Prompts** → **Build your own prompt**.
2. Name it `Sort email`.
3. Paste in the text from `copilot-prompt.txt`.
4. Replace `[From]`, `[Subject]` and `[Body]` with three **text inputs** named `From`, `Subject` and `Body`. Use the prompt editor's **Add content → Text** (or **+ Input**) button.
5. Set the output to **JSON**, if that option is offered.
6. Test it with a real email or two, then click **Save**.

To change the types later, edit the list in the prompt and create matching Outlook folders. Then add matching cases in step 4 (H).

## Step 4: Build the flow

Go to **Create** → **Automated cloud flow**. Name it `Email agent` and pick the trigger **When a new email arrives (V3)** (Office 365 Outlook). Then add these steps in this order.

**A. Trigger settings**
- Folder: `Inbox`.
- Open the trigger's **Settings** and turn on **Concurrency control** with **Degree of parallelism = 1**. Without this, two emails arriving together can clash when writing to Excel.

**B. Initialize variable**
- Name `MessageId`, type String, value: the trigger's **Message Id**.

**C. Html to text** (Content Conversion)
- Content: the trigger's **Body**.

**D. Run a prompt** (AI Builder)
- Prompt: `Sort email`
- From: trigger **From**
- Subject: trigger **Subject**
- Body: expression `take(body('Html_to_text'), 6000)`. This limits very long emails to their first 6,000 characters.

**E. Parse JSON**
- Content: the prompt's output text. Depending on the version it's called **Text** or **Response**.
- Schema: paste this:
  ```json
  {"type":"object","properties":{"type":{"type":"string"},"priority":{"type":"string"},"needsReply":{"type":"boolean"},"summary":{"type":"string"}}}
  ```
- If the prompt already shows `type`, `priority`, `needsReply` and `summary` as separate dynamic values, you can skip this step and use those directly.

**F. Tag the email in Outlook**
- If your Outlook connector has an **Assign category** action, use it with the trigger's Message Id and the parsed `type`.
- Otherwise add **Send an HTTP request** (Office 365 Outlook):
  - URI: `https://graph.microsoft.com/v1.0/me/messages/@{variables('MessageId')}`
  - Method: `PATCH`
  - Body: `{"categories": ["@{body('Parse_JSON')?['type']}"]}`
  - Content-Type: `application/json`

**G. Condition**: `needsReply` is equal to `true`
- In **If yes**, add **Flag email (V2)**. Message Id: variable `MessageId`. Flag Status: `flagged`.
- Leave **If no** empty.

Do steps F and G before H. Moving an email changes its ID, so it has to be the last change made to the email.

**H. Switch** on the parsed `type`
- Add one case for each type that has a folder: `RFI`, `Submittal`, `Change order`, `Invoice`, `Schedule`, `Urgent`. Each case name must match the type exactly.
- In each case, add:
  1. **Move email (V2)**: Message Id = variable `MessageId`, Folder = that type's folder.
  2. **Set variable**: `MessageId` = the **Id** returned by that Move email step. This keeps the link to the email working after the move.
- Leave **Default** empty, so emails of type Other stay in the Inbox.

**I. Add a row into a table** (Excel Online (Business))
- Location: OneDrive for Business. Document Library: OneDrive. File: `/EmailAgent/EmailAgentLog.xlsx`. Table: `EmailLog`.
- Fill in the columns:

| Column | Value |
|---|---|
| Received | trigger **Received Time** |
| From | trigger **From** |
| FromAddress | trigger **From** |
| Subject | trigger **Subject** |
| Type | parsed `type` |
| Priority | parsed `priority` |
| NeedsReply | expression `if(body('Parse_JSON')?['needsReply'], 'Yes', 'No')` |
| Summary | parsed `summary` |
| Folder | expression `if(equals(body('Parse_JSON')?['type'], 'Other'), 'Inbox', concat('Inbox/', body('Parse_JSON')?['type']))` |
| MessageId | variable `MessageId` |
| Link | expression `concat('https://outlook.office.com/mail/deeplink/read/', encodeUriComponent(variables('MessageId')))` |

If you skipped step E, change `body('Parse_JSON')?['...']` in these expressions to the prompt's own output values.

**J. Save the flow**, then send yourself a test email, such as "RFI: question about the door hardware spec". After a minute, check that:
- the email is in `Inbox/RFI` with an `RFI` category
- a new row appears in `EmailAgentLog.xlsx`
- the flow's **Run history** shows every step in green

If a step is red, click it to see the error. Most failures are a folder or table name that doesn't match exactly.

## Step 5: Open the dashboard

1. Open **Email Dashboard.html**, in the same folder as this program, with Edge or Chrome.
2. Click **Open email agent log...** and choose `EmailAgentLog.xlsx` from your OneDrive folder.
3. Next time, the page offers **Open EmailAgentLog.xlsx again**, which opens it with one click. To pick up emails that arrived while the page was open, click **Reload log**.

The dashboard shows emails by type and over time, a count of emails that need a reply, and the full list with each email's summary. Clicking a subject opens that email in Outlook on the web. The Excel file is read on your PC and isn't uploaded anywhere.

## Using it as a team

Each person can build the same flow for their own mailbox, or one flow can watch a **shared mailbox**: use **When a new email arrives in a shared mailbox (V2)** as the trigger. The dashboard works the same either way: open whichever log file you want to see.

## Turning it off

In Power Automate, open **My flows** and turn off `Email agent`. Emails that were already sorted stay where they are.
