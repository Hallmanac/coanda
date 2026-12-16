# Overview for agents

Read this page in full before installing or operating Coanda on someone's behalf.

## What Coanda is

A local-first work system. One binary, `coa`, is both the command line and the daemon. The daemon
is the only writer to the record, which is one SQLite file per machine (a node) under the user's
home directory. Every command you run goes through the daemon; `coa` starts it when it is not
running.

## Vocabulary

[naming.md](design/naming.md) is where the vocabulary is settled; this section names the words an
operator meets most, as naming.md defines them.

- parcel: the unit of work a flow run acts on. A parcel has exactly one type and stands at one
  stage of that type's lifecycle.
- type: the definition of a kind of parcel: its lifecycle, its fields, and its bindings.
- lifecycle: the stages a parcel of a type moves through and the moves allowed between them, with
  one or more entry stages, a paused stage, and one terminal stage called closed, reached with a
  resolution.
- stage: one position in a type's lifecycle, such as refine, build, or review.
- flow: the stored definition of steps, the transitions between them, and the caps on them, which
  a flow run follows.
- flow run: one execution of a flow on a parcel, always the two words.
- agent: a configured AI worker: a persona, the vendor, model, and effort it runs on, its tools,
  and the answer schema it answers in.
- agent step: a step in which the daemon spawns an agent and records the answer it returns.
- system step: a step the daemon performs itself with no agent (worktree, gates, open PR, merge,
  timer, wait).
- trigger: what starts a flow run of a flow: an event kind plus equality filters.
- paused: set aside, with a reason and who paused it. A flow run pauses when it waits for a person
  or an external event, or when one of its caps (visits, spawns, depth) or its budget is reached,
  and a paused flow run is resumed or stopped. A person pauses a parcel by moving it to its type's
  paused stage, which records who moved it but, as yet, no reason.

Two types ship installed: idea (open, discovery, paused, closed) and task (refine, build, review,
paused, closed).

## Installing

Phase 0: build from source with the .NET 11 SDK (`dotnet build`), then run
`src/Coanda.Cli/bin/Debug/net11.0/coa`. Release binaries follow in phase 6.

## Operating

- `coa daemon start` / `coa daemon stop` / `coa daemon status`

  `coa` sends nothing to a running daemon from a different build. Every other command refuses,
  naming both versions; run `coa daemon stop` and then the command again. `coa daemon status` and
  `coa daemon stop` work against a daemon of any version, and `coa daemon start` refuses to start
  beside one from another build.

- `coa project add <name> [--repo <url>]... [--setting <module>/<name>=<value>]...`,
  `coa project show <name>`,
  `coa project list`, `coa project set-profile <name> <profile>`

  `coa project add` registers a project with a repo for each `--repo`, switched on for the node's
  default modules, and records each `--setting` as that module's setting, by the name the module
  declares, such as `--setting "software/build=make build"`. The value is read as JSON when it is JSON and as text
  otherwise. A repo whose `primary-branch` setting names no branch is worked on the branch its remote
  reports as its default. Every later change to a module's settings, the required checks included,
  goes through `coa project module`. Given no `--repo`, it registers the project with no repos and
  switches on the same default modules. A project with no repos has no repo to carry its ledger, so
  its record stays on the node and its parcels cannot be claimed. Two remotes that name the same repo,
  a remote carrying credentials, and an http or https remote with an `@` anywhere after its scheme, even
  one carrying no credentials, are refused, and nothing is registered. Every repo's remote
  receives the project's whole ledger, so register repos together only when everyone who can read one
  of them may read all of it.
- `coa project module on <project> <module>`, `coa project module off <project> <module>`,
  `coa project module set <project> <module> <name> <value>`,
  `coa project module select-profile <project> <module> <profile>`,
  `coa project module show <project> <module>`
- `coa parcel add`, `coa parcel list`, `coa parcel show <id>`, `coa parcel move <id> <stage>`,
  `coa parcel close <id>`, `coa parcel claim <id>`, `coa parcel relate <id> --blocked-by <other>`,
  `coa parcel migrate <id>`

  `coa parcel relate` records that another parcel of the project blocks a parcel, so a flow bound to a
  stage the parcel enters later waits until the blocker closes with a resolution its type lists as
  releasing, or with any resolution when its type lists none; a task releases only when it is closed as
  completed. A blocker closed any other way holds the parcel, which `coa attention list` then shows.
  It is refused when the other parcel is
  the parcel itself or one the project does not hold, when the parcel is closed, and when the same
  relation is already recorded. `coa parcel show` prints the parcel's relations and its origin, the
  recorded text of what created it when a person's add did not.

  `coa parcel migrate` moves an open parcel onto the version of its type the project holds now, since a
  parcel otherwise keeps the version it was created under for its moves, gates, fields, and derives. It
  prints the type with the version the parcel left and the version it keeps, in the `type@hash` form
  `coa parcel show` prints. It is refused, recording nothing, when the project resolves no version of the
  type, when the parcel's stage is not a stage of the version held now or is its terminal stage, when the
  parcel is closed, when a flow run is live on it (stop the flow run first), and when a field the parcel
  holds a value in is declared by the version held now with another kind. A parcel already at that version
  is left as it is.

  `coa parcel list --json` writes the parcels to standard output as one JSON array and nothing else,
  for a script to parse instead of the table. Each element is the loopback API's parcel view, the one
  `GET /parcels` answers with, so it carries the full id and every field the parcel's type declares with
  its value. The array holds the open parcels, or every parcel with `--all`, and is `[]` when there is
  none; a refused listing exits non-zero, writing its refusal to standard error and nothing to standard
  output, so a script checks the exit code before it parses.
