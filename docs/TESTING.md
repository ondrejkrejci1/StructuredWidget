# Verification

Run the offline self-test documented in the README. A Windows CI workflow is provided to compile and exercise it on an appropriate runner; no CI run is claimed until GitHub reports a result.

Manual Windows smoke test (use a test account or synthetic plan):

1. Build and launch. Check that the tray icon appears, the widget restores from the tray, and a second process does not start a second widget.
2. Enable demo mode, navigate between days, expand a task and toggle task/subtask completion. Confirm no live account changes occur.
3. Import a synthetic JSON day and check it remains read-only. Confirm hidden and inbox tasks do not appear.
4. Test position and resizing, idle fading, full-screen application behavior, Show Desktop and multiple monitors with different DPI settings.
5. Connect an account only when authorized; use a test task. Verify day and time zone, a single completion change and subsequent reload. Verify shared-task confirmation.
6. Disconnect network connectivity. Confirm the snapshot is marked offline and editing is unavailable. Reconnect and verify refresh.
7. Disconnect the account and confirm local token and cached plan removal, without changes to the remote planner.

For this source packaging, source files were inspected, machine-specific paths checked, and normal XML inputs validated; a Windows execution was not performed. Verify the build, self-test and live integration before publishing binaries.
