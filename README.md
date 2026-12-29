# Digital Random | DevHub

DevHub will let someone who has never written code turn an idea, in English or Khmer, into a small tested Windows app.

- [Version 1 spec](https://claude.ai/artifact/5XvuNH5nkssYhfyWwdeXPB) (private to the owner)
- [Master prompt](docs/Digital_Random_DevHub_Master_Prompt.md), the long-term goal

## What works today

| Part | Status |
| --- | --- |
| Projects, saved versions, archive, recovery after a crash | Built |
| First start, PC check, English and Khmer screens, light and dark | Built |
| Features, timeline, activity and search | Built |
| Import a folder or ZIP, save a project as one ZIP | Built |
| Free local AI, plan, locked checks, build and repair | Built |
| Codex as an optional reviewer, using your ChatGPT plan | Built |
| Choosing Claude, Codex or Magnitude to do the work, with Claude leading the others | Built. Made one small app with the real Claude and Codex |
| Private backup to GitHub | Works with the owner's account |
| Bringing everything back on a new PC | Built. Still to be tried on a real second PC |
| Seeing existing GitHub apps and bringing them in | Works with the owner's account |
| Testing and building existing GitHub apps made with .NET | Works with a real app |
| Testing, building and changing existing GitHub apps made with Electron | Works with a real app |
| Merging a sent change from DevHub | Works with a real app |
| Changing existing GitHub apps, with a pull request for each change | Works with a real app |
| Automatic backup, installer | Not started |

More detail: [feature registry](docs/FEATURE_REGISTRY.md), [changelog](CHANGELOG.md), [test report](docs/TEST_REPORT.md).

You describe an app, DevHub shows a plan, and after you agree the AI on your own PC writes the app. DevHub builds it, checks it and keeps every version.

To see how it works without any AI, click **Add the sample project** on the Home page.

To build your own apps you need Microsoft's SDK and one of the three AIs:

- [Magnitude](https://magnitude.dev) with a model installed, open while DevHub works. Free.
- [Claude Code](https://code.claude.com/docs/en/setup), signed in with a paid Claude plan. In PowerShell: `claude auth login`.
- Codex, which comes with the ChatGPT app, signed in with a ChatGPT plan.
- Microsoft's [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). DevHub tells you if it is missing.

## Get the app

1. Open the [latest test runs](https://github.com/digitalrandom2/DevHub/actions/workflows/test.yml) and choose the newest one with a green tick.
2. Under **Artifacts**, download **DevHub-windows** and unzip it.
3. Open `DevHub.exe`. Windows may warn you, because the app is not signed.

Your projects are saved in the `DevHub Projects` folder in your user folder. **Back up or move to a new PC** copies them to a private repository named `DevHub-Backup` in your GitHub account. It needs [Git for Windows](https://git-scm.com/download/win) for the sign-in.

Or build it yourself: install the .NET 10 SDK, download this repository and double-click `Setup_And_Run_DevHub.bat`. After that, `Run_DevHub.bat` opens it.

## Limits

- DevHub needs 64-bit Windows 10 or 11.
- It can only build and change apps that it made. Imported projects of other kinds are kept, versioned and backed up.
- Finished apps are not in a sandbox. They run with your normal Windows permissions.
- There is no installer, and Windows may warn you because the app is not signed.
- Error messages and activity records are in English.

## For developers

Read [DEVELOPMENT_HANDOFF.md](DEVELOPMENT_HANDOFF.md) first. You need the .NET 10 SDK.

```
dotnet test DevHub.slnx                        # on Windows: everything
dotnet test tests/DevHub.Core.Tests            # on any system: projects, storage and versions
compile.bat                                    # makes artifacts\app\DevHub.exe
```

- `src/DevHub.Core` holds projects and versions. It has no screens.
- `src/DevHub.App` is the Windows app.
- `src/DevHub.Core/Template` is the starting point of every app that DevHub makes.
- `tools/DevHub.Trial` asks the real AI on your PC to build three small apps and one normal one, and reports the result:
  `dotnet run --project tools/DevHub.Trial -- C:\some\new-folder`

The AI only returns file contents. DevHub decides which files it may write, runs the build, and never gives it a command line.

Each project folder looks like this:

| Item | Contents |
| --- | --- |
| `app` | The working app |
| `draft` | The copy being changed, if there is one |
| `trial-data` | A copy of the data, used while trying a change |
| `repo` | The code of a GitHub app, with its own history. Only in projects that came from GitHub |
| `build` | A work copy of that code, test results and the last build. It can be deleted, because DevHub makes it again |
| `change` | A change to a GitHub app that waits for you to try it |
| `data` | What the owner typed into the app. Going back never touches it |
| `history.git` | Every saved version |
| `memory.json` | What DevHub remembers about the project, written when it is kept, backed up or exported |
| `project.json` | The project's name, ID, whether it is archived and whether it is real, used to rebuild DevHub's list if it is lost |

`bin`, `obj`, `.vs`, `.git` and `node_modules` folders are not saved in versions.