- `coa node show`, `coa node vouch <node-id> <public-key> --project <project>`,
  `coa join <remote> --root <fingerprint>`

  `coa node show` prints this node's id, its public key, and the key's fingerprint. The owner vouches
  for another node's id and exact key in a project with `coa node vouch`, and that node joins the
  project with `coa join`, given the project's remote exactly as its registration records it and the
  owner's fingerprint, carried by a person. [Joining a second node](joining-a-second-node.md) gives
  the steps.
- `coa flow list`, `coa flow start <flow> --parcel <id>`
- `coa flow-run list --parcel <id>`, `coa flow-run show <id>`, `coa flow-run pause <id> --reason <why>`,
  `coa flow-run stop <id> --reason <why>`, `coa flow-run resume <id> [--note <text>] [--answer <text>]`

  `coa flow-run show` prints one line under a step for each entry of each list its answer holds, with the
  entry's top-level values as `name=value`. Every value the entry holds below that, such as the field values
  of a parcel a gate would derive from it, follows on a line of its own as `path=value`
  (`fields.lesson.text=...`), so a person reads the whole entry before answering the gate that acts on it.

  For an agent step whose answer recorded the hashes of the prompt and transcript its session kept,
  `coa flow-run show` prints `    prompt <hash>` and `    transcript <hash>` after the step's line and
  any list entries under it, and the loopback API's flow run view carries them on the step as
  `promptHash` and `transcriptHash`, each in its `sha256:` form. A step with none (a system step, an
  agent step that has not answered, or an answer recorded before hashes were kept) prints no hash line
  and carries null for both.
- `coa attention list [--project <name>]`

  `coa attention list` prints every paused flow run this node started, in every project the node holds,
  oldest pause first: its project, its id, its parcel and the parcel's title, its flow, the step it
  paused on, the pause's reason and lever, and when the pause was recorded. It also prints every parcel
  held on this node because a parcel blocking it closed without releasing it, with `(held)` in place of
  a flow run id: the flow its stage binds, which blocker holds it and why, and the lever, which is to
  start that flow by hand or to close the parcel. The lever gives the `coa flow start` command only when
  the flow name and the project name are both plain names (letters, digits, hyphens, and underscores);
  otherwise it says that no command is given because one of them is not plain. `--project <name>` narrows
  it to that one project, which must be registered on the node. With no `--project` it lists every
  project; it does not narrow to `COANDA_PROJECT` or to the current directory's name as other commands
  do. A paused flow run another node started is that node's to resume, so it is not listed here.

  After those, under a heading line of its own, it prints every follow held in a parcel's follow queue
  after a failed start: a follow whose start, straight from a flow run's end or from the queue, failed
  for a reason other than a refusal, and which keeps its place in the queue with every follow behind it.
  Each gives its project, the parcel's id and title, the follow's flow, the id of the flow run whose end
  it follows, the message and time of its latest failed start, and a sentence saying it is tried again at
  the parcel's next release or the daemon's next start. It is listed until it starts or leaves the queue.
  When nothing is paused or held but a follow is, a sentence saying so stands in place of the first
  table; when nothing at all needs a person, one sentence says that alone. The loopback API answers the
  held follows at `GET /attention/held`, each entry naming its kind (`follow`), apart from
  `GET /attention`, and the deliver-to-window step never sends one to a window.
- `coa window attach [--project <name>]`, `coa window show [--project <name>]`

  `coa window attach`, run from inside the Claude Code session a person keeps open for a project, makes
  that session the project's window, replacing any window attached before and saying when the replaced
  one was attached. Run anywhere else it is refused and attaches nothing. The core's `deliver-to-window`
  step, which any flow may name with no arguments, then sends the project's paused flow runs the window
  has not been sent into that session in one message. `coa window show` prints whether a window is
  attached and since when, its last delivery, and its last failed delivery with the reason.

