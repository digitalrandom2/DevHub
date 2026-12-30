# Development handoff

For the next developer or AI. Read this first, then [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).

## What this is

A Windows app for one owner with no coding experience and a small budget. It turns an idea in English or Khmer into a small tested Windows app. The long-term goal is in the [master prompt](docs/Digital_Random_DevHub_Master_Prompt.md).

## Rules from the owner

- Pull the latest main first. Use one branch for each task, and a pull request. Merge only after the tests pass and the owner agrees.
- Never force-push, overwrite a release or commit a password or key. This repository is public: keep private app code and security details out of it.
- Keep all existing features, data and settings.
- Update the version, [changelog](CHANGELOG.md), [feature registry](docs/FEATURE_REGISTRY.md), [test report](docs/TEST_REPORT.md) and this file.
- Prefer free tools. Ask before anything that costs money.
- Write for a beginner: short words, what happened, whether the work is safe, and what to do next.
- Say honestly what doesn't work yet. No buttons that do nothing.

## Where things stand

Version 0.2.0 completes Prompt 01, Foundation. Version 0.3.0 looks at GitHub apps and brings them in. Version 0.4.0 tests, builds and opens GitHub apps made with .NET. Version 0.5.0 changes such an app with Codex and sends a pull request. Version 0.6.0 does the same for Electron apps. Version 0.6.1 makes the change button easier to find. Version 0.7.0 merges a sent change and shows the next step. Version 0.8.0 lets the owner choose Claude, Codex or Magnitude. All of these are on main. Version 0.8.1 keeps Magnitude out of Claude's team unless the owner turns it on, and shows which AI is working. It is in review.

Open points:

1. The backup to a real GitHub account works (2026-12-29). Bringing it back on another PC has not been tried.
2. Khmer wording was written by an AI and needs a Khmer reader.
3. Messages from `DevHub.Core` are in English only.
4. Claude led one small real app on the owner's PC with 0.8.0 (2026-12-29). It gave the checks and the logic to Magnitude, and the window to Codex. 0.8.1 has not been tried there yet: check that the plan names only Claude and Codex.
5. The owner trusts Claude first, Codex second, and doesn't trust Magnitude with apps that matter. So `Settings.UseMagnitude` is off until the owner turns it on. See also `Prompts.Lead` and `Agents.Strengths`.
6. Claude shares out jobs only for apps that DevHub builds. A GitHub app is changed by one AI, and nobody reviews that change except its tests and the owner.

## Next phase

Connect the owner's existing GitHub apps as real projects, one app first:

1. Done in 0.3.0: look only. The owner chooses the branch, because the newest code may not be on main.
2. Done in 0.3.0: bring an app in with its own Git history (`GitHubCode`). Bringing in and updating only fetch.
3. Done in 0.4.0 for .NET: `GitHubAppWork` tests and publishes a copy in the project's `build` folder. Add commands for other kinds of app to `CommandService`, one kind at a time.
4. Done in 0.5.0 for .NET: `GitHubAppChange` changes a copy with Codex, and `GitHubCode.Send` is the only code that pushes to these repositories. It only makes new branches named `devhub/...`. Don't let the small local AI change large apps.
5. Done in 0.7.0: `GitHubAppChange.MergeAsync`, and the next step at the top of a GitHub app (`ShowProject` in `MainWindow`). The owner asked that DevHub itself always says what to do next. Keep that for new features.
6. Done in 0.6.0 for Electron: see `ElectronApp`. DevHub needs Node.js 22 or newer for these apps.

After that: automatic backup, an installer, and a small phone page to send ideas, follow progress, and approve or stop work. All work keeps running on the Windows PC. The owner agreed to this shape: the page is only a front end. The suggested design is that the PC connects outward to a private relay, so nothing on the PC is opened to the internet, and that the phone can only send a fixed set of requests. The build steps and their record already live in `DevHub.Core`. The questions asked before a real project changes are still in `MainWindow` (`MayChange`, `MayRun`), and must move to the core before a phone can answer them.

## Requested for the next update: ads, startup screen and update button in every app

The owner asked for this on 2026-12-30, in two messages, and wants it kept for the next update. **Don't start on the existing apps until the owner says so.** Nothing has been built.

What the owner asked for. All apps created under this project must have:

- Ad space at the top and at the bottom.
- A startup (splash) screen when the app opens. From AdHub, the owner can make it show a big square ad at any time.
- An update button on the startup screen, and the user can update automatically from there.

This is a standing rule for the next update of each app and for each new app.

How it was understood, to confirm with the owner before building:

- It covers all Digital Random apps, also those that are not public on the website. The first message named only the apps on the website, and the second widened it.
- The update button appears only when a newer version exists.
- "At any time" means the owner turns the ad on or off in AdHub without a new version of the app. It may also mean showing the ad while the app is already open.
- Not clear yet: whether it also covers DevHub itself, and the small apps that DevHub builds from an idea.

To settle first: how each app gets and checks an update today, which apps already have ad space, and what AdHub can already send to the apps. Each app must still open normally when it is offline or AdHub doesn't answer. Android asks the user to confirm an update that is installed outside a store, so there "automatically" can't be fully silent.

## Working on it

```
dotnet restore DevHub.slnx --locked-mode
dotnet test DevHub.slnx                  # Windows: everything
dotnet test tests/DevHub.Core.Tests      # any system
compile.bat                              # Windows: makes artifacts\app\DevHub.exe
```

- Set `DEVHUB_HOME` to an empty folder to run DevHub away from the owner's settings and projects.
- WPF compiles on Linux but can't run there. GitHub Actions clicks through the real window and keeps screenshots of every page.
- Warnings are errors. After changing a package, commit the new `packages.lock.json`.
- New text on a screen: use `{l:T '...'}` or `Texts.Get`, and add the Khmer in `Texts.Khmer.cs`. A test fails if one is missing on a page it visits.
- `ThemeMode` in WPF is still marked as a preview (WPF0001), so check the colors after a .NET update.
- `tools/DevHub.Trial` tries the real AIs on a PC that has them.
