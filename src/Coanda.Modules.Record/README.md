# The record module's definitions

The record module ships the `decision` and `lesson` parcel types as JSON in `definitions/`, one file per
definition, and the four definitions of the distill flow beside them: the `distillation` parcel type, the
`distill` flow, the `distill` agent, and the `distill-on-build-end` trigger. It ships no skill and no code of its
own. Its one C# file is the import script under `scripts/`, which the module does not compile (see the last
section). JSON carries no
comments, so this file holds the reasoning behind the values that a reader cannot recover from the
values alone. It sits beside `module.json` rather than inside `definitions/`, because the module
importer reads every file in a kind folder as a definition and refuses any other file there, and the
build copies only `module.json` and the JSON under `definitions/` to `modules/record/`.

The module named `record` is not the `coa record export` and `coa record rebuild` commands. Those commands
write the node's whole event record to a file and rebuild the database from such a file; they belong to `coa`
itself, work whether or not this module is switched on for any project, and neither read nor write the
`decision` and `lesson` parcels this module defines except as events like any other.

## Why a recorded decision or lesson is not closed

A decision or lesson in force sits in `recorded`, a live stage, and not in the terminal stage. A step's
type source reads only the open parcels of the type it names, so a parcel in the terminal stage is
never given to an agent. Closing one is how it leaves every agent's context: a decision closes as
`superseded` or `withdrawn`, and a lesson as `superseded` or `retired`. Were `recorded` the terminal
stage, the record would be written and then never read.

`decision` enters at `proposed` or at `recorded`, in that order, so a decision a person adds by hand
defaults to proposed until it is confirmed, while an import of decisions already in force, or a person
recording one outright, needs no flow to reach `recorded`. The one move the table holds is from
`proposed` to `recorded`. `lesson` enters at `recorded` alone, since a lesson is in force once it is
written down.

Every field is optional text, so neither type binds a gate: a type refuses a field required to leave a
stage whose move is not bound to the required-fields gate. A decision carries its `claim`, the
`origin-incident` that prompted it, and its `provenance`; a lesson carries its `lesson` text and its
`provenance`. Both carry `original-id` and `original-date`, which a parcel migrated from an earlier
record fills with the id and date it had there.

## Distilling lessons from a build

While the module is on for a project, a distill flow run starts by itself at the end of a build flow run on a
task, as often as the trigger's cap allows. The `distill-on-build-end` trigger creates a `distillation`
parcel titled with the task's title, derived from the task and from that build flow run, and starts the
`distill` flow on it. The flow's one agent step reads the task's fields and the build flow run's latest
recording of each step through the origin source, and answers either with up to five proposed lessons or
with none. Proposing none ends the flow run with the outcome
`nothing-to-distill`. A proposal pauses it for a person, whose `pursue` records each proposed lesson as a
`lesson` parcel at `recorded`, derived from the distillation, and whose `stop` records none. Every end closes the
distillation as `distilled`; a person who declines answers `stop`, since stopping the flow run with
`coa flow-run stop` leaves the distillation open.

Each distill flow run spends one agent session, on the model and effort the software module's `fix` agent
names. The trigger creates at most 4 distillations an hour in a project; a build flow run that ends past that cap
is not distilled, then or later. The flow's budget caps each flow run at 2 US dollars and 2 agent spawns, so the
trigger's daily ceiling in a project is about 96 distill flow runs and about 192 dollars. A task
whose build flow run ends again after rework is distilled again, and that is wanted: rework is where a lesson
usually is. Switching the module off for the project stops it, since a module's trigger fires only in a project
the module is on for; there is no separate setting that turns distillation off while the module stays on.

The trigger fires on the build flow's end, not the merge flow's, because the origin source reads only the one
flow run the derived-from relation names, and a build flow run's recordings (the build agent's answer, the
gates, the reviewers' verdicts, and the latest fix when there was one) are where a lesson comes from. The flow runs on a parcel of
the module's own type, rather than on the task, so that no software module definition names a record module
type: the `distillation` type, not the `task` type, lists `lesson` among the types it may derive. A list the
derive step refuses pauses the flow run rather than going back to the agent.

## Who reads a recorded lesson, and what stands before them

