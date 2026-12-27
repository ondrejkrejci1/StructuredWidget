# Structured Widget for Windows

An independent, Czech-language desktop companion for the Structured daily planner. Built with C# and WPF on .NET 8, the widget stays accessible from the Windows notification area and displays today's schedule without occupying the taskbar.

> **Status:** early source release based on the saved 1.0 project. This is not an official Structured product. Live account authorization, Windows desktop integration and API compatibility require verification on the target machine.

## Features

- Day navigation, activity times, notes and expandable subtasks.
- Task progress and countdown for an active scheduled activity.
- Completion changes for tasks and subtasks, read back from the server after a write; shared-task changes require confirmation.
- Configurable position, monitor, transparency, idle timeout, refresh interval and full-screen hiding.
- Offline cached plan or imported JSON (read-only), plus a fictional demo mode.
- Browser-based OAuth with PKCE and Windows user-level DPAPI credential storage.

## Quick start

Requirements: Windows 10 or 11, .NET 8 SDK with Windows desktop support, network access for live synchronization. Visual Studio 2022 with the .NET desktop development workload is optional.

From the extracted repository root, in PowerShell:

```powershell
dotnet build StructuredWidget.csproj -c Release
dotnet run --project StructuredWidget.csproj -c Release
```

The application is hidden from the taskbar. Open its notification-area icon to show it, access settings, change days or exit. The Czech UI is retained from the original application.

Choose the demo mode in Settings to explore without connecting an account. For live use, select **Připojit Structured**, then authorize the service in your browser. The independent client can use dynamic client registration when advertised; otherwise obtain your own approved public OAuth client ID and matching loopback redirect URI from Structured. Do not copy another application's credentials. Check the [service guidance](https://help.structured.app/en/articles/9871042) for supported integrations.

## Development and testing

```powershell
dotnet build StructuredWidget.csproj -c Release
$p = Start-Process -FilePath '.\bin\Release\net8.0-windows\StructuredWidget.exe' -ArgumentList '--self-test' -Wait -PassThru
$p.ExitCode
```

The self-test checks model parsing, local time conversion, visibility, progress, recurrence identifiers, synthetic SSE responses and demo data. A zero exit code indicates success. It requires no user credentials or network calls.

The source package does not contain compiled releases, account data or personal planner exports. See [architecture](docs/ARCHITECTURE.md), [testing](docs/TESTING.md), [contribution guidance](CONTRIBUTING.md) and [security](SECURITY.md).

## Privacy and limitations

Local files are stored under the current user's Windows LocalApplicationData folder. Credentials are DPAPI protected; settings and day caches may contain private information and should not be shared. Disconnect removes local session credentials and cached plans, not remote tasks.

This tool uses the Structured MCP endpoint and its currently advertised OAuth capabilities. Availability, authorization policy and tool names may change. It is not affiliated with or endorsed by Structured; service names identify compatibility and remain the property of their respective owners. MIT applies to the source included here, not to the Structured service or its trademarks.

## License

[MIT](LICENSE).
