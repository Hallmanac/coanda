# The evals module's definitions

The evals module ships the `evaluation` parcel type, the confined `judge` agent, the `judge` flow, and the
`judge-on-end` trigger as JSON in `definitions/`, one file per definition. It ships no skill and no code of its
own. JSON carries no comments, so this file holds the reasoning behind the values that a reader cannot recover
from the values alone. It sits beside `module.json` rather than inside `definitions/`, because the module importer
reads every file in a kind folder as a definition and refuses any other file there, and the build copies only
`module.json` and the JSON under `definitions/` to `modules/evals/`.

## Judging a build when it ends

While the module is on for a project, the `judge-on-end` trigger follows the end of a flow run of any flow named
`build`, whichever scope publishes that flow: the software module's build flow, or a flow of that name a project
publishes itself. It creates an `evaluation` parcel titled as the ended flow run's parcel, derived from that parcel
and that flow run, holding the flow run's id in its `flow-run` field and the fixed value `build` in its `step`
field, and starts the `judge` flow on it. The judge then reads the kept prompt and transcript of the flow run's
`build` step and writes a score and a rationale. The trigger filters on the flow's name alone, not on the parcel's
type or the flow run's outcome; only an end fires it, since a stopped flow run records no end. A build flow run a
person ends by hand before its `build` step ran is judged too, and the judge answers `unscorable` for it.

## What the cap bounds, and what it does not

The trigger carries an hourly cap of 1: it creates at most one evaluation an hour in a project. The ceiling that
follows is about 24 judged build ends a day in a project, each bounded by the judge flow's budget of
5 US dollars and 2 spawns, so about 120 dollars a day. That is a ceiling, not an expected cost. It is a stated
limit that holds until the engine has a daily bound, which is planned for phase 6.

The cap does not bound everything a judge can cost:

- A project that publishes a trigger of the same name with a higher cap raises the ceiling in proportion; a cap
  of 3 makes it about 72 judged build ends and about 360 dollars a day.
- A judge flow run a person starts by hand is neither counted nor capped.
- Two nodes that both record build ends in the same project can together pass the cap until each has imported
  the other's parcels, since each counts the evaluations its own record holds.

A build end over the cap is never judged later, then or after the hour passes. The scores are therefore a sample of
builds and not every build, and the sample favours the first build to end once an hour has passed since the trigger
last created an evaluation in the project. A person can have a missed build judged by creating the evaluation
parcel, setting its `flow-run` and `step` fields, and starting the judge flow on it by hand.

## Pointing the trigger elsewhere

A project changes what the trigger does by publishing, in its own scope, a trigger of the same name. Names are
compared without regard to case, and the nearest scope wins, so the project's trigger replaces the shipped one for
that project alone. Such a trigger can follow another flow by filtering on that flow's name and give the
evaluation's `step` field one of that flow's agent steps; it can change the hourly cap; or it can stop the trigger
firing while the evals module stays on, for example by filtering on a flow name no flow in the project carries.
The hourly count is kept by the trigger's name across scopes, so a project's trigger of the same name shares the
shipped trigger's count, and the cap read against it is the project trigger's own.

An automatic judge of a sample of builds is a cost the owner opts into by switching the evals module on for a
project. Each automatic judge writes a rationale that is kept for good on the project's ledger and on any remote
that carries it, which may be public, and no person chooses which build's transcript is judged: the trigger takes
the first build to end once an hour has passed since the trigger last created an evaluation in the project. The
module stays off for a new project unless the node's configuration names it, and switching it off stops the
trigger, since a module's trigger fires only in a project the module is on for.

## Why the trigger names another module's flow

The module's own definitions name no type, flow, or agent of another module, and the trigger names none either in
the sense the importer checks. Its `flow` filter value and its fixed `step` value are names matched as text when a
flow run ends, which the importer does not resolve, so with no flow named `build` in a project the trigger never
fires. The record module's `distill-on-build-end` trigger already follows the `build` flow the same way. The
trigger names no step of the judge flow.
