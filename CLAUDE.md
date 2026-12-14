# F# Interactive (Modern)

A Visual Studio 2026 extension: a new F# Interactive window, with an out-of-process host on .NET 10.

## The lode: project knowledge for agents

`lode/` holds what an agent must know to work on this repository: the routines of the owner, the
code map, the practices and the lessons. It is the memory of the agent between sessions.
Keep it correct. Each session starts with no memory, except this file and the lode.

### At the start of a session

1. Read `lode/lode-map.md` and `lode/summary.md`.
2. Before you search the code, find the related lode files in the map and read them.
3. Do not report that you read the lode. Start the task.

### When the owner names a routine

The owner uses short names for routines, for example "start the demo", "deploy" or "as usual".
Find the routine in `lode/runbook.md` and do it. If the runbook does not have it, ask the owner
one time. Then add it to the runbook.

### Keep the lode correct

- Update the lode in the same change as the code, before you report that the task is done.
  Commit the lode files with the code.
- Write the current state, not the history. "The client retries 3 times" is correct. "We added
  retries" is not correct. Git keeps the history.
- If the lode and the code do not agree, the code is correct. Correct the lode, and tell the owner
  what you changed.
- When a bug had a cause that was not easy to find, write the rule that prevents it in the lode
  file of its area. Write the rule and the reason, not the story of the search.
- Record decisions of the owner and the reasons for them. Do not record what a fresh look at the
  code shows quickly.

### What goes where

- `docs/` is the human documentation, published on the web site. `docs/DESIGN.md` tells how the
  extension works. Do not copy it into the lode. Link to it.
- `lode/` is for agents: routines, a map, practices, terms, lessons and plans.
- `lode/plans/` holds a plan that continues for more than one session. Delete the plan when its
  work is done, and move the permanent knowledge into the other lode files.
- `lode/tmp/` holds handovers and notes for one session. Git ignores it. When the owner asks for a
  handover, write `lode/tmp/handover-<topic>.md`: the task, its state, the decisions, the
  approaches that failed, and the next steps.

### Format of a lode file

- One topic in each file. Name the file in kebab-case.
- Keep a file shorter than 250 lines. Divide a longer file into focused files.
- A folder of the lode agrees with an area of the code, for example `window/` for
  `src/FSharp.Interactive.Vsix/Ui`. When a folder has more than three files, add a `summary.md`.
- Use relative links to other lode files and to the code.
- Use a Mermaid diagram only where it makes a flow or a structure easier to understand.
- Write in Simplified Technical English, as all the documentation of this repository.
- After you add, move or remove a file, update `lode/lode-map.md`.

### At the end of a task

Ask yourself: "What did I learn in this session that the next session needs?" Put it in the lode.
If the answer is "nothing", change nothing.
