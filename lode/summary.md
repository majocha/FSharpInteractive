# Summary

F# Interactive (Modern) is a Visual Studio 2026 extension (VSIX). It replaces the built-in F#
Interactive window. The window runs in devenv (.NET Framework 4.8). Scripts run in a separate host
process on .NET 10. The window and the host talk over JSON-RPC on a named pipe.

The window has a transcript of cells, an input box that is a real VS editor, a Values panel, inline
results in F# editors, cells in scripts (`// %%`), Notebook mode, more than one session, and script
debugging.

- What the extension does, for users: [README.md](../README.md) and [docs/guide/](../docs/guide/).
- How it works and why: [docs/DESIGN.md](../docs/DESIGN.md).
- Upstream issues, done and to do: [docs/ISSUES.md](../docs/ISSUES.md).
- Where each part of the code is: [code-map.md](code-map.md).
- How to build, test, deploy and start the demo: [runbook.md](runbook.md).

The owner works on `main`. CI ([build.yml](../.github/workflows/build.yml)) tests, builds and
publishes each push of `main` to the Open VSIX Gallery. The third part of the version is the commit
count.
