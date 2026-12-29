# Test report

Version 0.2.0. Automatic tests run on GitHub's Windows computers for every pull request: [all runs](https://github.com/digitalrandom2/DevHub/actions/workflows/test.yml).

| Commit | Where | Result |
| --- | --- | --- |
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

## Not covered

- The GitHub apps page and bringing an app in (0.3.0) were tested with made-up repositories, not with the owner's account.
- The free AI and Codex answer from a script in these tests. They were tried for real with version 0.1 on the owner's PC, not with 0.2.
- Khmer wording was not checked by a person who reads Khmer.
- The pictures were checked by the tests, not looked at by a person.
- Windows 10, screen readers and high contrast colors were not tried.
- The upgrade was tested on a small copy of a 0.1 database, not on the owner's own.
