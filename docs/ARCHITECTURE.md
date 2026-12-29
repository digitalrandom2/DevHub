# Architecture

## Choices

| Choice | Why |
| --- | --- |
| C# and WPF on .NET 10 | One language for the app, its core and the apps it makes. WPF is part of Windows development at Microsoft, needs no browser engine, and can be tested by clicking the real window |
| SQLite | One file, no server, safe when the PC stops in the middle of a save |
| LibGit2Sharp | Saved versions work without Git being installed. Git itself is only needed to sign in to GitHub |
| xUnit on GitHub Actions | Free for a public repository, and runs on real Windows |

There are two direct packages in the product: `Microsoft.Data.Sqlite` and `LibGit2Sharp`. Everything else comes with .NET. Electron and WebView apps were not chosen because they add a browser engine to download, update and keep in memory.

## Layers

`DevHub.Core` has no screens and runs on any system. `DevHub.App` has the screens. The layers inside the core are folders and classes, not separate assemblies, because one person's app gains nothing from more build projects.

| Layer | Where |
| --- | --- |
| UI | `src/DevHub.App`: `MainWindow` (projects and work), `Pages/` (one file per page), `Texts` (languages), `Services` (what the screens may use) |
| Domain | `Memory/Records.cs`, `ProjectLibrary.cs`, `ProjectHistory.cs` |
| Persistence | `Memory/Database.cs` (schema and upgrades), `Memory/ProjectMemory.cs`, `Settings.cs`, `SafeFiles.cs` |
| Providers | `IAiEngine` and `LocalAiEngine`, `IReviewEngine` with `CodexEngine` and `ClaudeEngine`, `AiTeam` (who does each job) |
| Execution | `Execution/CommandService.cs`, `GitHubAppWork.cs`, `GitHubAppChange.cs`, `Programs.cs`, `ProcessGroup.cs` |
| Builds and QA | `AppBuilder.cs`, `AppToolchain.cs`, `Template/`, `Sample/` |
| Release | `ProjectLibrary.ExportZip`, `scripts/build.ps1`. There is no installer yet |
| Integration | `IBackupAccount`, `IGitHubProjects` and `GitHubAccount`, `Backup.cs`, `Intake/`, `Setup/` |

## Stored shapes and their versions

| What | Where | Version |
| --- | --- | --- |
| Database | `%LOCALAPPDATA%\Digital Random\DevHub\devhub.db` | `PRAGMA user_version`, one entry in `Database.Upgrades` for each. Now 3 |
| Memory of a project | `memory.json` in the project folder | `FileSchema`. Now 1 |
| Export | `devhub-export.json` in the ZIP | `ExportSchema`. Now 1 |
| Build progress | `devhub.json` in an app | Enum numbers. Add new stages at the end |
| Settings | `settings.json` | New choices need a default |

Never change a released database upgrade. Add a new one, and a test that starts from the old database.

## Safety rules

1. An AI only returns the contents of files that DevHub asked for. It never gets a command line.
   `ClaudeEngine` starts Claude Code with no tools, no connected services and none of the owner's own Claude settings, and removes API keys so that nothing is billed by use. DevHub never signs in for the owner: Anthropic doesn't allow other apps to offer Claude sign-in.
2. Every program that runs for a project goes through `CommandService`. There is no shell. To allow a new command, add it to the list with a rule for its arguments. Three programs are outside it, because they never touch a project: Codex in `CodexEngine`, Claude Code in `ClaudeEngine` and Git's credential helper in `GitHubAccount`.
3. An import never runs anything, never follows links, and leaves out files that usually hold passwords.
4. A GitHub app is changed on a copy. `GitHubCode.Send` is the only code that pushes to such an app. It makes one new branch that starts with `devhub/`, never forces, and runs only after the owner agreed. `GitHubAccount.MergeAsync` is the only code that changes an existing branch. It merges only a pull request that DevHub sent, at exactly the version that was sent, after the owner agreed. `SourceFiles` decides which files an AI may see and change. A changed copy is built and tested on this PC before anybody reads its code.
5. `ElectronApp` holds what is special about Electron apps. npm is started through Node.js with a fixed list of steps. The app opens with `--user-data-dir` in the project's folder. An app that sets its own data folder in code would not follow this, so check that before adding one. Its AI may not change `package.json`, `scripts/`, a folder with a `wrangler` file, or files that such a folder imports.
6. The working app changes only when the owner clicks **Keep it** or goes back to a version.
7. Text is cleaned with `ProjectMemory.Redact` before it is logged. This catches common shapes of secrets, not all of them.

`CommandService` is not a sandbox. A finished app has the owner's normal Windows permissions.
