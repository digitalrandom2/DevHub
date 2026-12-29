# Digital Random | DevHub

DevHub will let someone who has never written code turn an idea, in English or Khmer, into a small tested Windows app.

- [Version 1 spec](https://claude.ai/artifact/5XvuNH5nkssYhfyWwdeXPB) (private to the owner)
- [Master prompt](docs/Digital_Random_DevHub_Master_Prompt.md), the long-term goal

## What works today

| Part | Status |
| --- | --- |
| Projects, saved versions, going back, recovery after a crash | Built |
| Archive for discontinued projects | Built |
| Free local AI, plan, locked checks, build and repair | Built. The real AI made three of three small apps. A bigger one failed at the window |
| Codex as an optional reviewer, using your ChatGPT plan | Built |
| Claude Code as a backup reviewer | Not started |
| Beginner questions and Khmer screens | Not started |
| Private backup to GitHub, and bringing everything back on a new PC | Built. Still to be tried with a real account |
| Managing existing GitHub projects | Not started |
| Setup, sharing and installer | Not started |

You describe an app, DevHub shows a plan, and after you agree the AI on your own PC writes the app. DevHub builds it, checks it and keeps every version.

You need two free programs:

- [Magnitude](https://magnitude.dev) with a model installed, open while DevHub works.
- Microsoft's [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). DevHub tells you if it is missing.

## Get the app

1. Open the [latest test runs](https://github.com/digitalrandom2/DevHub/actions/workflows/test.yml) and choose the newest one with a green tick.
2. Under **Artifacts**, download **DevHub-windows** and unzip it.
3. Open `DevHub.exe`. Windows may warn you, because the app is not signed.

Your projects are saved in the `DevHub Projects` folder in your user folder. **Back up or move to a new PC** copies them to a private repository named `DevHub-Backup` in your GitHub account. It needs [Git for Windows](https://git-scm.com/download/win) for the sign-in.

## For developers

You need the .NET 10 SDK.

```
dotnet test DevHub.slnx                        # on Windows: everything
dotnet test tests/DevHub.Core.Tests            # on any system: projects, storage and versions
powershell -ExecutionPolicy Bypass -File scripts/build.ps1   # makes artifacts\app\DevHub.exe
```

- `src/DevHub.Core` holds projects and versions. It has no screens.
- `src/DevHub.App` is the Windows app.
- `src/DevHub.Core/Template` is the starting point of every app that DevHub makes.
- `tools/DevHub.Trial` asks the real AI on your PC to build three small apps and one normal one, and reports the result:
  `dotnet run --project tools/DevHub.Trial -- C:\some\new-folder`

The AI only returns file contents. DevHub decides which files it may write, runs the build, and never gives it a command line. Finished apps are not in a sandbox: they run with your normal Windows permissions.

Each project folder looks like this:

| Item | Contents |
| --- | --- |
| `app` | The working app |
| `draft` | The copy being changed, if there is one |
| `trial-data` | A copy of the data, used while trying a change |
| `data` | What the owner typed into the app. Going back never touches it |
| `history.git` | Every saved version |
| `project.json` | The project's name, ID and whether it is archived, used to rebuild DevHub's list if it is lost |

`bin`, `obj`, `.vs` and `.git` folders are not saved in versions.
