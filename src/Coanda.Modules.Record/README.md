# The record module's definitions

The record module ships the `decision` and `lesson` parcel types as JSON in `definitions/`, one file
per type, and nothing else: no flow, agent, trigger, or skill, and no code of its own. JSON carries no
comments, so this file holds the reasoning behind the values that a reader cannot recover from the
values alone. It sits beside `module.json` rather than inside `definitions/`, because the module
importer reads every file in a kind folder as a definition and refuses any other file there, and the
build copies only `module.json` and the JSON under `definitions/` to `modules/record/`.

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

## The start line

`module.json` names `Coanda.Modules.Record` as its `start`, because the module API's manifest schema
requires a start entry. Nothing reads it before phase 6: until then the executable hosts the module in
process, as the SDK's stock module built from this directory, and only phase 6 starts a module as a
program of its own.
