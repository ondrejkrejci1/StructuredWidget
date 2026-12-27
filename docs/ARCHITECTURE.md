# Technical architecture

## Component map

| File | Responsibility |
|---|---|
| Program.cs | Single-instance WPF launch, self-test and local UI image diagnostic |
| MainWindow.xaml / .xaml.cs | Desktop presentation, tray lifecycle, user interactions, refresh, writes and reconciliation |
| SettingsDialog.cs | Validated display and OAuth preferences |
| Models.cs | JSON contract, local-day model, persistence and fictional demo records |
| StructuredClient.cs | OAuth discovery, PKCE, loopback callback, token exchange and MCP transport |
| Desktop.cs | Native Win32 window placement, monitor/DPI and full-screen behavior |

## Data flow

The selected date is converted to an explicit system time zone. The client negotiates an MCP session, discovers supported tool names, requests the day, then normalizes it and caches the result locally. The UI presents the normalized snapshot. Demo data remains in memory. An unavailable server falls back to the last cached day, with remote editing disabled.

On a task action, the UI sends either an ordinary task identifier or a recurrence identifier plus date. Subtask mutations target the named subtask. After a write attempt, including an error, the widget reloads the day to confirm the actual state instead of blindly resending the operation. Shared tasks ask for confirmation first.

## Authorization boundary

The OAuth client validates discovered HTTPS endpoints and the issuer metadata, uses random state and PKCE S256, listens only on loopback and saves the session via DPAPI under the current Windows user. No account credentials or API keys are compiled into the source. Session identifiers are kept in memory. The app does not share the ChatGPT login. Service approval may be needed for client registration; the service controls the granted scopes.

## Storage

All runtime state is outside the source tree, under LocalApplicationData/StructuredWidget. JSON snapshots and settings are local plaintext; OAuth session data is Windows-user-encrypted. Writes use temporary files before replacement. Disconnect deletes local cached days and session data. Automatic launch uses the current user's registry Run key and the actual executable path.

The UI and native desktop code target Windows specifically; matching physical-monitor DPI and shell behavior need device testing.
