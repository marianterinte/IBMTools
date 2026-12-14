# Connectivity in DEV PRISM AI

Use **Connectivity** in the workspace sidebar for all providers. In the **MCP** tab, choose [**Global**](https://localhost:5081/settings/mcp) for shared sign-ins and default profiles, or **This project** to manage the active project's source links and any supported profile override. Select a provider card to open its details. The **Figma** card has **Figma Remote** and **Figma Desktop** tabs and reflects the method selected there. The former global and project connection URLs still open the corresponding scope. The second tab, [**AI settings**](https://localhost:5081/settings/mcp?tab=ai), manages PC-wide AI profiles.

The sidebar adds a shortcut with a green dot when a provider reports a verified connection. The shortcut opens the provider's details (and the verified Figma method). A saved credential alone is not a connection; the dot does not guarantee access to any particular board or file.

| Provider | MCP server URL | Resource link saved in the project |
|---|---|---|
| Figma | `https://mcp.figma.com/mcp` (predefined) | A design file or frame URL. **Check source** requires a frame link with its node ID. |
| Azure DevOps | `https://mcp.dev.azure.com/<organization>` (replace the organization slug and save) | A Boards project or work item link. **Check source** requires a work item in the organization configured in the effective profile. |

**Global** and **This project** change the settings view while keeping the working project selected. Opening either view does not change credentials, profiles, or resource links. **Back to project** restores the last work view in the same tab.

| Connection | What is shared | What belongs to the project |
|---|---|---|
| GitHub Projects | One OAuth setup and sign-in on this PC; reconnecting or disconnecting applies to all Prism projects. | Saved board links and the active tracker. Adding a link does not replace the shared account or set the tracker. |
| [Penpot local](local-penpot.md) | One verified PAT on this PC, shared by both views. The card uses the local API, not MCP. | Saved design links. Adding or removing a link does not change the PAT. |
| Figma Remote MCP / Azure DevOps | Global profile settings are the default. Projects that inherit the same profile share its local sign-in; a project override has its own authorization. | An explicit profile override applies only to this project. **Use global profile** removes that override without editing the global profile or deleting links. |
| Figma REST (PAT) | One saved token on this PC, independent of Figma Remote MCP. | Design links and the file/frame being verified. |

A project can select another approved Azure DevOps organization or disable its project profile. Figma Remote MCP currently has one approved endpoint. The database stores profile settings and resource links, not provider secrets. The browser keeps navigation preferences, not credentials. A green connection badge does not grant access to all resources; verify each saved link explicitly.

## Check Figma Desktop on this PC

1. On the same PC running DEV PRISM AI, open a design in Figma Desktop and enable the MCP server in Dev Mode. See the [Figma Desktop setup guide](https://developers.figma.com/docs/figma-mcp-server/local-server-installation/).
2. In **Connectivity → Figma → Figma Desktop**, select **Check Desktop connection**. The backend initializes MCP at the fixed address `http://127.0.0.1:3845/mcp` and looks for the Figma design tool in the tool list. It sends no OAuth credentials and does not invoke any tools. No callback or OAuth client registration is needed for this check.
3. **Connected to Figma Desktop** is the result of the last manual check, not a persistent session or confirmation of access to any frame. The check does not store a profile, change global or project overrides, read any design, or satisfy the remote Figma release gate. Project **Check source** still uses the remote profile.

## Figma Remote → Personal access token (REST)

1. In Figma web, open **Settings → Security → Personal access tokens**. Use a token with `file_content:read` and an expiry; check that the generating account can open the design. See [Figma's PAT instructions](https://developers.figma.com/docs/rest-api/personal-access-tokens/). An OAuth app, client secret and Figma Desktop are not required for REST.
2. Open [MCP settings → Figma Remote](https://localhost:5081/settings/mcp?provider=figma) and choose **Personal access token (REST)**. Paste the token into the password field and select **Save token**. Saving does not call Figma. The token stays in Windows current-user DPAPI storage (`figma-rest-pat.dpapi`) and is not returned to the browser. Prism does not read `.txt` secrets or OpenCode configuration. **Remove local token** clears only the copy on this PC; revoke the grant in Figma separately.
3. In Figma Design, right-click the frame or layer and select **Copy link to selection**. In **Global → Figma → Figma Remote → Test connection**, select the project if prompted and save the link to it if not already listed. Select **Connect** next to that frame. The same check is available in **Project → Connections → Figma → Figma Remote**. A file-only link needs a node ID to verify a frame. Only a successful read shows a green **Connected** card and **Verified** next to that frame. **Details** shows the node name, type, ID, file version if returned, and check time. This is a result for the selected project and token in the open settings view, not an ongoing PAT session or blanket file access.
4. A rejected read can mean an invalid or expired token, missing `file_content:read`, or no access to that file. Starter has a limited REST quota for file-node reads. On `429`, the UI displays when Figma advised retrying, if supplied; there is no background retry. See [Figma REST rate limits](https://developers.figma.com/docs/rest-api/rate-limits/).

This route is an explicit REST preview, independent of the Figma Remote MCP profile. It does not meet the remote MCP release gate, and Prism never switches to it automatically. No database migration is needed.

**Verified locally (2026-12-08):** Release build, web lint/type/build and the settings card on loopback HTTPS passed. A synthetic token was saved to a DPAPI file, omitted from responses, and removed. The token endpoint rejected missing Origin (`403`) and invalid input (`400`); the read route rejected a source from another project (`404`) and a missing token (`409`).

**Verified live (2026-12-08):** The project-scoped REST route used the operator's saved PAT to read `Farfuria · Homepage` (`3:682`). Figma returned the matching node and seven short text excerpts. This verifies REST access to that node only.

**Verified locally (2026-12-08):** The HTTPS project view shows one Figma card. Keyboard navigation switches between the Remote and Desktop tabs. After a successful Remote read, the card showed **Connected** in green while **Details** stayed collapsed. Switching to an unchecked Desktop tab showed **Not checked**; switching back restored the Remote result in the open view. Web lint and build passed.

## GitHub Projects preview

1. On GitHub, register a personal [OAuth App](https://github.com/settings/applications/new), for example **DevPrism Local**. Set **Homepage URL** to `https://localhost:5081` and **Authorization callback URL** to `https://localhost:5081/oauth/mcp/github`. Generate a client secret. This is a registration for DEV PRISM AI, not a personal access token or GitHub password.
2. Open the **GitHub Projects** card in MCP settings or a project's **Connections** page. Select **Set up GitHub sign-in**, enter the Client ID and Client Secret, and select **Save credentials**. The backend uses Windows DPAPI for the current user. Alternatively, supply `Mcp__GitHub__ClientId` and `Mcp__GitHub__ClientSecret` to the backend through a local secret store before starting it. Do not share credentials or callback URLs containing an authorization code.
3. Select **Connect GitHub**, authorize the app on github.com, and return to DEV PRISM AI. The default grant is `read:project`. **Authorize board writing** requests `project` for explicitly approved starter delivery when the GitHub board does not auto-add the issue. On Windows, a verified grant is protected with current-user DPAPI so it survives an app restart; it is not stored in the database or browser. The local grant expires at the provider expiry or after 30 days, whichever comes first. Existing memory-only sessions need one reconnect. **Edit GitHub credentials** replaces the OAuth pair and clears its grant. **Disconnect locally** removes the saved session, not the authorization at GitHub.
4. In a project's **Connections → GitHub Projects**, save a personal or organization Projects v2 link. View-specific suffixes are allowed on input; DEV PRISM AI stores the canonical project link. Select **Load board** to read it or **Refresh board** to reread it. Only board metadata and items from the selected project are requested. DEV PRISM AI shows up to 200 items grouped by **Status**, not GitHub view filters, archived items, or custom layouts. Inaccessible item details are indicated. Edit the original in GitHub.

The preview calls the [official read-only Projects MCP endpoint](https://github.com/github/github-mcp-server/blob/main/docs/remote-server.md) and does not substitute REST. The adapter accepts both legacy JSON text and the newer method-tagged MCP response. A successful OAuth or MCP connection does not prove that a specific board is accessible: the board read returns HTTP 200 only with a board, and on failure reports whether initialization, tool discovery, project details, fields, or items failed. Logs contain only the operation, classified outcome, and available protocol/HTTP codes, not provider payloads or credentials. GitHub remains separate from the required Azure DevOps/Figma remote-read gates.

**Send new repo issues to the board:** in the repository's GitHub **Settings → General → Features**, check that **Issues** is enabled. In the GitHub Project, open **⋯ → Workflows → Auto-add to project → Edit**, select the target repository and use `is:issue is:open` (or add a label criterion for a narrower flow). Choose **Save and turn on workflow**. This applies when an issue is created or updated; add existing issues manually by pasting the issue URL into **Add item**. In Prism, select the active board from **Features → Active tracker** and save `owner/repo` in **Delivery settings**. The GitHub workflow adds issues created in GitHub; it does not grant Prism permission to create them. See [GitHub's workflow guide](https://docs.github.com/en/issues/planning-and-tracking-with-projects/automating-your-project/adding-items-automatically).

## Configure remote authorization on each PC

### Figma Remote

1. For a new custom MCP client, select **Join the waitlist** in the [official Figma Remote setup guide](https://developers.figma.com/docs/figma-mcp-server/remote-server-installation/). Identify DEV PRISM AI as your custom client and follow Figma's onboarding instructions. Do not include the Client Secret in the request. Creating a REST OAuth app in My Apps, saving a callback or publishing that app does not confirm remote MCP eligibility. No public approval indicator in My Apps is documented for this flow.
2. Use the eligible client's **Client ID** and **Client Secret**, with the exact redirect URI `https://localhost:5081/oauth/mcp/figma`. DEV PRISM AI uses authorization code with PKCE (S256) and requests `mcp:connect`.
3. On Windows, open **MCP settings → Figma MCP (Remote) → Set up Figma sign-in**. Enter both values and select **Save credentials**. The backend stores the pair using Windows DPAPI (current user) under `%LOCALAPPDATA%\DevPrismAi`. Neither value is returned by the credential API or saved to the shared database or browser storage. The values are active without restarting. **Manage Figma credentials** can replace or remove them, clearing local Figma sign-ins and any pending Figma authorization. Removing the local pair does not revoke the grant at Figma.
4. Select **Connect**, approve access in the browser, and look for **Connected to MCP**. Saving credentials only enables the attempt; it does not contact Figma or prove eligibility. A failed authorization alone does not diagnose whether it was an unapproved client, a mismatched callback, or another provider error.

Alternatively, supply `Mcp__Figma__ClientId` and `Mcp__Figma__ClientSecret` to the backend through an approved local secret store before startup. If either is supplied externally, the in-app editor is read-only. Use this method on platforms where the Windows store is not available. Never place the secret in chat, source control, command history, Neon, or regular application settings.

### Azure DevOps

Supply `Mcp__AzureDevOps__TenantId` and `Mcp__AzureDevOps__ClientId` to the backend at startup. Use a [Microsoft Entra public client](https://learn.microsoft.com/en-us/azure/devops/mcp-server/remote-mcp-server?view=azure-devops) approved for the target tenant, with `http://localhost` registered for the MSAL system browser callback and delegated `wit.read` consent on the Azure DevOps MCP resource. No client secret or write permission is needed for Boards verification.

## Connect and verify

1. Save the intended profile and select **Connect**. Finish provider sign-in and any required consent in the browser. Figma redirects back to the originating settings page; Entra uses its own temporary system browser callback. Do not share any callback URL or authorization code.
2. **Connected to MCP** means authenticated MCP negotiation and tool discovery succeeded at the last check, not that any specific file or work item is readable. **Refresh status** rechecks through MCP without importing or renewing the OAuth grant; if authorization expired, select **Connect** again. **Disconnect locally** clears this process's authorization and observation, not the OAuth grant at the provider.
3. In the project's **Connections** view, open **Azure DevOps** or **Figma Remote** to find that provider’s **Project source links**. Save a link to an authorized disposable work item or frame and select **Check source**. For Boards, the ID, project, title, and an additional meaningful field must match. For Figma, the read is bound to the selected file and node; a text response is reported without claiming independent identity/content validation or importing it. Cached resource history, ingestion, and provider writes are not part of this increment.

## Evidence and limits

- On the development PostgreSQL database, migration `20261126081707_McpProfiles` added the profile table and indexes without rewriting previous data. The packaged app returned HTTP 200 for readiness, global settings and inherited project profiles. It rejected a missing Origin, an unapproved endpoint, a stale profile version, an unknown project, and an invalid OAuth callback state.
- The actual Figma endpoint required sign-in on an unauthenticated refresh. The browser walkthrough tested authorization return and source status with fixtures, not a real account. No authenticated Figma or Azure DevOps read was demonstrated in this increment. Both G0 gates remain open; see the [remote read runbook](local-mvp-remote-read-runbook.md) and [provider evidence](local-mvp-g0-evidence.md).
