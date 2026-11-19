# Azunote Monaco prototype

This branch uses Monaco Editor 0.57.0 inside WinUI's WebView2 control for every
document window. The existing Azunote document, file workflows, backup system,
external-tool edits and shared undo history remain in the host. A collapsed
Azunyan control supplies existing shell command adapters; this is not a removal
of the Azunyan dependency.

## Build and run

Install Node.js 22 or newer and the repository's normal Windows/.NET prerequisites.
From the repository root:

```powershell
dotnet build src/Azunote/Azunote.csproj -c Debug
& ./src/Azunote/bin/Debug/net10.0-windows10.0.19041.0/win-x64/Azunote.exe
```

MSBuild restores the locked npm packages and bundles Monaco and its language
workers. Build and publish output includes the web assets in `Monaco/`.
The application requires an installed Microsoft Edge WebView2 Runtime.
No local HTTP server, CDN, or network access is needed at runtime. Local content
is mapped to an HTTPS virtual host; document text travels as JSON messages and
is never interpolated into HTML or JavaScript.

The WebView2 profile is under `%LOCALAPPDATA%/Azunote/MonacoWebView2`.
For an isolated set of settings and document backups, create an empty `appdata`
directory beside this development executable before launching it.

## Connected behavior

- Text, primary selection, file loading/saving, status, find/replace and go-to-line.
- Host undo/redo, including commands from Monaco's context menu.
- Duplicate document windows share text and host history.
- Theme, font, wrapping, indentation and read-only state.
- Monaco syntax, completion, folding and multiple-caret editing. Unsupported
  custom language modes use plain text.
- Edits use line/column positions so CRLF, LF and CR documents have matching
  cursor positions. Monaco displays LF internally; the host retains file format.
- Revision checks reject stale edits. If concurrent edits conflict, a notice can
  open the retained local text in another window before continuing.

## Prototype limits

Azunote's custom syntax/completion providers, LSP visual providers, symbol
highlights, editor-specific context-menu tools and inline chat are not connected
to the Monaco surface. Inline-prompt tools show a notice and cancel. Formatting
and other host commands that change document text can still apply their edits.
Monaco owns its editing shortcuts; external-tool shortcut overrides are not yet
forwarded from the web surface. The host currently records each Monaco content
change as one undo step, including a combined replacement for multi-caret edits.

IME composition with a real Japanese keyboard, screen readers, ARM64 and Native
AOT publishing require separate acceptance checks.

## Verification

```powershell
cd src/Azunote/Monaco
npm test
node smoke.mjs
```

The Windows smoke test needs the Debug x64 build and no running development
instance. It starts the real application with a fresh WebView2 profile and a
temporary document, exercises the Monaco editing command and application
shortcuts through the WebView2 debugger, and checks saved bytes and undo/redo.
It also edits a duplicate window and checks the original view receives the edit.
It terminates only the process it started. It leaves its test document/profile
in the printed temporary directory for inspection.