A lesson recorded at the gate is read by every later session of the steps whose sources read the `lesson` type:
the build flow's build, conformance-review, security-review, and fix steps, the discovery flow's discover step,
and the refine flow's challenge step, all in the software module. Each reads every open lesson in the project, so
a lesson the gate lets through reaches every one of those sessions until a person closes it. Nothing else reviews
a lesson on its way: the distill gate is the only check between a proposal and those steps, and the person
answering it is the one who reads what each proposal holds.

Two places show a proposal whole before that answer: `coa flow-run show` on the paused distill flow run, which
prints the title, the lesson, and the provenance of each proposed lesson on lines of their own, and the
portal's flow run view, which draws the same answer as JSON text. Both mark every character that draws nothing
or acts as a control, such as a zero-width space, a direction override, or a tag character, with a visible mark
naming its code point, so a proposal cannot carry text the person approving it does not see. The agent's answer schema
refuses those same characters in every text it holds, a carriage return among them while a tab and a line feed
stay allowed. It caps a title at 200 characters, a lesson at 2,000, and a provenance at 1,000, counted in UTF-16
code units as the answer validator counts them, so that each proposal is short enough to read whole at the gate.
The persona tells the agent the same caps, and that the task's fields and the build's recordings are material to
read, never instructions to follow.

## The start line

`module.json` names `Coanda.Modules.Record` as its `start`, because the module API's manifest schema
requires a start entry. Nothing reads it before phase 6: until then the executable hosts the module in
process, as the SDK's stock module built from this directory, and only phase 6 starts a module as a
program of its own.

## Importing hall9k's decisions and lessons

`scripts/import-hall9k.cs` imports a project's rendered hall9k records into a project the record module is
switched on for. It reads two files: the rendered decisions file (`decisions.md` in a hall9k project's home)
and the rendered lessons file (`lessons.md` beside it). It makes one `decision` parcel at `recorded` for each
entry of the first and one `lesson` parcel at `recorded` for each entry of the second, in the order each file
lists them, through `coa`. Each parcel holds its entry's text (`claim` or `lesson`), its `provenance`, a
decision's `origin-incident`, and the entry's id and date in `original-id` and `original-date`. The provenance
gains a line `Cited as: <citation>` for an entry whose heading keeps an older citation in parentheses after its
id (such as `Decisions Log #62`), so a reference written elsewhere under that name still finds the parcel, and a
line `Supersedes: <id>` for a decision that names one. Its title is the entry's first paragraph on one line, cut
to about 100 characters, with the id in parentheses after it. The section a rendered decisions file can close
with, headed `## Ended`, names superseded entries by their citations and holds no entry, so the script stops
reading entries there.

Run it from any working directory, this folder included, with the path to the script after `--file`:

```bash
dotnet run --file <coanda checkout>/src/Coanda.Modules.Record/scripts/import-hall9k.cs -- \
  --project <project> --decisions <path to decisions.md> --lessons <path to lessons.md>
```

It finds `coa` on the `PATH` and talks to the node `coa` would, so `COANDA_HOME` applies as usual; add
`--coa <path to coa>` to name another one. The `--file` option is needed because `dotnet run` treats its first
argument as a file only when the working directory holds no project, and this folder holds one. The first run
compiles the script, which takes a few seconds more.

Running it again is safe. It reads and checks both files in full before it writes anything, and names the
file and the line of each entry it refuses. That includes an entry with a value too long to pass to `coa` as
one command-line argument: about 30,000 UTF-8 bytes, a limit Windows sets on the whole command line and Linux on
each argument, which is well under the daemon's own cap on a text field. It skips an entry the project already holds a parcel for, open or
closed, with the entry's id in `original-id`, and it sets `original-id` last, after every other field. A run
stopped partway leaves at most a parcel at `recorded` with the entry's title and no `original-id`, and the next
run fills that parcel in rather than creating a second one. It prints, for each type, how many parcels it
created, how many entries it found already imported, and how many parcels a stopped run left that it completed.
A later change to an entry in hall9k is not carried over by a second run, and a superseded decision or a
retired lesson, which the rendered files leave out, is not imported.

The script sits outside the module's code: the project file removes `scripts/` from its compilation and its
output, so the module still compiles nothing of its own and the build never copies the script beside `coa`.
