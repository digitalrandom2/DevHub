# Test report

Version 0.8.1. Automatic tests run on GitHub's Windows computers for every pull request: [all runs](https://github.com/digitalrandom2/DevHub/actions/workflows/test.yml).

| Commit | Where | Result |
| --- | --- | --- |
| 0.8.1, before the pull request | Linux, by the developer | 156 core tests passed. The window can't run there |
| `c53d460` (0.8.0) | Windows, GitHub Actions | 156 core tests and 3 window tests passed, and `DevHub.exe` was built |
| `398ee3f` (0.6.1) | Windows, GitHub Actions | 132 core tests and 3 window tests passed, and `DevHub.exe` opened |
| `ee12843` (0.6.0) | Windows, GitHub Actions | 132 core tests and 3 window tests passed, and `DevHub.exe` opened |
| `e467dcb` (0.5.0) | Windows, GitHub Actions | 126 core tests and 3 window tests passed, and `DevHub.exe` opened |
| `a3c2c06` (0.4.0) | Windows, GitHub Actions | 121 core tests and 3 window tests passed, and `DevHub.exe` opened |
| `add686a` (0.3.0, main) | Windows, GitHub Actions | 116 core tests and 3 window tests passed, and `DevHub.exe` opened |
| `c63e3e5` (0.3.0, looking at GitHub apps) | Windows, GitHub Actions | 112 core tests and 3 window tests passed, and `DevHub.exe` opened |
| `e0e2f94` | Windows, GitHub Actions | 110 core tests and 3 window tests passed. `compile.bat` made `DevHub.exe`, which opened |

The result for the newest commit is on its pull request.

The window tests visit the pages in English with light colors, and in Khmer with dark colors at the smallest window size. On each picture they check that no label is cut off or outside the window, and that every text stands out from its background (contrast of at least 4.5).

## Prompt 01 acceptance

| Asked for | How it was checked | Result |
| --- | --- | --- |
| Run the app | `compile.bat` builds `DevHub.exe` and opens it with empty settings | Passed |
| Create or import a sample | A test clicks **Add the sample project** in the real window. DevHub builds it, runs its 4 checks and opens it | Passed |
| Close and reopen without losing data | A test closes the window and opens it again on the same files: projects, language, colors and folder are kept. Another reads features, steps and results after a restart | Passed |
| Safe paths | ZIP names that point outside, reserved names, links, oversized files and folders outside the project are refused | Passed |
| Back up and restore | A project is saved as a ZIP and brought back with its versions, data and memory. The GitHub backup is tested with a folder in place of GitHub | Passed. **Not yet done with the owner's real GitHub account** |
| Run a permitted command | The real .NET SDK is found and builds an app | Passed |
| Cancel a long command | A check that waits 5 minutes is stopped within seconds, and the log says so | Passed |
| Logs | The tests read the log of finished, refused and stopped commands. Passwords are removed | Passed |

## Tried by the owner

On 2026-12-29, on the owner's Windows 11 PC: a backup of two projects to a real private repository, the first start of 0.3.0 with the settings and projects of 0.1, and bringing in one real GitHub app. The same app was tested, built and opened with 0.4.0. A real Electron app was brought in, tested (67 passed), built and opened with practice data with 0.6.0. The real Codex then changed one line of it, its tests passed, and DevHub sent the pull request. With 0.7.0 the owner merged that change with the button in DevHub.

With 0.8.0 on the same PC and day, an AI tester chose Claude as the leader and made a small notes app through DevHub's window. It was finished on the first try in about 4 minutes, and its 6 checks passed. Claude planned (10 seconds), Magnitude wrote the checks (2 min 7 sec) and the logic (46 seconds), Codex made the window (27 seconds), and Claude reviewed it and fixed one problem (46 seconds). Nobody has used the finished app by hand yet.

## Not covered

- The real Claude has led one small app only, and 0.8.1 has not run on the owner's PC yet. The tests use a script in its place.
- Codex has not planned or built a whole app from DevHub yet.
- The free AI and Codex answer from a script in these tests. They were tried for real with version 0.1 on the owner's PC, not with 0.2.
- Khmer wording was not checked by a person who reads Khmer.
- The pictures were checked by the tests, not looked at by a person.
- Windows 10, screen readers and high contrast colors were not tried.
- Bringing a backup back on another PC was tried with a folder in place of GitHub only.
