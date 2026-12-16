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

Decisions of the owner about the compiler:

- The host keeps its own FSharp.Compiler.Service and its own protocol. It does not use `dotnet fsi`
  with its JSON-RPC mode: that server has six methods and no way to add more. A host that loads the
  FCS of the SDK does not work either: FCS has no stable binary API between minor versions.
- The session follows the language of the folder's SDK only with `--langversion`, and only when that
  language is older ([Logic/SdkLanguage.fs](../src/FSharp.Interactive.Vsix/Logic/SdkLanguage.fs)).
  The runtime stays the newest one.

The owner works on `main`. CI ([build.yml](../.github/workflows/build.yml)) tests, builds and
publishes each push of `main` to the Open VSIX Gallery. The third part of the version is the commit
count.
