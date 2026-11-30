# Clipboard interoperability validation

This checklist covers the changes in PR #3 (issues #1 and #2). Use synthetic clipboard data only. No real clipboard history, personal file names, raw logs, screenshots or application lists are needed for an issue report.

## Automated validation

Use the existing Windows build workflow once the implementation is ready. Do not add a runner, workflow or publish a release just to test the patch.

The regression suite uses synthetic byte arrays, bitmap pixels and injected clipboard contention. It intentionally does not modify the actual system clipboard during CI. It checks declared RTF code pages, explicit failure for unrepresentable literal characters, bounded clipboard acquisition and the no-retry guarantee once transfer begins.

## Manual Windows validation (after successful build)

- [ ] Launch Clipboard+ and PasteBar together. Confirm both history monitors are enabled.
- [ ] Copy synthetic Unicode text from a text editor; find it in both histories.
- [ ] Restore different text entries from each application repeatedly; paste into a text editor and compare expected text.
- [ ] Confirm no multi-second WPF Flush failure or duplicate error notifications occur during normal use.
- [ ] Copy a small synthetic screenshot and an image from a browser; check both histories and paste each into Paint.
- [ ] Test PNG with transparency, an opaque BMP/DIB image, a DIBV5 image and a bitmap-only source where available.
- [ ] Copy formatted text (RTF) and restore as RTF and as plain text; check both formatting and Unicode, including a declared code page different from the Windows ANSI page (e.g. CP1251 Cyrillic on a CP1252 system).
- [ ] Restore a large synthetic screenshot while another application briefly holds the clipboard; confirm preparation occurs once, only acquisition is retried and no duplicate paste or notification occurs.
- [ ] Copy two synthetic temporary files in Explorer and restore as files, sorted files and paths; confirm Explorer pastes copies, not moves.
- [ ] Test Copy & Paste and Copy & Delete, including temporary clipboard contention. Verify no stale paste or deletion on failed copy.
- [ ] Clear the clipboard while another application holds it; verify bounded retries, no stale cached state on failure, and serialization with restore actions.
- [ ] Pause/stop monitoring and close Flow Launcher during a delayed capture or queued copy; confirm no pending capture is committed after stop and no disposed-resource errors occur.
- [ ] Copy several different items rapidly; confirm a delayed image read never replaces a newer record.
- [ ] Stop PasteBar and repeat basic text and image tests to check standalone behavior.
- [ ] Restart Flow Launcher with persistence enabled; check that synthetic saved images restore normally.

If clipboard access is genuinely unavailable throughout all retry attempts, one error notification is expected. Check sanitized error codes and stages only. Clipboard sequence checks deliberately abandon a stale read rather than attribute newer data to an earlier event. The Windows clipboard remains a shared exclusive resource; the patch cannot force another application to release its lock.
