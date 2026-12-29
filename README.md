# Digital Random | DevHub

DevHub will let someone who has never written code turn an idea, in English or Khmer, into a small tested Windows app.

- [Version 1 spec](https://claude.ai/artifact/5XvuNH5nkssYhfyWwdeXPB) (private to the owner)
- [Master prompt](docs/Digital_Random_DevHub_Master_Prompt.md), the long-term goal

## What works today

| Part | Status |
| --- | --- |
| Projects, saved versions, going back, recovery after a crash | Built |
| Claude connection, checks, build and repair | Not started |
| The six beginner steps, in English and Khmer | Not started |
| Setup, sharing and installer | Not started |

DevHub does not use AI yet. For now you change the files yourself, and DevHub keeps the versions.

## Get the app

1. Open the [latest test runs](https://github.com/digitalrandom2/DevHub/actions/workflows/test.yml) and choose the newest one with a green tick.
2. Under **Artifacts**, download **DevHub-windows** and unzip it.
3. Open `DevHub.exe`. Nothing else needs to be installed. Windows may warn you, because the app is not signed.

Your projects are saved in the `DevHub Projects` folder in your user folder. To back them up, copy that whole folder.

## For developers

You need the .NET 10 SDK.

```
dotnet test DevHub.slnx                        # on Windows: everything
dotnet test tests/DevHub.Core.Tests            # on any system: projects, storage and versions
powershell -ExecutionPolicy Bypass -File scripts/build.ps1   # makes artifacts\app\DevHub.exe
```

- `src/DevHub.Core` holds projects and versions. It has no screens.
- `src/DevHub.App` is the Windows app.

Each project folder looks like this:

| Item | Contents |
| --- | --- |
| `app` | The working app |
| `draft` | The copy being changed, if there is one |
| `data` | What the owner typed into the app. Going back never touches it |
| `history.git` | Every saved version |
| `project.json` | The project's name and ID, used to rebuild DevHub's list if it is lost |

`bin`, `obj`, `.vs` and `.git` folders are not saved in versions.