A parcel with a live flow run, whether that flow run is running or paused, is closed by nobody and moved
only by that flow run's own steps. `coa parcel move` and `coa parcel close` refuse it, naming the flow run
that holds it; the flow run has to end or be stopped first. `coa flow-run stop <id> --reason <why>` stops
it and frees the parcel, and `coa flow-run resume <id>` sets a paused one going again instead. A
resume's `--answer` is one line of at most 200 characters, recorded trimmed on the visit the resume
lands on and shown as that step's `resumeAnswer` in the loopback API's flow run view. Only a
`wait-for-human` step takes one: the step records it as the `answer` field of its result, and the flow
routes on it. An answer is refused at any other step, on a visit that has already recorded (the resume
performs that step again as a new visit), and when the transition the step would take on it is not a
transition on `answer` that can fire at that visit, whether because no transition on `answer` matches it,
another transition matches first, or a visit cap or the flow's spawn cap holds it. Resumed without an
answer, a `wait-for-human` step whose transitions route on one records nothing and pauses again on the
same visit, naming the answers it takes, even when a transition on another field such as `verdict` would
fire without one; when it takes none at that visit, `coa flow-run stop` is the way out. A
flow that declares `closes` is the one way a flow run closes its parcel: when a flow run of it ends, the
flow run's end, the release of the parcel, and its close with that resolution are recorded together.
The shipped merge flow declares `closes` as completed, and so does any flow a project
publishes with `closes` set, a flow that replaces the shipped merge included. When several
flows follow the same end, they start one at a time in name order, except that the ones that
declare `closes` start after every one that does not, so a closing follower never shuts the parcel
on a follower still waiting to start. A closing follower also waits behind every follow already
waiting on the parcel, whichever end that follow came from, while a follower that does not close is
not held back by follows of an earlier end.
`coa flow-run pause <id> --reason <why>` pauses a running flow run without freeing the parcel, and a resume
then performs the step it was paused at again. At a group whose members have all answered and which has not
joined, the resume joins those answers instead, and enters the group again only if the join refuses.

The record lives at `~/.coanda/coanda.db`. Do not edit it by hand. `coa record export` writes a full
export of it, in current shapes, to an owner-only file under the node home, and
`coa record rebuild <export>` rebuilds the record from one, moving the old database aside; both refuse
while a daemon runs. [Rebuilding the record](rebuilding-the-record.md) gives the steps. The node's executor and
credential profiles live in `~/.coanda/node.json`, described in
[node configuration](node-configuration.md).

A flow run's agent steps need Claude Code. With no `node.json`, the daemon runs each agent step as a real
session of the `claude` executable on the PATH, under whatever login that executable already has,
and that session's spend is billed to that login. Install Claude Code and sign in to it before a
flow run reaches its first agent step; without it, the agent step pauses saying why. To exercise flow runs
with no sessions and no spend, write a `node.json` naming the `scripted` executor, under which
every agent step pauses. Whatever the executor, a running daemon writes each project's events as
signed lines on `refs/coanda/nodes/<node-id>` in the project's clones and pushes that ref to each
repo's remote, at start and every 15 seconds after; `"ledgerExport": false` in `node.json` turns
this off, so nothing reaches the remote but the branches a build flow run pushes. On the same
schedule it fetches every other node's ledger ref from each remote and imports their lines;
`"ledgerImport": false` turns that off, so the daemon does not contact the remote for it at all.

A build flow run's worktree and gates steps start real processes. The daemon needs git 2.31 or later
and the project's build and test tools on its PATH, and it has to reach the project's remote with
no prompt: every git command runs with `GIT_TERMINAL_PROMPT=0` and `GIT_SSH_COMMAND=ssh -o
BatchMode=yes`, so an ssh key needs no passphrase or has to be loaded in an agent, and a key named
only in `core.sshCommand` is not used. Those git commands take an operator's git settings, such as a
proxy, from git configuration files; settings given through `GIT_CONFIG_COUNT` in the daemon's own
environment do not reach them. The gates step ends a build or test command still running
after an hour and fails, as it does for a nonzero exit. The open-pr step needs the project's remote
to be a github.com repository in one of the forms getting started lists, and the GitHub CLI on the
daemon's PATH and signed in. These steps are not simulated: a build flow run pushes a real
`coanda/<short id>` branch and opens a real pull request on the project's remote.
[Getting started](getting-started.md) has the details.

A build from before the stage and step names used other words for flows, flow runs, pauses, stages,
and steps, and other commands for them; `docs/design/naming.md` maps the old commands to the ones
above. A record written by any build from before the stage and step names does not carry over, and
the daemon refuses to start on it, naming the file. Move the old node home aside (for example
`mv ~/.coanda ~/.coanda.pre-stage`) and start again; a fresh home is created on the first start.
