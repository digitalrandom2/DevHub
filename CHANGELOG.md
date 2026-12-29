# Changelog

Newest first. The version is set in `Directory.Build.props`.

## 0.8.1 (in review)

- **Magnitude helps Claude only when the owner turns it on**, on the AI helpers page. It is off after this update. In the first real try, Claude gave Magnitude two of three jobs, although the owner doesn't trust it.
- **While DevHub builds, each step names the AI that does it**, such as "Codex: Building the window".
- **Check the AIs now** is at the top of the AI helpers page. Its results stay, with their time, until DevHub is closed.
- A choice of AI is also saved when it is made without the mouse, such as with a screen reader.

## 0.8.0

- **Who does the work?** The owner chooses Claude, Codex or Magnitude, next to each description and on the AI helpers page. DevHub starts with Magnitude, as before, and remembers the choice.
- **Claude can lead.** It plans, decides which AI writes the checks, the logic and the window, reviews what the others made, and takes over a job that a helper can't finish. The plan shows who does what. Codex helps only when the owner turned that on.
- **Codex can plan and build** new apps too, without Magnitude.
- **GitHub apps** can be changed by Claude or Codex.
- Claude works through Anthropic's own Claude Code program, with the owner's sign-in and plan. It gets no tools and can't open files. DevHub refuses a sign-in that bills by use.

## 0.7.0

- **What to do next.** The page of a GitHub app shows the next step at the top, with its button: get the code, build, open, try a change, send it or merge it.
- **Merge it into my app.** A sent change is merged from DevHub, which then gets the newest code. DevHub asks first, and merges only exactly what was sent, only when it still fits and GitHub's automatic tests, if there are any, have passed.
- The window's title shows the version.

## 0.6.1

- **Make this change** is next to its text box, and a finished change comes into view by itself. On the owner's screen the button was hidden below the edge.
- A large window gives the page of a GitHub app more room.

## 0.6.0

- **GitHub apps made with Electron** can be tested, built, opened and changed in your own words, like .NET apps. The app needs a `build:win` script and a lock file, and its tests must use Node's own test runner.
- **Practice data.** An Electron app opened from DevHub keeps its data in the project's folder, so the owner's real data is not touched. Its tests run with an empty home folder.
- **The live online service is left alone.** DevHub's AI can't change an app's Cloudflare service, the files that the service uses too, the scripts folder or `package.json`. DevHub never publishes a service.
- The PC check also looks for Node.js, which only Electron apps need.

## 0.5.0

- **Change a GitHub app in your own words.** Codex changes a separate copy. DevHub builds it and runs the app's tests, and sends problems back up to three times. A change may not break or remove a test.
- **Try the change, send it to GitHub, or throw it away.** Sending makes a new branch and a pull request. DevHub can't write to an existing branch.
- Codex sees at most the files it chooses, never files that usually hold passwords, and can't change scripts or GitHub's own settings. DevHub asks before anything is sent to OpenAI.
- A test result says why tests were skipped.
- The page of a GitHub app keeps the last test result and the last build next to each other.

## 0.4.0

- **Test the app** and **Build the app** for GitHub apps made with .NET, such as Windows apps. DevHub works on a copy in the project's `build` folder, so the app's own code stays as it is.
- Test results are counted from the files the tests write. Failed tests are shown by name, and saved in the timeline.
- **Open the app** opens the last build that worked. DevHub says when the code is newer than that build.
- Both can be stopped, have a time limit of 20 minutes, and can be turned off in Settings.
- Small explanations are darker. On the owner's screen the grey was hard to read.
- Screen readers now say the name of each project, version and activity line, instead of how DevHub stores it.

## 0.3.0

- **GitHub apps** page: lists the owner's repositories and shows branches, the last change, the last automatic test and the last release. It only looks, and remembers the branch the owner works on.
- **Bring a GitHub app into DevHub** with its own code and history, and get newer code later. DevHub sends nothing to GitHub, and never replaces changes that are only on the PC. The code is not part of the backup, because GitHub already has it.

## 0.2.0

Prompt 01: Foundation and runnable desktop application.

- **First start:** choose the language, colors and projects folder, and check what is really on this PC.
- **Home, Activity, AI helpers and Settings pages.** Each project has tabs for saved versions, features, timeline, and checking and saving.
- **English and Khmer screens**, light and dark colors. Messages from the core and activity records are still in English.
- **Lasting memory:** features, build steps, test results, files made and activity are stored in SQLite, with a copy before each upgrade.
- **Restricted commands:** a fixed list, checked arguments and folders, time limits, permissions, stopping and a log.
- **Import** a folder or ZIP safely, **export** a project with every version to one ZIP, and **search**.
- **Test or real label** for each project. DevHub asks before it changes a real one.
- **Sample project** that builds and is checked without any AI.
- **Windows Credential Manager** support for future sign-ins. DevHub stores no passwords today.
- `compile.bat`, `Setup_And_Run_DevHub.bat` and `Run_DevHub.bat`.
- The list of problems that Codex fixed no longer reads as if they still exist.

Opening this version upgrades DevHub's own database. Version 0.1 can't open it afterwards. A copy of the old one stays next to it as `devhub.db.before-2`.

## 0.1.0

- Projects, saved versions, going back and recovery after a crash.
- Plan, locked checks, build and repair with a free local AI (Magnitude).
- Codex as an optional reviewer.
- Archive.
- Private GitHub backup, and bringing everything back on a new PC.
