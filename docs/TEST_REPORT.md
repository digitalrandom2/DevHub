# Test report

Version 0.2.0. Automatic tests run on GitHub's Windows computers for every pull request: [all runs](https://github.com/digitalrandom2/DevHub/actions/workflows/test.yml).

| Commit | Where | Result |
| --- | --- | --- |
| `568b8ee` | Windows, GitHub Actions | 110 core tests and 3 window tests passed. `compile.bat` made `DevHub.exe`, which opened |

The result for the newest commit is on its pull request.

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

- The free AI and Codex answer from a script in these tests. They were tried for real with version 0.1 on the owner's PC, not with 0.2.
- Khmer wording was not checked by a person who reads Khmer.
- Windows 10, screen readers and high contrast colors were not tried.
- The upgrade was tested on a small copy of a 0.1 database, not on the owner's own.
