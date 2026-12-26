# Contributing

## Before you start

Open an issue for anything larger than a fix, so nobody builds something that does not fit.

## Rules for code

- Every button, setting and menu entry does what it says. Nothing is added as a placeholder.
- Say what the engine cannot do. Never imitate it.
- Never weaken Chromium's protection: no `--no-sandbox`, no disabled web security, no ignored certificate errors.
- Pages never get a way into .NET. Host objects and web messages stay off.
- Everything from a page, an add-on, a filter list or a download is untrusted.
- Secrets never reach logs, JSON files or plain database columns.
- Nothing is sent anywhere unless the user turned it on, or it is listed in [SECURITY.md](SECURITY.md).
- Only `eWeb.Chromium` may use WebView2 types. [ARCHITECTURE.md](ARCHITECTURE.md) explains the parts and the traps.

Warnings are errors. Icons are written as escapes such as ``.

## Before you open a pull request

```powershell
dotnet build eWeb.sln -c Release -p:Platform=x64
dotnet test --solution eWeb.sln -c Release -p:Platform=x64
```

The integration tests start the real engine against websites on your own PC and take about a minute. Add a test for what you change, and update [FEATURE_MATRIX.md](FEATURE_MATRIX.md) and [CHANGELOG.md](CHANGELOG.md) when users will notice it.

By contributing you agree that your work is published under the [MIT licence](LICENSE).
