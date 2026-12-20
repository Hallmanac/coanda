# Coanda: the system we would build today

Written 2026-11-03 11:21 EST by the start-over exploration session, from the rulings Brian gave at
the terminal on 2026-11-02 and 2026-11-03, and amended from the rulings of 2026-11-04: the concepts
walk, which settled the vocabulary and made Coanda a core plus modules, and the module design and
its challenge, which gave section 14 its present text and amended the sections that agree with it.
The journal beside this file records each ruling with its time; this document is the consolidated
design. The previous version is kept as `design.md.*.prev`.
Working name: Coanda (from the Coanda effect). Path command: `coa`.

## 1. The answer in one paragraph

Coanda is a local-first work system whose product is flows: agentic loops a user composes from
agent steps and system steps, each followed by flow runs that triggers start and a daemon runs,
acting on units of work called parcels that move through user-definable lifecycles. It is a core
plus modules, software engineering the first module (decision 005764b0). That module brings a
software engineering lifecycle (ideas through discovery, tasks through refine, build, review,
closed) that a new project gets with nothing configured (decision 2d171fa7). It replaces hall9k at
parity and then goes past it, because hall9k's engines become data, its store becomes one SQLite
file per node, its transport becomes one signed event stream per node, and its vocabulary is
parcel, type, lifecycle, stage, flow, flow run, agent, agent step, interactive step, human step,
system step, trigger, paused, and module (decision 078429dc); naming.md is where the full
vocabulary is settled.

## 2. What it is, and what it refuses

It is a work system. hall9k's scope line "not a task manager" is overturned: Coanda holds the
record of work and is the source of truth; Jira, Linear, and GitHub issues are optional
integrations, each packaged by a module (section 14.4), fed from it and feeding into it.

It refuses to be a programming language. Definitions route; they do not compute (decision
fa75e412). Users customize types, flows, agents, and triggers as validated data the daemon loads,
never code the daemon runs, and a domain extends Coanda as a module (decision 005764b0). A need
beyond routing is an agent step or a system step, in the core or in a module, never an expression
in a definition (decision fa75e412): an agent step where it needs reasoning, a system step where it
needs a deterministic effect.

It refuses to make a new user configure anything. The shipped lifecycle is the product, not a
template; customization is a deliberate separate act, absent from the board, the default CLI
output, and the first run. The measure is cold install to first merged pull request, and it must
not grow as the system gains features.

It refuses to depend on git. Git is the default carrier for the ledger, which is a seam (section
6), and the core knows a repo only as a named git remote that carries the ledger; branches,
worktrees, pull requests, and the code host are the software engineering module's (decision
269e586e).

## 3. What is kept from hall9k

Everything hall9k learned carries over; what changes is where it lives and how it is expressed.
Kept as kernel behaviour: hash arbitration for claims, adopt-on-restart, pause with a lever,
two-tier identity, vouches, revocation, and succession by ranked keys. hall9k's generation fence is
not built. Replication has two scopes: a project's tenant replicates to the project, and the node's
tenant never leaves the node. Once the private scope of section 6 is built (designed and not built; the
private scope row of `prototype-plan.md` section 3), a private parcel's events replicate to the
person's own nodes alone. Owner-scope and module-scope definitions are held in the node tenant
only, and fleet replication of owner scope to the owner's other nodes is not built (sections 6 and 9).
Kept in the software engineering module rather than the kernel (section 14.10): worktree per build,
two-lens fresh-context review as the build flow's adversarial and conformance reviewer agents (beside
which the build flow's review group now also runs a security reviewer), and the gated merge with the head-commit guard, which runs after a person's go. Decisions and lessons
are kept too, but not as kernel behaviour: each is a parcel of its own type, the decision type and
the lesson type, which the bundled record module ships, and recording, superseding, and distilling
them are flows (decision 833d8902).
Kept as doctrine: prescriptive lifecycle and permissive judgment, now raised one level (section 8);
tools before tokens; hall9k is the source of truth and the tracker is its outflow; a rule carries
the incident that created it; an unobserved fact is recorded as unknown.

The decision ids cited in the previous design (eb2f7217, 36cb3ef9, d68e9eb8, fdf7a66f, 9ecfb6af,
961e9c78, 0d8fcc8a, 69c20c43, 91805bf3, 2ab40608, 3fd0a6a3, 4d0ef231, 3a30c363, 1d50bf2d,
beffe35f, f92f5a4a, 9293734f, 907b8a9a, e83d0a62, 3fc83b67, c98ba66d, 26ce8569, 2b82bcef, 139c0ddc,
6a31ee1d, d43ecbd2, f109e6cd) are the seed of Coanda's own decision record; a person may import them,
with their original ids and dates, with the script phase 5's record module ships, and the import is
optional.

## 4. The parts

1. The store: one SQLite database per node, Marten's API through Fisher, the daemon as sole writer.
2. The kernel: the meta-model for parcels, relations, claims, budget, identity, and the
   core system steps. Placement on a node is not built.
3. Definitions: parcel types, flows, agents, and triggers, as aggregates in the store, with scopes
   and forks (decision fa75e412).
4. The interpreter: a pure function from a flow, the current position, and the last
   answer to the next move.
5. The executor seam: one interface to vendor agent runtimes, with a Claude Code adapter and a
   scripted test adapter.
6. The transport: signed per-node JSONL segments on a ledger home that is a seam.
7. The surfaces: window, CLI, rendered files, portal, MCP, all renderings of one registry.
8. Modules: out-of-process programs the daemon supervises, the software engineering module first
   (decision 005764b0).

## 5. The store

One SQLite file per node in the node home. Marten's API through Fisher (JasperFx, MIT, Marten on
SQLite; v1.27.0 as of 2026-11-02, releases several times a week, formally supported). Events are
the truth; projections produce every view, including the tables a portal or desktop surface reads.
Project is a tenant key on every stream (conjoined tenancy), so a project is a filter, not a file;
node-level records (the node's own identity file aside, nodes, credential profiles, fleet state) live
beside project streams. The identity records that decide trust (owner root, vouches, revocations,
members, succession) are not node-level: they are recorded in each project's tenant and travel with
the project (section 6), because export carries project tenants only.

The daemon is the only writer. The CLI, the portal, and MCP call one loopback command and query API
on the daemon; the CLI starts the daemon when it is not running. The relay node (designed and not built;
the message lane of section 6, which the message lane row of `prototype-plan.md` section 3 builds) calls
no node's loopback API: a node dials out to the relay, and what it brings back is imported or read by
the daemon itself. This removes the
second-writer problem Fisher's guidance warns about and removes store and code generation from the
CLI, which becomes thin.

Conditions carried from the Fisher evaluation: pin the Fisher version; async projections carry
version constants; write ceremony (optimistic concurrency) only on the parcel, the flow run,
and arbitration streams. hall9k uses none of the Marten features Fisher lacks (no compiled
queries, no Newtonsoft, no child-collection LINQ, no bus); the 32 raw Postgres JSON path strings
are rewritten.

The store reads only current shapes, and upgrades no event or document as it reads it. A home holding
an event in a shape a build before phase 3's gate wrote (a definition in the scope once stored as
`Shipped`, a flow run event naming a software step without the `software/` prefix, a registration from
before repos, the event that set the merge's checks, or a fork base with no content hash) is refused by
the daemon's start, the CLI's detached start, and the record export, before the store is configured,
as a home written before the rename is. The refusal names the commit on main whose build still reads
those shapes and the page (`docs/rebuilding-the-record.md`) that gives the steps to rebuild the record
with it. A flow whose content names a software step without the prefix is current, and the daemon
dispatches, records, and routes its steps under their `software/` names. For a flow written before
the build flow ended at the open pull request, whose open-pr step is named without the `software/`
prefix and routes on `done` and not on `opened`, the daemon records `done` where the software module
answers `opened`. Such a flow version keeps its content and its content hash, so the mapping stays
until no stored flow version in a live node home names the earlier form, which is the ending
condition the engine vocabulary test's exception for it records. Agent content stored before an agent carried its answer schema as content, which
names one of the schemas `build`, `review`, `fix`, or `discovery` and holds no schema content, is current too: it reads and keeps the content
hash it was stored under, and the daemon validates its answers against the document the release
shipped under that name, from a frozen map of those four that serves such content and nothing else.

Rejected: a hand-rolled SQLite event log (loses projections and replay); per-project files (needs
a second node database and merges across files); Postgres (a server to run for one user).

## 6. Transport and trust

Each node exports the events it authored in each project's tenant, which replicates to the project;
the node's own tenant, which holds owner-scope and module-scope definitions, is never exported, and
fleet replication of owner scope to the owner's other nodes is not built. The export is JSONL: one event per line,
in monthly segment files, on a ref named for the node, `refs/coanda/nodes/<node-id>`. Peers fetch,
read lines past their last imported sequence, and import idempotently on origin plus sequence. The
files are a wire format; SQLite is the truth. Events go on the wire once; there are no envelopes
and no transport bookkeeping events. Large artifacts (transcripts, logs, prompts, reports) are
never events, only referenced. Recorded messages between nodes are events in the same stream: a
request that another of a person's nodes resume, pause, or stop a flow run it started (designed and not
built; the message lane row of `prototype-plan.md` section 3 builds it) is an ordinary event on a line,
not an envelope, so the ledger keeps no envelope. The one wire object that is not an event, the
transient message (designed and not built; the message lane row), is the one exception to "no
envelopes", and the message lane below says why and keeps it out of every tenant, export, and segment. Once the private
scope below is built (designed and not built; the private scope row of `prototype-plan.md` section 3
builds it), this ref and every repo carry each origin's team chain alone, a private parcel's events go
on a second chain that only the person's own nodes read, and import is idempotent on origin, scope,
and sequence.

Partial access inside a multi-repo project: what holds today is that each node writes its whole chain in
the project, tags included, to every repo of the project, and each line's tag is recorded and signed with
the line, while nothing yet filters what a repo carries by that tag or forwards by it. Every event carries
a tag, either the names of the project's repos the event is for or "project-wide" (decision f11d3247). The tag comes from the field the parcel's
type declares as its tag field, a module-owned text-list whose values are repo names (the software
engineering module's task type marks its `repos` field), and it is read when the node exports the event.
An event of a parcel's stream, or of the stream of one of that parcel's flow runs, carries the repo
names the field holds at export, read from the field the type version the parcel keeps declares: the one
it was created under, until a migration moves it onto a newer one. A parcel whose type version declares
no tag field, or whose field holds no value, is project-wide, and so is every event of no parcel:
membership, definitions, settings. A decision is a parcel of the record module's decision type, which
declares no tag field, so its events are project-wide too. A retag is not an event of its own: it is a field set on the tag
field, and its line carries the union of the repos the field held before the set, the repos the set
wrote, and those it holds at export, so the old repo set and the new one both carry it even when a later
set has moved the parcel on before the export. A migration's line, likewise, carries the repos the
parcel's tag field holds under the version it left and those it holds under the version it keeps, so a
repo that carried the parcel before the migration carries the migration too; it is project-wide when
either version tags the parcel project-wide, or when the node does not hold the version the parcel left.
The tag is inside the signed bytes, so the node keeps it with the line and never reads it again. A node
pushes to and imports from every repo of the project it holds, and the import's idempotency on origin
plus sequence stores an event that arrives through two repos once (decision 1c6c858b). Every repo of a
project carries the whole chain, tags included, since one chain per project cannot be verified from part
of it; filtering by tag waits for multi-repo push and import. Until multi-repo push and import filter by
tag, whoever can read any one repo's remote of a project can read that project's whole ledger, tags
included, which is a fact of the first version. What the tag is for is designed and not
built: each repo's ref namespace carries the project-wide events plus the events whose tag names that
repo, and a teammate who holds one repo sees the project's membership, definitions, and settings, the
parcels whose type declares no tag field (decisions among them), and that repo's parcels, nothing else;
once the private scope below is built (designed and not built; the private scope row of
`prototype-plan.md` section 3), only the shared ones among those parcels.

A project's repos follow section 14.9. The rule: a node receives the events the repos it holds
carry (decision f11d3247). Today every repo carries the whole chain, so a node that holds any one repo
of a project receives all of the project's events, and holding fewer repos does not mean receiving fewer
events. The guidance (Brian, 2026-11-04), which is the designed intent and waits for multi-repo push and
import to filter by tag: every member of a multi-repo project holds every repo, even one they do not work
in, unless they want none of its events. The intent,
deferred to multi-repo push and import (decision f11d3247): forwarding, where a node holding
several repos pushes into each the segments of other origins that repo lacks and whose tag admits,
as the same signed bytes under the origin's own ref, with no envelope, the chain intact, and import
unchanged. A retag needs no event of its own there either: the field set that narrows a parcel's repos
is tagged with the old and the new repos, so a node losing sight of the parcel learns it moved rather
than seeing it freeze. With forwarding comes an import that tolerates a parcel stream a node holds a
prefix of, with surfaces showing the parcel as continuing in a repository this node does not hold. A
relay that reads nothing it carries cannot give partial access without reading the tag or per-repo-set
encryption; that is a later reopening (section 14.9), and the relay's fast lane below carries a line only
to the sender's own fleet until it is designed.

Volume, from hall9k's own record: 62 MB raw over about 80 days across two nodes; about 12 MB per
node per month before filtering, 2 to 3 MB packed; 25 to 35 MB per node per year in the repo.

The ledger home is a seam whose value is a replicated project setting. Its default kind is the
project's repos, all of them, each carrying the ledger in its ref namespace (decision 1c6c858b);
the relay is a later kind, always beside a git carrier and never the only one (designed and not built;
the message lane below, which the message lane row of `prototype-plan.md` section 3 builds). A project
may have no repos. Such a project has no carrier, so its record
stays on the node (its team chain does; once the private scope below is built, which the private scope
row of `prototype-plan.md` section 3 builds, its fleet chain goes to the fleet carrier the node names,
whether or not the project has repos), and its parcels cannot be claimed, because a claim is held only once a push has
carried it (section 14.9). In phase 3 the ledger home has one kind, the project's own repos, and no setting names
it, and none will name the relay, whose address is node configuration and never a replicated setting
(the message lane, below), and which never carries a chain that has no git carrier, so a project with no
repos keeps its team chain on the node once the relay is built too. Because every node holds its own
lines in its own table and writes them from there to every repo the project registers, a hosting repo is
a mailbox, not an archive. A move command that pushes to a new home, writes the new location, and leaves a
forwarding ref in the old one is designed and not built: section 15's fold-in list places the ledger move
and the forwarding ref after the first version. Runbook rule, once that command is built: move before you
archive.

Trust lives on the event, not the carrier. Each exported event carries origin, sequence, the hash
of the previous event from that origin, and an ed25519 signature over those plus the payload (a
hash chain per node). A reader verifies any prefix and detects a rewind or fork by the chain
breaking. Trust is recomputed on import against the members and succession records. Git signing was
considered and withdrawn because the relay has no commit to sign.

The line. One team chain and one contiguous sequence run per origin per project: an origin's sequence in
a project starts at 1 and steps by one, and its first line in that project names no previous line. Once
the private scope below is built (designed and not built; the private scope row of `prototype-plan.md`
section 3), each origin also keeps a fleet chain in each project, with a sequence run and a
previous-hash run of its own, written in line format 2; what follows here is format 1, the team chain's.
A line is one JSON object on one line, UTF-8, with these members in this order and nothing else:

- `format`: the line format's version, the integer 1. A later format (a skip link, for instance)
  takes the next number and is read beside this one; a reader refuses a version it does not know.
- `project`: the project's id as its registration records it (`ProjectId`), not its name, since
  names can repeat across owners.
- `origin`: the origin's node id.
- `sequence`: the origin's sequence in that project, an integer from 1.
- `previous`: the hash of the origin's previous line in that project, or `null` for its first line.
- `tag`: an array of the names of the repos that carry the event, in ordinal order with none
  repeated, or the string `"project-wide"`, which no array, an empty one included, can equal.
- `stream`: the event's stream id.
- `event`: the id the authoring node's store gave the event. An importer does not carry it: the
  event takes the id the importing node's store gives it, and an event is known across nodes by its
  origin and sequence.
- `recorded`: the time the authoring node's store recorded the event, in UTC, written
  `yyyy-MM-ddTHH:mm:ss.fffffffZ` with every digit. With `stream`, it is what an importer appends the
  event with, so it lands in the same stream at the same time.
- `type`: the event's type name as the events table stores it (for example `definition_drafted`).
- `data`: the event's data, exactly the JSON text the events table stores with only the whitespace
  outside its strings removed, so every number keeps its digits and every string its characters and
  escapes.
- `signer`: the signer's ed25519 public key, 32 bytes in standard base64 with padding.
- `signature`: the ed25519 signature, 64 bytes in standard base64 with padding.

Ids are lowercase hyphenated UUIDs, integers are plain decimal, and the strings outside `data` are
escaped as RFC 8785 escapes them (a quote, a backslash, and the control characters, nothing else).
The signature covers every member but itself: it is over the UTF-8 bytes of the line with its
signature member removed, that is, the line up to the comma before `"signature"`, closed with `}`. A
line has one way to be written, and a line written any other way does not parse, so its bytes are a
function of what it says. The line does not use the JSON Canonicalization Scheme the module approval
uses, because that scheme writes numbers through IEEE doubles and event data can hold any number
(9007199254740993 and 9007199254740992 would canonicalize alike); no event is refused for the size or
precision of a number. A line's hash is `sha256:` and the full SHA-256 digest, in lowercase hex and
never truncated, of the whole line as written, signature included, without its line ending.

A node's identity is its node id, a UUIDv7, and its ed25519 key pair, made at the daemon's first start
on a home and kept in the home's owner-only `node-identity.json`, never rewritten. A home holding part
of one, or one that does not parse, is refused at start rather than given a second identity.

The export (`Coanda.Daemon/Transport/LedgerExport.cs`). In each project tenant, never the node
tenant, every event this node has not yet put on a line becomes the next line of its chain, in store
order, with its data as the store holds it, which is this build's current shape (section 5). Each line is recorded in the store as it is written,
with its origin, sequence, previous hash, tag, signature, hash, and segment, in a record an importer
writes too for another origin's lines; an event the store records on any origin's line is never written
again. The files are one per UTC month of the recorded time (or the month of the line before, when a
clock stepped back across a month's end), `yyyy-MM.jsonl` on `refs/coanda/nodes/<node-id>` in every
clone of the project, made from those records, so a ref deleted or rewound in a clone is written again
byte for byte. A round in which the chain has not grown, and each clone's ref is still the commit last
written and pushed, reads no record and asks git only for each ref; when the chain has grown, only the
files of the last segment written and the ones after it are read and written onto that commit's tree,
and the whole chain is written once at each start or when a ref was changed by anything else. A push sends that ref alone, only when every file the remote's
ref holds is a prefix of this node's file of the same name, and leased on the commit the remote was
seen at, so a ref rebuilt with no shared history still pushes and no line the remote holds is removed
or changed. A failed push is logged and tried again the next round. The daemon exports every 15
seconds unless the node configuration sets `ledgerExport` to false, and a command that must publish
before it answers asks the export for one project at once. A store that exported a line under one node
id exports nothing under another; a store that has exported no line yet binds no id.

The import (`Coanda.Daemon/Transport/LedgerImport.cs`). For each project, every clone fetches the
remote's `refs/coanda/nodes/*` into the namespace its configuration sets aside for peers' ledger refs
(section 14.9), naming that refspec and an exclusion of this node's own ref and nothing else, with tag
following off, so the fetch moves no branch, tag, remote-tracking ref, or ref this node writes. A fetch
that fails is logged and tried again the next round. Each fetched ref named for another node is read as
that node's chain in the project: its segment files in name order, from the line at the sequence this
node holds for that origin, or from its first line when it holds none. A ref named for this node is never
read. A line is stored only when it passes three checks: the chain verifies up to it from the position
held (so a changed line, a gap, a rewind behind the held sequence, and a different line at the held
sequence each fail), naming the ref's node as its origin and this node's registration of the project as
its project; its signer key may sign for its origin by the trust function; and its event is in this
build's current shape. A line whose event type this build has none for is refused as an earlier or a
later shape, since this build cannot tell which it is and has no type to read it as. An earlier shape is refused, by the check that refuses a home holding one (section
5), since once stored it would read as something it is not: a definition in the scope once stored as
`Shipped`, a flow run event naming a software step without the
prefix, a registration carrying any member of the registration from before repos, the event that set the
merge's checks, and a fork base of a name and a store version. A flow whose content names a software step
unprefixed is current, since content and its hash are never changed, and so is an `agent_step_spawned`
with a null agent hash, model, or launch id, since those members are nullable for records written before
they existed. A line whose data this build's type of it would not write back
member for member, such as one holding a member a later build added, is refused too, since storing it
would drop what this build does not know and leave the stored event different from its signed line. A
line that drafts a definition in module or owner scope is refused as well, though its shape is current:
only a node's own module and owner definitions hold those scopes, in its node tenant, which no export
writes, so no sound peer sends one, and resolution reads only project-scope definitions from a project's
tenant, so one stored before this refusal governs nothing. A line whose event is of a type recorded only
in the node's own tenant is refused the same way: `project_profile_set`, `module_profile_selected`,
`agent_overlay_set`, and `agent_overlay_cleared` say what holds for a project on one node alone, and every
read that takes a value from them opens the node tenant, so none belongs in a project's record, and a line
of one of those types stored in a project's tenant before the import refused such lines governs nothing,
since no read takes a value from it. The daemon names these types
in one place, which the import reads. The
first line that fails a check, or that the store refuses,
stops its own origin at the line before it for that round, with the fault and the line's sequence
reported; the project's other origins and the other projects go on, and the next round tries that origin
again from the position held.

The window mark (designed and not built; the phase 6 shape wave of `prototype-plan.md` section 3 builds it,
with the window token of section 11). Every event that records an actor carries an optional member,
`through`. That is a rule about events and not a list of their names, so an event added later that records
an actor carries the member too, and the build's test pins the set. The member holds a word from a closed
set whose only word is `window`. The daemon stamps it in one place, from the principal the call's token
resolved to, and never from anything a request carries: a principal with the window marker (section 11)
writes `window`, and any other principal leaves the member out of the stored event, as a null member is left
out today. The actor's id is the person's id either way, and the mark never changes it. A newer build reads
an event without the member as unmarked. An older build imports a newer node's unmarked events as it always
has, and stops that origin's import at its first marked line, as it does for any member it does not know
(above), until that build is replaced. A line whose `through` holds a word the reading build does not know is
refused and stops its origin in the same way, so a second word added later, such as one for the portal's
chat, is a new shape for an older build. No rendering prints the stored value: `coa` prints its own words for
a value it knows, such as "through <person>'s window" beside the actor, and never words saying the person
asked for the act, since the daemon cannot see who asked. A mark on an imported event is the origin node's
claim, signed by that node, and no more; section 11 says what the mark proves and what it does not.

The root key import trusts for a project is read from a node-local record that is never exported, never
from a fetched line; a project with no such record imports nothing from another origin and says why. The
trust function's records are the identity events of every line this node holds a record of: other
origins' lines stored before or in the same round, and this node's own lines once its export has written
them, pushed or not. An origin's verified lines are admitted together with the identity records of the
admitted lines themselves, which is how the root's chain, whose lines before its root record are signed by
the key that record names, is admitted. A record can withdraw trust as well as grant it, so a run is never
judged by the records of lines after it, which may not be stored: the run admitted is the longest whose
every line its own records and the stored ones admit, and an identity event in a line that is not stored
never counts. Saves end only where the lines through them are admitted by what is stored, so no line is stored on a
record that is not. Because a vouch in one origin's lines can admit another origin, a round reads the
origins that stopped again while any origin stores a line, so the order the refs are read in does not
decide what is stored. Trust is weighed as a line is stored: an event already stored stays stored when its
signer is revoked later, and that key's lines not yet stored are refused from then on.

Each stored event is appended, with the line's data, to the stream the line names in the project's
tenant, at that stream's next version on this node, and in the same save the node keeps the line in the
per-line record the export keeps for its own lines, keyed by the event's local id, with the line's origin,
sequence, previous hash, signature, signer key (inside the line as it arrived), and hash. No event is
stored without its record or a record without its event, so a reader holding a stored event finds its
origin through its record, and the export, which never writes an event the store records on any origin's
line, never signs an imported event as this node's. Lines already held are never stored again, an origin
arriving through two repos is stored once, and each project's import runs under one turn, so the loop and
a command that must see its peers before it answers (which asks the import for one project at once and is
told, for each origin, how many lines were stored, the sequence now held, and the fault that stopped it)
never import the same lines twice. The daemon imports every 15 seconds, unless the node configuration
turns the import off.

An imported event records its origin's work, not this node's. An event is this node's own when it has no
per-line record, or its record names this node as origin; the export writes a record for every line of this
node's own, so having a record does not mean the event was imported. A flow run is this node's when this
node recorded its start. A node writes only to the flow runs it started: the flow run service refuses a
resume, a pause, a stop, an end, or a step's record on a flow run another node started, whoever asks, with a
rule naming that node, and the advance at the daemon's start adopts only the live flow runs this node
started, so a peer's flow run is never run twice. Whether the trigger loop starts anything on an event is
read from the parcel's claims, below.

The claim. A node claims a parcel with `coa parcel claim <parcel>`, which records a parcel claimed event
naming the node, then exports and pushes this node's ledger ref, fetches and imports its peers' refs, and
reports one of three results: held; lost, naming the winning node; or recorded but not yet held, with the
reason the push or the fetch failed. Run again, it records nothing new and runs the push and the fetch
again. A closed parcel is claimed by nobody, and a node that already stores another node's claim on a
parcel, and has none of its own there, is refused a claim, with a rule naming the node holding the stored
claim; so any two claims stored on one parcel were made by nodes that had not seen each other's. The claim
takes the People role set, which holds the Owner and Member roles, and the Agent role is refused it. The claim
is checked by role set alone, and as section 11 (a person's act) says, such a check does not refuse the
principals the daemon makes for itself that hold a role in the set: the trigger loop's and the
derive-parcels step's principals, and the principals the definition import and the project upgrade record
under. A claim counts only when the node that recorded it is the node it names.

The winning claim on a parcel is the one whose ledger line has the lowest line hash, the full SHA-256 the
line format defines, compared as unsigned bytes: one pure function in the core
(`ClaimDecider.Winner`) that returns the same winner for every order of its input, so every node holding
the same claims names the same winner. This node's own claim has a line hash only once the export has put
it on a line, and until then no winner is named. A node holds a parcel when its own claim is the winner
among the claims it stores, a push of its ref carrying that claim to every clone succeeded, and a fetch of
its peers' refs from every clone that began after that push also succeeded and the import of what it
brought finished, whether the claim command or the export and import intervals made them. A round with no
root key record to trust a peer's line by reads none of their claims and does not count, and neither does
one in which a peer's ref could not be read or the store refused a line that passed every check, since a
claim behind either went unread; a peer origin whose import stopped at a faulty line does not keep the
parcel from being held. The push and the fetch are kept in a node-local record in the project's tenant
(`LedgerProgress`) that is never exported. The publish-and-fetch round before a node acts on its claim is
what gives a peer that claimed first the chance to arrive; it is not a lock, and a claim that arrives later
with a lower hash still wins.

A parcel with no stored claim is unclaimed; any other is claimed, and on a claimed parcel only the holder
starts a flow run. The trigger loop reads every event, imported ones too, and weighs the parcel's claims as
they stand when it handles the start, not as they stood at the triggering event: on a parcel this node
holds, it starts flow runs from bound stage entries, follows, deferred follows, and triggers that act on the
parcel an external event names, and fires the triggers on a flow run's end, whichever node recorded the
triggering event; on an unclaimed parcel, only from an event this node recorded; on a parcel another node's
claim wins, nothing. A trigger on a flow run's end follows the claims on the ended flow run's parcel exactly
as a follow of the same end does, though the parcel it creates is a new one, so it fires whether or not the
ended flow run's parcel is closed or holds another live flow run. An entry on a parcel where this node's own claim is not yet held is held back,
in a node-local document per parcel that never reaches the ledger (a record export carries it, each
sequence renumbered to its event's place in the export), and is handled again in the order it was read
once the claim is held or lost, so a claim waiting on its push and fetch does not drop the starts it was
made to protect; while any entry is held back on a parcel, later entries on it wait behind it. A bound
entry whose start these claims allow also waits while any parcel the parcel listed as blocking it at the
entry has not released it in this node's record. A blocker releases its dependents only by closing with a
resolution its type lists as releasing, and with any resolution when its type lists none, judged against the
type version the blocker's record names. A blocker this node has not imported counts as open. A blocker
closed with any other resolution, or under a type version this node does not hold, never releases the
parcel, since no relation is removed and a closed parcel never closes again; the entry stops waiting at
once, whether that blocker closed during the wait or before the entry and whether or not its other blockers
are still open, the bound flow does not start, and the parcel is held. A later close of any other blocker of
that entry starts nothing, and nothing judges a hold again, even once a missing type version arrives. The
attention query lists a held parcel apart from the paused flow runs and the held follows, with the stage it
entered, the bound flow, each blocker that will not release it with the resolution it closed with (or that
this node does not hold its type version), and each other blocker of the entry not yet closed in this node's
record, until a flow run starts on the parcel (by hand or otherwise), it closes, it moves, or it migrates
onto another version of its type (section 8). A person
releases it by starting the bound flow by hand, which is not a stage entry and so is not held back by
blockers, or closes it. Holding a parcel records no event, and a held parcel is never sent to a window nor
fires a trigger. Every lever and refusal that gives a person a `coa` command to copy (this lever, the
software module's levers that set a setting, name a task's repo, and select a credential profile, an
unconfigured module's lever, the levers for a module switched off and for an agent overlay set against another
vendor, the refusal for an unregistered project, and the line `coa project add` prints) gives it only when
each name placed in the command is a plain name (letters, digits, hyphens, and underscores) that does not
start with a hyphen, since a person copies the command into a shell, no name in it is quoted, and a word
starting with a hyphen reads as an option. Otherwise it gives no command line: a fixed sentence says that no
command is given because a name it would carry is not a plain name, names the command by its verbs alone, and
never repeats the name, while the rest of the instruction, and the resume where there is one, stays. The
command is withheld rather than quoted because a lever is read on more than one platform, in the portal, and
by a window, and no one shell's quoting is right everywhere. Prose outside a withheld command keeps naming the
project as it did. The held parcel's lever gives the `coa flow start` command when the flow name and the
project name both pass; otherwise it names neither, says that no command is given because one of them is not
plain, and says that the parcel is released by starting its stage's flow by hand or by closing it. The flow
starts once every blocker has
released the parcel, as the principal a start at the entry would have acted as, unless the parcel is by then
closed, holds a live flow run, or has moved since the entry. Only a node whose
claims let it start the flow judges the blockers, the claims weighed again when the wait ends, and the
wait and the hold are node-local and record nothing, so no other node ever reads a judgement made from this node's view.
A follow waiting for a release starts on any node's release, since it waits only once this node's claims let it
start. An external event another node recorded creates no parcel here, neither a trigger's nor a
subscription's, and starts an act-on-parcel trigger's flow only on a parcel this node holds. The
flow run service refuses a start or a follow on a claimed parcel this node does not hold, whether a person
or the trigger loop asks for it, with a rule naming the winning node or saying that this node's own claim is
not yet held. When an import makes another node's claim the winner on a parcel where a flow run this node
started is live, running or paused, the daemon stops that flow run with a reason naming the winning node
(`flow-run.yield`, the daemon's own entry). A bound entry the stopped flow run held is not started again by
the winner (decision 2d0ab2d3); a person starts it. A follow another node already started on the parcel,
for the same parent and flow, is not started again on the holder either.

A parcel's live flow run, as any node folds it, is the first flow run attached while none was live, and a
release clears it only when it names that flow run. So the winning node's own live flow run stays the
parcel's live flow run after it imports the losing node's start, stop, and release, in whatever order the
loser recorded its stop against its import of the winner's start, and is adopted at a restart. The nodes do
not always agree on it: a node that had another flow run live when the winner's attach arrived ignored that
attach, so once its own flow run is released it folds no live flow run while the winner's still runs.

The vouch. `coa node vouch <node-id> <public-key> --project <project>` is open to the Owner role alone
and is checked by role set alone, and as section 11 (a person's act) says, such a check does not refuse
the principals the daemon makes for itself that hold that role: the principals the definition import and
the project upgrade record under. It records a node vouched event for that node id and that exact key in
the project's tenant, then exports and pushes the project before it answers, and reports that the vouch is
pushed, or that it is recorded but not yet pushed with the push's reason. In a project registered with no
repos it records the vouch and reports that it is not pushed because the project has no repo to push it
to, which no later run changes, so it does not advise running the command again; either way the command
exits 1, as it does whenever the vouch is not pushed. When this node's own key may not sign in the project
by the identity records it holds once the vouch is stored (counting its own records on no line yet, and judged
against the key in its root key record for the project), the answer also says that this node's key is not
yet trusted by the records it holds, because no vouch that counts for it has arrived, and that a node
counts the vouch recorded here only once that node trusts this node's key; that is the case on a node that
joined before the owner's vouch for it arrived, and the line claims nothing about what the owner's node
holds. Every answer ends with the vouching rule, recorded or already held, pushed or not: "Vouch only
for nodes you run yourself. Every node in the project accepts what a vouched node records, and this
version of coa neither verifies the role of the node that signed what it imports nor asks you to accept a
project's commands before this node runs them; either one would lift this rule." Run again with the same id and
key, it records nothing and pushes again. It records nothing, and is refused with a rule naming the
case, when the node id or the key is
this node's own, when the project's records already pair the node id with another key or the key with
another node id (by a vouch or by the owner root), or when the key is not 32 bytes in the line format's
key form. The owner root is recorded with the owner's first vouch in a project: on a node that recorded
the project's registration itself, a vouch in a project holding no owner root first records the owner
root naming this node's id and key, and writes this node's root key record for the project naming its
own key, in the same save, so the owner's node imports what the nodes it vouches for push. The root
node's lines before its root record are signed by the key that record names, and import admits them
through it: a run of lines from one origin that verifies with the trusted root key and carries a root
record naming that origin and that key is judged with that record counted, on a node's first import and
in every later round, so a project registered and worked in before its first vouch reaches a joined node
whole. A node whose registration of a project was imported never records an owner root, and its vouch in
a project with no owner root is refused, since the owner's node records the root with its first vouch.
A project in which nothing was ever vouched has no identity event and no root key record.

The join. A node joins a project with `coa join <remote> --root <fingerprint>`, given the project's
remote exactly as its registration records it and the fingerprint of the owner's root key, which a person
carries from the owner's `coa node show` and which is never read from the remote. A fingerprint is
`sha256:` and the full SHA-256 digest of the key's 32 bytes in lowercase hex, 64 digits, never
truncated, the one printable form `coa node show` prints and `coa join` reads. The join fetches the
remote's ledger refs into a scratch clone under the node home, and takes the root key from the owner
root record whose key has that fingerprint: one signed by the key it names, from the node it names, whose
origin's chain, signed by that key, verifies through both that record and the project's registration.
It hands that key to the trust function as the project's root. It then writes the root key record with
that key, moves the scratch clone to `projects/<project>/repos/<repo>/` with the given remote as its
origin, and imports the project at once, which stores the owner's registration line rather than
recording a registration here, so the joined node holds one registration, the owner's, under the owner's
project id and name, and its export never writes one. It prints the project's name, this node's id and
public key, the import's result for each origin, and whether this node's own key is yet trusted in the
project. A join succeeds whether or not the owner's vouch for this node has arrived; the owner's node
stores what this node records once the vouch is recorded, the lines recorded before it included. The join
is refused, and leaves no registration, root key record, clone, scratch fetch, owner id record, or stored
event, when no root record on the remote has a key with the fingerprint, when that record's chain does
not verify through it and the registration, when the remote's lines root more than one project at that
key, when the remote is not exactly the remote of one of the registration's repos, when a project of the
same name in any letter case is registered here under another id, when this node records an owner id
other than the registration's, when this node records none and the registration's id begins or ends with
whitespace, when something other than an unfinished join's clone is at the clone's
path, and when the fetch fails. A join that passed every check and then stopped before the import stored
the owner's registration (cancelled, the daemon stopped, or an owner's line that does not import) leaves
its root key record, its clone, and perhaps its owner id record, and says it is not finished when it
returns at all. The same join run again verifies the remote afresh and picks up from there: a clone at
the path, whose origin is the given remote, in a project not registered here whose root key record names
the verified key, is one only a join leaves, since a join writes that record before it places the clone. A
join of a project this node holds under the same id changes nothing and says so. The daemon's start-time switch-on of the default modules records
nothing in a project whose registration was imported: its modules are the owner's, and arrive on the
owner's lines.

The owner id. Each node keeps one owner id, in a node-local record in the node home
(`node-owner.json`) that is never exported. The CLI names it as its principal, and the daemon checks a
call's principal header against it; a node with no record uses the operating system account's name. A
node that registers a project with no record records the id that registered it, and a node that joins
records the registered-by id of the owner's registration it imported, so the joined node's commands and
its records carry the owner's id, not the account name of the machine it runs on. A node that registered
projects before the record existed has acted as the account's name all along, so its daemon's start
records that name when it finds a project this node registered and no record. A join is refused when
the node already records another id. A node with no record never records an id that begins or ends with
whitespace, since the CLI's principal header cannot carry such an id intact: registering under one, or
joining a project whose registration names one, is refused before anything is recorded, and the start
records nothing then. An id with whitespace only inside it is recorded as it is, and a record that already
holds a whitespace-edged id is read and kept as it is.

Identity: one owner root, one key per node, vouches, root-only revocation, and succession by ranked
keys (successor named, root rotated, successor revoked), carried over from hall9k as events. The
identity events (owner root recorded, node vouched, node revoked, member added, member removed,
successor named, root rotated, successor revoked) are recorded in each project's tenant, never the
node tenant, and travel with the project in its export, so every node holding the project reads the
same records. Trust is one pure function in the core over those records, each with its signer key,
origin, and sequence, and the key the reader trusts as root: it answers whether a key may sign for an
origin and why not, the ranked root set, and a member key's role, and it reads the records as a set,
so any arrival order gives the same answers. A record counts only when its signer may sign for the
record's own origin. An offline heir key is a later option for the single-node owner.

hall9k settled "latest wins", "an earlier key outranks a later one", and "the first rotation to land
wins" by the order of one shared ledger. Coanda has no shared order, only each origin's own chains in
a project, ordered within each chain and not across them: its team chain and, once the private scope
below is built (designed and not built; the private scope row of `prototype-plan.md` section 3), a fleet
chain beside it. So this version changes those inherited rules into forms that need none:

- A node id and a key are bound one to one. The root record binds the root node to the root key and a
  member added binds the member's root node to its root key, so a vouch pairing either side with
  another does not count; when counting vouches pair one node id with two keys, or one key with two
  node ids, none of those pairings may sign. Because of the binding, every record a key signs sits in
  one chain, which is what makes "earlier in a chain" well defined.
- A revoked key stays revoked in this version, and every record it signed stops counting, whenever it
  was signed. The recovery from a mistaken revocation is a fresh node through join.
- Rank follows the rotation chain from the original root: the original root ranks 0, and a counting
  rotation, signed by a successor its superseded key named, ranks the successor one below the key it
  supersedes. No key's acts undo the rank of a key that outranks it, since a revocation of a key that
  outranks its signer, or of the signer itself, is ignored, and a key once ranked keeps its rank
  whatever lower keys sign later. A successor counts when it names a node with the exact key a counting
  vouch gives it. When a key that outranks it vouched its node directly, that vouch is read from the
  vouches of the keys that outrank it alone, so a vouch from any other key, conflicting or not, cannot
  unseat it. Otherwise the pairing must be one trust reaches at the namer's rank, so a clash from below
  can stop only a successor vouched through some other node.
- Revoking a successor voids every root-set act its key signed (revocations, namings, successor
  revocations, member changes, and its rotation), whenever made. The vouch that admitted its node,
  and the vouches its key signed, stand unless a node revocation revokes its key.
- Competing rotations of one key settle by the order in which that key named their successors in its
  own chain; a voided rotation takes no part. A node that acted on the losing rotation changes its
  answers when the winner arrives.
- A member removal stands in this version, whatever adds are recorded. A member's role is the role of
  the add signed by the highest-ranked key, and among that key's adds the latest in its chain; the
  role has no effect on signing, and no member joins the ranked root set.

The private scope. This paragraph, and each after it up to the one on what a team remote carries, is
designed and not built: the private scope row of `prototype-plan.md` section 3 builds it, after phase
6's gate, as forwarding above waits for multi-repo push and import (decision 23a13573 records the shape). Once it is built, each
origin keeps two signed chains in each project. The team chain is the chain this section describes
above: every line written before the build is on it, it goes to the project's repos under
`refs/coanda/nodes/<node-id>`, and every node holding the project reads it. The fleet chain carries the
work of the parcels that are private, and only the person's own nodes, their fleet, read it, from a
remote the person names (the fleet carrier, below). A parcel is private while its events go on the
fleet chain and shared once they go on the team chain, and the move is one way. Where this section,
section 8, or section 14.9 speaks of an origin's chain, its ledger ref, or its record before this
passage, it means the team chain once the private scope is built, and the paragraphs below say what
differs for the fleet chain.

The fleet line (designed and not built; the private scope row). The two chains have a sequence run each
and a previous-hash run each: an origin's first fleet line in a project has sequence 1 and names no
previous line, whatever its team chain holds, and neither run ever names a line of the other. A fleet line
is line format 2: the members of format 1 in their order, with one more, `scope`, right after `format`,
whose value is the string `"fleet"`. The scope is inside the signed bytes, so a fleet line can never be
presented as a team line or the reverse. Format 1 stays exactly as it is above: it always means the team
chain, it carries no `scope` member, and every team line is still written in it, so no line already
signed is read differently, a build that reads only format 1 keeps reading a teammate's team chain, and
that build refuses a fleet line as a format version it does not read. A format 2 line whose `scope` is
anything but `"fleet"` is refused. A fleet line carries its event's tag as a team line does, and its
`data` is the store's exact JSON as on a team line, so a line never carries ciphertext. Import is
idempotent on origin, scope, and sequence, and the per-line record the export and the import keep gains
the scope, with every record written before the build read as team.

Which chain an event goes on (designed and not built; the private scope row). The export picks an
event's chain when it writes the event's line, as it reads the tag today, and never moves a line once
written. A parcel's chain is fixed by the chain its creation event went on, so every parcel whose creation
is already on a team line, whether this node recorded it or imported it, is shared, and stays shared,
with no share event. An event of a private parcel's stream goes on the fleet chain unless the parcel's
share event comes before it in this node's store; from the share on, the parcel's events go on the team
chain. A flow run's events go on the chain its parcel was on when the flow run started, so a flow run
started while its parcel was private stays on the fleet chain to its end. Where a parcel starts: one a
person creates starts on the fleet chain; one a flow run derives, and one a trigger creates on a flow
run's end or on a flow run's pause, starts on that flow run's chain, so a flow run a teammate can see
never makes or waits on a parcel the teammate cannot; one a subscription or a trigger creates from an
external event starts on the fleet chain. Once the private scope is built, parcels start private in
every project; the parcel type member that makes a type's parcels start shared is intended and not built
(section 8).

The event list (designed and not built; the private scope row). Every event type the store records at
the commit this passage was written on is placed here, with the stream it lives in, and none is left to
a default:

- No chain, because they are recorded in the node's own tenant, which no export reads:
  `project_profile_set` (the credential profile a project names), `module_profile_selected` (a module's
  credential profile selection in a project), `agent_overlay_set` and `agent_overlay_cleared` (the
  node-local overlay of a project's agent, section 9), and `definition_drafted`, `definition_published`, and
  `definition_retired` of a module-scope or owner-scope definition, each in its own stream.
- The team chain: the identity events `owner_root_recorded`, `node_vouched`, `node_revoked`,
  `member_added`, `member_removed`, `successor_named`, `root_rotated`, and `successor_revoked`, in the
  stream of the save that records them; `project_registered` and `project_modules_set`, in the project's
  stream; `module_setting_set`, in the stream of a module's replicated settings in the project;
  `definition_drafted`, `definition_published`, and `definition_retired` of a project-scope definition,
  in the definition's stream; `subscription_recorded`, in the subscription's stream, which no command
  records any more, so every one a node holds is already on a team line; and the share event,
  `parcel_shared`, in its parcel's stream. So membership, vouches, revocations, succession, and
  project-scope definitions go on the team chain. Once the message lane below is built (designed and not
  built; the message lane row of `prototype-plan.md` section 3), the identity event that publishes a
  node's agreement key, `node_agreement_key_published`, goes on the team chain too, in the stream of the
  save that records it.
- The chain of the parcel whose stream holds it, by the rule above: `parcel_created`, `parcel_moved`,
  `parcel_field_set`, `parcel_migrated`, `parcel_closed`, `parcel_claimed` (refused on a private parcel,
  below), `parcel_relation_recorded`, `parcel_flow_run_attached`, and `parcel_flow_run_released`. A
  relation lives in the stream of the parcel that holds it and names another parcel, and an attach or a
  release names a flow run; each goes on the chain of the parcel whose stream holds it, whichever chain
  the parcel or flow run it names is on. Once the journal of section 8 is built (designed and not built;
  the phase 6 row of `prototype-plan.md` section 3 builds it in its journal build), a journal entry,
  `parcel_journal_entry_added`, goes on the chain of the parcel whose stream holds it too, so an entry
  written while the parcel is private stays on the fleet chain, and one written after its share goes on
  the team chain.
- The chain of the flow run whose stream holds it, by the rule above: `flow_run_started`, which names the
  flow run's parcel, `step_started`, `agent_step_spawned`, `agent_step_session_opened`,
  `agent_step_respawned`, `agent_step_answered`, `agent_step_unanswered`, `agent_step_usage_recorded`,
  `group_step_started`, `group_members_entered`, `group_joined`, `system_step_dispatched`,
  `system_step_completed`, `flow_run_paused`, `flow_run_resumed`, `flow_run_stopped`, and
  `flow_run_ended`; and, once a step's failure routed on (section 7) is built (designed and not built; the
  phase 6 row's step failure build), `step_failure_routed`.
- The chain of the flow run they name, though they live in a stream of their own and never in the flow
  run's stream, once the message lane below is built (designed and not built; the message lane row of
  `prototype-plan.md` section 3): a request between nodes, `flow_run_request_recorded`, its withdrawal,
  `flow_run_request_withdrawn`, and its result, `flow_run_request_carried_out` or
  `flow_run_request_declined`, each in the request's own stream. A request about a shared parcel's flow
  run therefore leaves a node on the team chain, as that flow run's events do, and one about a private
  parcel's flow run stays on the fleet chain.
- `external_event_recorded`, in the stored external event's own stream, which may name a parcel without
  living in its stream. When it names a parcel this node holds, it goes on the chain an event of that
  parcel's stream recorded at the same place in this node's store would go on; when it names none, or one
  this node does not hold, it goes on the fleet chain.

An event type added later to a parcel's or a flow run's stream follows the rule that places that
parcel's or that flow run's events. Any other event type added later goes on the fleet chain until the
design places it, since a line kept private by mistake can be shared later and a line published by
mistake cannot be recalled.

The fleet carrier (designed and not built; the private scope row). The fleet carrier is a seam beside the
ledger home, with one kind, a git remote; the relay is a later kind of both, always beside a git carrier
and never the only one (the message lane, below; the message lane row). Its address is named in the
node's configuration, for each project, and never in a replicated setting, since it belongs to one
person's nodes and a replicated address would be one every node fetches from. A carrier whose remote is
one of the project's repos is refused. Coanda cannot verify that a remote is private: that refusal catches
only a remote the project records as a repo, and who else can read the remote a person names is the
person's to know. The node keeps a bare clone of the carrier under the project's directory, apart from
the repos' clones; it pushes its fleet chain to `refs/coanda/fleet/<node-id>` there, in the same segment
files and under the same push rules as its team ref, and fetches `refs/coanda/fleet/*` into
`refs/coanda/fetched/fleet/`. No repo's clone pushes or fetches the fleet namespace, and the carrier's
clone fetches nothing else. The fleet carrier carries a person's whole fleet chain, unfiltered by repo
tags, and a shared parcel's events are tagged on the team chain as they are today. A project whose node
names no fleet carrier keeps its fleet chain on the node, as section 14.9 keeps the record of a project
with no repos, until a carrier is named and the node pushes the whole fleet chain to it. Until then its
private parcels are on that node alone: the person's other nodes see a new parcel only once each names
the carrier or the parcel is shared.

Fleet import (designed and not built; the private scope row). A node stores a fleet line only when it
arrived on the fleet carrier's own ref namespace (or, once the relay's fast lane is built, designed and not
built in the message lane below and built by the message lane row, in a sealed box from the relay that
opened with this node's agreement key and whose sender is in this node's fleet), it is format 2 with scope fleet, its chain verifies from
the fleet position held for its origin, its signer may sign for its origin by the trust function above,
its origin is in the reading node's own fleet, and its event type is not one the event list places on the
team chain. A format 2 line read from a team ref is refused and reported as a fleet line found on a team
remote. The owner's fleet is the nodes of the ranked root set and the nodes a key of the ranked root set
vouched directly, unless revoked. A vouch signed by any other key, though the trust function counts it for
signing, adds no node to any fleet, because trust follows vouches from node to node and a fleet must not.
A member's fleet is the member's root node alone, until the design gives a member's nodes a fleet of their
own. A node in no fleet imports no fleet line. Fleet import reads its trust from team-chain records only,
since the event list keeps every identity event off the fleet chain, so no node holds a project's fleet
chain without its team chain. The vouching rule the vouch prints now also guards private work: a node a
key of the owner's ranked root set vouches reads the owner's private parcels once it can reach the fleet
carrier, and the build extends the rule as printed to say so. A revoked node keeps the fleet lines it
already imported, as a stored event stays stored above; its access to the fleet carrier is the person's
to withdraw, at the remote.

The share (designed and not built; the private scope row). A person shares a private parcel with
`coa parcel share <parcel>`, which records one event, `parcel_shared`, in the parcel's stream on the team
chain. It carries the parcel's id, type, and type version hash, its created-by, created-at, and origin,
and its current title, fields, stage, and relations, with its resolution and close reason when it is
closed, from which a teammate's node builds the parcel without any earlier event of its stream. It never carries history, a prompt, or a transcript (decision a50d48ec). A relation to a
private parcel carries only its kind and the other parcel's id, and since ids are UUIDv7 this reveals that
parcel's existence and creation time. A shared parcel can be closed but never made private again. Sharing
takes the People role set alone, which section 11 (a person's act) reads as a person's principal and no
principal the daemon makes for itself; the Agent and Module roles are refused it, and no shipped step shares,
because a share publishes to a remote that may be public and cannot be recalled, and an agent steered by
text it read must have no way to make that publication. That reason covers agent steps, which the share
refuses. That refusal does not hold against a step that holds a shell, which can read the daemon token and
share as the owner; section 10 says what holds against a session that holds `shell`. The window may share as the person (section 11), so between a terminal window steered by text it
read and a share stand only the window persona's instructions, its say-back among them. A share is refused while a flow run on the parcel
is live, running or paused: that flow run's events stay on the fleet chain, so a teammate's node would
fold its release with no attach and could start a second live flow run on the parcel. That refusal sees
only what the sharing node holds after its fetch, and this is a stated cost that nothing stops (decision
6fb98795): a fleet node that stores a share while its own flow run on the parcel is live, one whose attach
the sharing node had not imported, keeps that flow run and names it in the attention it already shows for
uncovered lines (below); the flow run's release then goes on the team chain naming a flow run no teammate
holds, and clears nothing there; a teammate's node may start a second flow run on the parcel meanwhile, the
disagreement about the live flow run this section already admits; and the repeated share that repairs it is
possible only after that flow run ends, since a share is refused while one is live. A share is refused,
naming them, while the parcel has private blockers, until the row's later increment, which lists the
private parcels the parcel is blocked by, transitively, asks the person to confirm, and shares them
together. Until that increment, a blocked-by recorded on a shared parcel that names a private parcel is
refused the same way, naming it, since a teammate's node counts a blocker it cannot see as open
(section 8).

The share command fetches and imports the fleet carrier before it records, as a claim fetches and imports
its peers, so the state it carries holds the person's other nodes' events on the parcel as far as the
carrier holds them. One rule then decides where every event of the parcel stands at a share: a node
asks the export for the project at once, as a command that must publish before it answers does, before
it reads the state and the positions a share records and before it stores an imported share, and records
no event of the parcel between that export and the share, so at the moment a share is recorded or stored
every event of the parcel that node has recorded is on a line, whether or not a push that follows
succeeds: before the parcel's first share, a line of its fleet chain. The export this rule asks for is the
writing of lines, and an import never waits on a push. A repeated share is a share, and follows the same
rule. An event recorded after the share in that node's store goes on the team chain
(above), so no event of the parcel is ever left between the two: every event a node holds on the parcel
is on a line, imported or its own, or recorded after the share. The share event names the fleet
positions it covers: for each origin whose fleet chain holds an event of the parcel this node has stored, the sequence of the last such event. On the team chain those positions show
how many fleet lines each of those nodes had written in the project up to its last event on the parcel, a
lower bound on the person's private work before the share, and the ids of the nodes that worked on the
parcel, though none of that work's content. A fleet node that stores a share while it holds fleet lines
of its own on that parcel past the position the share names for it (or any, when the share names none
for it) shows this in attention, naming the parcel and those lines: by the rule above they are on its
fleet chain, since it exported them before it stored the share, and no teammate sees them. A share
replaces exactly the members it carries (the parcel's id, type, type version hash, created-by, created-at,
origin, title, fields, stage, relations, resolution, and close reason) and nothing else of the parcel's
folded state (decision 6fb98795 narrows the rules below to this, and records the two positions of its
ruling). A fleet line a stored share covers is stored: fleet import keeps it, with its record, so its
origin's chain still verifies through it. The parcel's fold skips a covered fleet line, one at or below the
position a stored share of that parcel names for that line's origin, only when its event is
`parcel_created`, `parcel_moved`, `parcel_field_set`, `parcel_migrated`, `parcel_closed`, or
`parcel_relation_recorded`, the six whose whole effect is on the members the share carries.
`parcel_flow_run_attached`, `parcel_flow_run_released`, and the journal's `parcel_journal_entry_added`
(section 8, parcel content, designed and not built) are folded as if no share were stored, covered or not,
and an event type added later to a parcel's stream is not skipped until the design says a share carries
its effect, since the mistake that keeps work can be repaired and the one that drops it is silent. So a
person's other node that stores the share before the lines it covers, because
it named the fleet carrier later or its team fetch ran before its fleet fetch in a round, keeps the
parcel as the share and the team events after it built it, and does not fold the covered moves over it
or record the covered relations a second time, while it still folds the covered attaches, releases, and
journal entries; and every node of the person's fleet keeps folding a private parcel's journal entries
after the share, on a rebuild included. A fleet line on the parcel past the position the share
names for its origin, or from an origin the share names none for, is private work no teammate sees until
a later share covers it, and it keeps its effect whichever side of the share it arrived on. One stored
after the share, which by the rule above is another origin's, is folded over it in arrival order. A node
that stores a share folds again, over the state the share carries and in arrival order, every fleet line
of the parcel's stream it already holds that no stored share covers and whose event is one of the six above,
its own included, so the share replaces the parcel's state without dropping private work it did not carry;
an event of any other type was never replaced, so it is not folded again. A person's repeated share is
the repair: a share recorded again on a shared parcel carries the state and the positions as they stand
then. Because the node that shows the attention still holds its uncovered lines' effect, a repeated share
recorded there carries that effect in its state as well as naming those lines in its positions, so a node
that skips them as covered, or that folded them before and has its state replaced, loses none of that
work.
A node holding a parcel's creation on a fleet line treats a `parcel_shared` as that parcel's share only when
the share's origin is in the node's own fleet (fleet import, above), and the positions a share names count
only for origins in the fleet of the share's own origin. A share that fails this is stored, since its
origin's team chain must verify through it, changes neither the parcel's chain nor its fold, and is shown in
attention naming the origin. A private parcel's id is not secret, since a relation from a shared parcel
reveals it, so without this check any node that may sign for its origin could name the parcel in a share
and move the person's later work on it to a remote that may be public.

A repeated share is applied in arrival order like any imported event, since Coanda has no order across
origins. The cost is that two nodes that receive two shares, or a share and another origin's event on the
parcel, in different orders can fold the parcel differently, and stay apart until a later share, recorded
after the sharer has imported what it covers, carries one state to both. Said outright: a repeated share
drops, on every node where it arrives later, the effect of a team-chain event on the parcel that the
share's recorder had not imported, the event's recorder's own node included, and no attention is shown for
it.

Parcel content at a share (designed and not built; the private scope row of `prototype-plan.md` section 3
builds the share, and the phase 6 row's brief and journal builds build the content, section 8). A parcel's
brief is one of its fields, so a share carries it as it carries any field. Journal entries written while the
parcel was private stay on the fleet chain when it is shared, since a share never carries history, and
entries added after the share go on the team chain (the event list, above). The summarizer never reads the
journal, and that is what keeps a share from publishing a digest of private entries in the brief. A brief
written while the parcel was private may still summarize the recorded answers of flow runs whose events
stay on the fleet chain, so a share publishes that summary with the brief, as it publishes any field such a
flow run set. A brief written after the share may summarize them too, because a named flow step source reads
the latest recording on the parcel whichever chain holds it, so the brief kept current can publish such a
summary on the team chain with no act of the person. Setting the brief by hand before the share does not
prevent that.

A claim on a private parcel is refused before anything is recorded, as section 14.9 refuses a claim in a
project with no carrier, and an unclaimed private parcel still triggers on the node that recorded its
events, as any unclaimed parcel does (the claim, above). Claims on private parcels are the private scope
row's last increment, recorded there and cut apart from the other three (designed and not built).

What a team remote carries (designed and not built; the private scope row). A team remote, which may be
public, carries identity, definitions, settings, share events, and the events that follow a share. It
never carries a fleet line, the fleet ref namespace, an event of a private parcel or of a flow run started
while its parcel was private, or the fleet carrier's address. Because each chain has its own sequence
run, the team chain steps by one with no gap where private work was recorded, so its sequence reflects
none of it. What the team chain does show of private work is what a share event carries, its fleet
positions included, and what a relation to a private parcel carries: that parcel's existence and creation
time. Private covers the ledger and nothing else: the branches and pull requests a private parcel's flow
runs open in a repository are exactly as public as that repository.

The message lane. This paragraph, and each after it up to the one on what sealing protects, is designed
and not built: the message lane row of `prototype-plan.md` section 3 builds it, after phase 6's gate and
after the private scope row, in three increments (decision 3cbe2614 records the shape). Nodes of one
person's fleet need to ask one another to act and to know whether one another are alive, and the ledger
serves the first and not the second. So the lane has two classes of message. A recorded message, a
request that another node of the fleet resume, pause, or stop a flow run it started, is an ordinary event
on a line, exported and imported like any other, and not an envelope, so "there are no envelopes and no
transport bookkeeping events" stays true of the ledger. A transient message, of which the heartbeat is
the first kind, is the one new wire object and the one exception to "no envelopes": it is a signed and
sealed object that is not an event, because a heartbeat every minute must not live forever in a signed
chain that may be public. A transient message is never stored in a tenant, never exported, never in a
segment, and never written to a git remote. The relay, a node role that forwards sealed boxes beside git,
carries transient messages and, later, ledger lines; when it carries a line, the sealed box is carrier
framing around the exact signed bytes of the line, as a git commit is, which the receiver opens and then
imports unchanged, so a line never carries ciphertext.

Requests between nodes (designed and not built; the message lane row's first increment, which needs no
relay and no new key and runs over the ledger as it is). A person on one node of their fleet asks another
node of it to resume a paused flow run with an answer, to pause a running one, or to stop one, when the
other node started it, since a node writes only to the flow runs it started (above), and that rule stays
true as written. The asking node records `flow_run_request_recorded` in a stream of the request's own,
whose id is a UUIDv7 the asking node gives it, naming the flow run, the node that started it (the holder),
the kind (`resume`, `pause`, or `stop`), the person who asked, and the answer and note for a resume or the
reason for a pause or a stop. The request, its withdrawal (`flow_run_request_withdrawn`, which counts only
when its origin is the request's origin), and the holder's result (`flow_run_request_carried_out`, or
`flow_run_request_declined` with the reason, each counting only when its origin is the holder the request
names) all live in that stream and never in the flow run's stream, and they go on the chain of the flow run
they name, as the event list above places them. The holder carries a request out on import, through the
same checks a local command passes in the flow run service, and records the result as its own event. It
weighs a request only once the import round that brought it has finished, so a withdrawal that arrived in
the same round counts, and it carries a request out at most once. Every refusal a local resume, pause, or
stop would meet is recorded as a decline with that refusal's reason (a resume carrying an answer at a group
among them, decision 6218aa1a). A request waits on an offline node until it is withdrawn or the flow run is
no longer in a state it applies to, and a holder that returns to find the flow run ended, or no longer
paused or running as the kind needs, declines it. A withdrawal that arrives after the result changes
nothing.

A resume request names the pause it answers by that pause's origin and its sequence on the chain the flow
run's events go on, because `flow_run_paused` carries no id of its own and an event is known across nodes
by its origin and sequence. The holder declines a resume request when the flow run's current pause is any
other, so an answer typed for one question is never applied to a later one. When two requests answer one
pause, the first imported is carried out and the second is declined, naming the first. The resume the
holder records names the request it carried out in a member the resume event gains, `request`, holding
the request's origin and sequence and left out of the stored event when the resume came from no request;
the event's existing `resumedBy` names the person the request records, and its existing `answer` holds the
request's answer.

Who may ask (designed and not built; the message lane row's first increment). A request is recorded only
under a person's principal: the principal a call holding the daemon token acts as, the node's owner
(`NodeOwner.Principal`), and that person's window, which acts with the person's own principal (decision
0edae497), as section 11 (a person's act) defines it. It is refused to a session token, a module token, and every principal the daemon makes for its
own steps and triggers, which hold the Member role today, so the command checks the principal and not the
role alone. It is honoured only when its origin is in the holding node's own fleet as the private scope
defines it (fleet import, above): the owner's fleet is the nodes of the ranked root set and the nodes a key
of it vouched directly, so an owner's node cannot direct a member's node, and a member's node cannot
direct the owner's. What this stops is a steered agent step or a module asking another node to act. That
refusal does not hold against a step that holds a shell, which can read the daemon token and record a
request as the owner; section 10 says what holds against a session that holds `shell`. What
it does not stop is the window, or any process holding the daemon token, which can then direct every node
of the fleet and not only its own; and a stolen fleet node key can record requests every other fleet node
honours, so the answer to a lost node is its revocation in every project. While a member's fleet is the
member's root node alone, requests, the heartbeat, and the fast lane give a member's nodes nothing, since
the only node a member's node could ask is itself; that waits for the design that gives a member's nodes a
fleet of their own. A request from outside the holder's fleet is never acted on and draws no result: the
holder's attention shows only a count of such requests, naming the asking node and the kind and never the
answer text, and never sends it to a window. Every string of a request the daemon did not compose (the
answer, the note, the reason, the person's id, and the flow and step names it shows beside them) is folded,
shortened, and fenced at render, as section 11 fences the strings of a window message (decision
ade1b222). The build extends the vouching rule the vouch prints to say that a vouched node of the
person's fleet can ask this node to resume, pause, or stop its flow runs.

The asking node's view (designed and not built; the message lane row's first increment). The attention
query lists each paused flow run another node of this node's fleet started apart from this node's own,
naming that node and its state on the node list (below), with a lever that records a request
(`coa flow-run request <flow-run> resume`, `pause`, or `stop`) rather than acting on the flow run, which
the flow run service still refuses. It lists each request this node recorded that has no result yet as
waiting on its holder, and the result once it arrives. The courier does not deliver a peer's pause to a
window in the first build: the deliver-to-window step sends only the paused flow runs this node started,
so one pause reaches one window, the holder's.

Older builds (designed and not built; the message lane row). A build that predates the request events
stops that origin's import at the first of them, as import already does for any event type a build does
not know (above), and the same holds for `node_agreement_key_published` and for any member the lane adds
to an event type that already exists, such as the resume's `request`, which a build without it refuses as
a member it would not write back. So a node that records a request, or publishes an agreement key, stops
every older build's import of its lines from there until that build is replaced.

The transient message (designed and not built; the message lane row's second increment). A transient
message is one JSON object, written by the line's rules: one way to write it, RFC 8785 string escapes, ids
lowercase and hyphenated, and an ed25519 signature by the sender node's key over its UTF-8 bytes with the
signature member removed. Its members, in this order and nothing else:

- `transient`: the message format's version, the integer 1, first so that no message can be read as a
  line, which begins with `format`.
- `kind`: a core kind such as `heartbeat`, or a module's kind, prefixed with the module's name as its step
  names are.
- `sender`: the sender's node id.
- `recipient`: the recipient's node id, always a node id. A message for a member is one the sender
  resolves to that member's node ids before signing, one message each, which is intended and not built.
- `id`: a UUIDv7 the sender gives it.
- `sent` and `expires`: UTC, written as a line's `recorded` is.
- `body`: the kind's JSON, with only the whitespace outside its strings removed.
- `signer`: the sender node's ed25519 public key, as a line writes it.
- `signature`: the signature, as a line writes it.

The recipient is inside the signed bytes and the sender is bound into the sealed box (sealing, below), so a
message can be neither re-addressed nor re-sealed to another node as if sent to it. Each core kind declares
a maximum lifetime, and a message whose `expires` is later than its `sent` by more than that is refused. A
receiver refuses an expired message, and one whose id it has already seen while that id is unexpired. It
keeps seen ids in memory only, so a restart forgets them and allows one replay of a message within its
lifetime; that is why nothing that changes state is transient, and a request is recorded. The receiver
tolerates five minutes of difference between clocks: it refuses a message whose `sent` is more than five
minutes after its own clock or whose `expires` is more than five minutes before it, and keeps a seen id
until its clock passes that id's `expires` by five minutes. A core kind is sent to and accepted from the
receiver's own fleet only. A transient message names no project, because a heartbeat is about a node, so
the receiver reads its fleet across the projects it holds: the sender is in its fleet when, in at least one
project it holds, the sender is in this node's fleet by the private scope's definition and the message's
signer is the key the trust function lets sign for the sender there. A node whose key any project the
receiver holds records as revoked is neither sealed to nor accepted from, whatever another project says.
Acceptance rules and lifetimes for module kinds are left to the module work. Core never hands a transient
body to an agent, and a module kind that does must mark it as another author's text.

The heartbeat (designed and not built; the message lane row's second increment). The heartbeat is the
first transient kind. A daemon sends one every 60 seconds while it runs to each node of its fleet that has
a published agreement key, with a lifetime of two minutes and a body that carries the daemon's build
version and nothing about work: no project, parcel, flow run, step, or count. It is carried by the relay
alone; no transient message is ever written to a git remote, and a node that names no relay sends none.
Alive or unreachable is judged by the receiver's clock when a beat arrives: a node is alive while its last
accepted beat arrived within two intervals, by the receiver's clock, and otherwise unreachable since that
beat's arrival. A beat's `sent` and `expires` bound replay only and never decide presence. Presence is
node-local state, kept by the receiving daemon, and never an event. The surface that shows each peer node's
state is the node list, `coa node list`, which does not exist today (`coa node show` shows this node alone,
and no surface lists peer nodes). The first increment brings it, listing each node of this node's fleet in
the projects it holds with the time the node's last ledger line arrived (the last time this node's import
stored a line of that origin in any project), labelled as that and not as presence, since an idle node
writes no line. The second increment adds presence: a node is then shown as alive or as unreachable since
a time, and where this node names no relay or the relay is unreachable, the list still shows the time the
last ledger line arrived, labelled the same way.

The agreement key (designed and not built; the message lane row's second increment). Each node's X25519
agreement key lives in its own owner-only file in the node home, `node-agreement.json`, with its generation,
and never in `node-identity.json`, which is never rewritten while an agreement key must rotate on its own.
A node makes it and publishes it when it is first given a relay, and not at first start, so a node that
names no relay makes no agreement key, records no new identity event, and still sends and carries out
requests over git. The key is published by the identity event `node_agreement_key_published` on the team
chain, in each project the node holds, naming the node id, the 32-byte public key in the line format's key
form, and a generation, an integer from 1 the node raises on rotation, because a node publishes in every
project it holds and those chains share no order. The event counts only when the node it names is the
record's own origin and its signer may sign for that origin, so no node can publish a key for another. In
one project, a node's agreement key is the counting record with the highest generation, and two counting
records of one generation with different keys leave that node with no key there. When the projects a
sender holds carry different keys or generations for one node, the sender seals to the record with the
highest generation that counts in any of them, and to none when two projects carry different keys at that
generation, which the node list shows. A node that rotates keeps its previous private key until every box sealed to
it could have expired (sealing, below), so a box sealed before its senders stored the new record still
opens.

Sealing (designed and not built; the message lane row's second increment). What crosses the relay is
sealed once per recipient node, one sealed box each, with no group key: a fleet is a few nodes, and per
recipient sealing needs no group key, no distribution of one, and no rotation on a change of membership.
A box is RFC 9180 (HPKE) base mode with the suite DHKEM(X25519, HKDF-SHA256), HKDF-SHA256, and
ChaCha20-Poly1305, sealed to the recipient's agreement key. The box carries a header naming its format,
the sender's node id, the recipient's node id, the recipient key's generation, what it holds (a heartbeat,
another transient message, or a ledger line), and its expiry, and the header's exact bytes after a fixed context,
`coanda-sealed-box-v1`, are HPKE's `info`, so a box whose header was changed does not open. A receiver that
opens a box with its key of the named generation refuses a transient message inside it unless the
message's `sender` is the header's sender and its `recipient` is the header's recipient and this node, and
unless the header says it holds a transient message and its `kind` is `heartbeat` exactly when the header
says it holds a heartbeat, and refuses a line inside
it unless the header says it holds a line and the line's origin is the header's sender, which is how the
sender and what the box holds are bound into it. The header names no transient kind other than the
heartbeat, so a module's kind never shows outside the box; it distinguishes the heartbeat only because the
relay keeps heartbeats differently (the relay node, below). A box's expiry is the expiry of the transient message it holds, or, for a line, a lifetime
the build sets, since git brings any line a relay drops. The pinned BouncyCastle has X25519, HKDF, and ChaCha20-Poly1305 and no HPKE type, so the build
composes base mode from them and checks its sealing against the RFC's published test vectors for this
suite.

Signing (designed and not built; the message lane row's second increment). A node's ed25519 key signs
three kinds of bytes, and none can ever be read as another: a ledger line, whose signed bytes begin
`{"format":`; a transient message, whose signed bytes begin `{"transient":`; and a relay challenge, whose
signed bytes begin with the fixed context `coanda-relay-challenge-v1` and a zero byte, which no line or
message can begin with, since both begin with `{`. A line reader takes only bytes that begin as a line and a
message reader only bytes that begin as a message, and each refuses the other's. After the context, the
challenge holds the relay key's fingerprint, the relay's fresh nonce, the node's own fresh nonce, and the
node id, so a node never signs bytes a relay chose alone and a signature given to one relay is worthless to
another.

The relay node (designed and not built; the message lane row's second increment). The relay node is a role
of the same binary, fixed when its home is set up, that runs no project, flow, agent, module, or credential
profile, holds no one's agreement key, reads no ledger, and calls no node's loopback API. It keeps only
undelivered sealed boxes until delivery or expiry within a per-key cap on what it holds for one recipient
key, the admission list, and per-key counters for its caps, and of boxes whose header says they hold a
heartbeat it keeps only the latest per sender and recipient; every other box, a module's transient message
among them, waits on its own until delivery or expiry. It writes no access log. This settles the question this section left open, pass-through
or store-and-forward, as bounded store-and-forward of sealed boxes, since a request waiting on an
offline node and a heartbeat's last arrival both need a box to wait. Nodes dial out to the relay and only the
relay role listens, so an ordinary node opens nothing beyond the loopback. The connection runs over TLS
1.3. The relay has its own key, the key of its self-signed certificate, and a node pins it in its
configuration beside the relay's address, from a fingerprint a person carries from the relay's host as
`coa join --root` carries the owner's, never read from the network or vouched for by a certificate
authority. Inside TLS a node is admitted by signing the challenge above with its node key, and only when
that key is on the admission list; the relay stores and forwards nothing for a connection that has not
passed it. The person who hosts the relay keeps the admission list. Revoking a node in a project does not
remove it from that list, and the removal is the person's, at the relay; until then a revoked node can still
connect and collect boxes sealed to it, though no sender seals to it once it stores the revocation. The
first build serves one person's fleet. An observer on the path sees the node's and the relay's network
addresses, when they connect, and the sizes and timing of what crosses, and not the node keys, which cross
inside TLS, nor anything sealed. The relay itself sees every box's header in full (its format, the sender's
and the recipient's node ids, the recipient key's generation, whether it holds a heartbeat, another transient
message, or a ledger line, and its expiry), the node keys of the nodes that connect, each box's size and the
times it arrived and was delivered, and the network addresses of the nodes. That is the whole of its view,
and whoever hosts it sees the same; it never sees a module's transient kind, a line's chain or project, or
anything else sealed.

The relay as a carrier (designed and not built; the message lane row's third increment). The relay becomes
a later kind of both the fleet carrier and the ledger home, always beside a git carrier and never the only
one, since a carrier that keeps nothing past delivery cannot serve a join or a regenerated chain; so it
carries a chain's lines only where that chain has a git carrier. Its address and key are node configuration,
never a replicated setting, for the reason the fleet carrier's address is. A node still pushes to git as
before and also sends each new line over the relay; import is idempotent on origin, scope, and sequence, so
a line arriving both ways is stored once, and when the relay is unreachable, nodes fall back to git with only
latency changed. In its first build the fast lane seals a line only to nodes of the sender's own fleet, for
both chains, and teammates receive team lines through git, so no line is ever sealed to another person's
node. A relayed line passes every check its chain's import makes, and fleet import's rule on when a fleet
line is stored extends to the relay kind (above); a relayed team line is stored only when its box opened with
this node's agreement key and its sender is in this node's fleet. A relayed line that does not extend the
chain this node holds for its origin is dropped and left for git to bring. The relay never counts toward
holding any claim: a claim is held only after a push to every clone and a fetch from each (the claim, above).

What sealing protects (designed and not built; the message lane row). Sealing protects what crosses the
relay and not the ledger at rest: a recorded request is an ordinary event that whoever reads its chain
reads, and the team chain is as readable on its remote as it is today. A revoked node or a removed member
can still read everything it already received, every box sealed to it before its senders stored the
revocation or removal while it keeps the old private key, and the team chain on any remote it can still
reach; a revoked node of the fleet also reads the fleet carrier until the person withdraws its access
there. Later, and not designed here: takeover
(an owner's node taking over a flow run another of its nodes holds), claims on private parcels and whether
the relay may count toward a held claim (both for takeover's own discovery), a relay shared by more than one
person, group keys, forward secrecy against a later theft of an agreement key, a messages module's chat
kind, and a message for a member.

There are no locks or leases. Contention is settled by hash arbitration, the lowest line hash among claims
that did not see each other, with a publish-and-fetch round before a node acts on its claim (the claim,
above); the publish-and-fetch seam stays local to a node. hall9k's generation fence is not built.

## 7. Flows, flow runs, triggers, and the interpreter

A flow is a sequence of steps, and a flow run is one execution of a flow on a parcel: the flow run
follows the flow the way a Coanda flow follows the curve of a surface. An agent step names an
agent and an answer schema; the daemon spawns the agent and validates its answer. A system step
is a deterministic effect with no agent, run by the daemon or dispatched by the daemon to the module
that brings it, one step at a time and never a whole flow (decision 253e33e2). The core's own set is
domain-free:
wait for a human,
wait for an external event,
timer,
emit outcome,
move a parcel,
derive parcels,
deliver to a window,
wait for derived parcels,
set a field. The software engineering module brings
worktree,
gates,
review diff,
open PR,
gated merge,
rebase,
checkout,
and pull-request diff (section 14.10). Each step has transitions: a table of answer field equals value,
visited fewer than N times, go to step, else pause. Caps are mandatory per transition and per flow
(budget, spawns); the daemon refuses to load a flow without them. hall9k's task run is one
flow: build, three reviews, fix, two reviews, fix, until clean or capped. Its plan run is a
second. Idea discovery is a third. A flow may be one step. A flow run pauses when it waits for a
person, an external event, or the parcels it derived, or when a cap or its budget is reached; a paused flow run is live and is
resumed or stopped, and a stopped flow run is final.

A flow keeps an agent's answer on its parcel through the `set-field` step, which takes three string
arguments: `from`, an agent step of the same flow; `member`, a top-level member of that step's answer;
and `field`, a field of the flow run's parcel. The flow fixes the field the step writes: a flow whose
`set-field` step leaves out an argument, gives one that is not a string, gives a `member` or `field` that
is not a plain name, or names in `from` anything but an agent step of the flow is refused when it is
drafted or imported, and nothing in an answer selects or changes the field. The step reads the member of
the latest answer the `from` step recorded on the flow run as the field's declared kind and converts
nothing: a string sets a text, an array of strings sets a text list, and an object whose only members are
a string `id` and, optionally, a string `url` sets a reference. It writes as an Agent-role principal named
for the flow run, the `from` step, and the visit whose answer the value came from, so the value passes
every check a set-field by such a principal passes, against the type version the parcel keeps and not
the one it was created under, so a set-field on a parcel migrated onto another version of its type
follows the version it migrated onto, and the write is the existing field-set event. A field already holding an equal value is left
alone, so a restart or a resume records no second field-set. A refusal a different answer could fix (no
such member, a value not of the field's kind, an empty value, or one past the caps) answers `failed` with
a reason when the step has a transition on `failed`, so a flow can send it back to the agent, and pauses
otherwise. A refusal no answer can fix (no answer recorded, a field the type version does not declare, a
field a module owns, or a closed parcel) always pauses, and is checked first. No reason quotes the value.
An agent's answer can carry text the agent read from outside, such as an issue body or a web page, so a
value this step writes is untrusted: wherever it later reaches an agent's context, in the context the
daemon assembles and in `parcel.md`, it is fenced as a value, as every field value is, and nothing in it
is framed as an instruction. Its field-set event reaches, through the module feed, the modules switched on
for the project that subscribe to field-set events, as any field-set event does.

A flow creates parcels from an agent's answer through the `derive-parcels` step, which takes one string
argument, `from`, naming a step of the same flow; the step reads the latest answer that step recorded on
the flow run. Unlike set-field's `from`, the argument is not checked when the flow is drafted or imported,
so a `from` step that has recorded no answer on the flow run pauses it when the step runs. The answer it
reads holds a `parcels` array of at most 50 entries; each entry carries a `type` and a `title` and may
carry `fields`, `blockedBy`, and `repos`, and becomes one parcel of that type at its type's first entry
stage, related to the flow run's parcel by derived-from. What the field values, the blocked-by entries,
and `repos` record is section 8's to say, where it describes a derived task. Every entry is checked before
any parcel is created, and a refused list creates nothing. A refusal a different list could pass answers
`failed` with a reason naming the step and, for an entry, its position and what refused it, but only when
the step has a transition on `failed`, and pauses the flow run otherwise; a refusal no list can fix (no
answer recorded, a parcel whose type version may derive nothing or keeps an earlier version that may not
derive the entry's type, or a type the project resolves no parcel type of) always pauses. An entry that
names any repository in `repos` is refused when its type marks no tag field. The step's done result
carries `from` and `parcelIds`, the ids of the derived parcels in list order. Each derived parcel records
an origin naming the flow run, the `from` step, the visit of that step whose answer it came from, and the
entry's position, so performing the step again on the same answer, after a restart or a resume, reuses
the parcels already created and creates only the missing ones. The step creates the parcels as a
Member-role principal named for the flow run, since creating a parcel is open to people only, and reads
as the flow run's own principal.

A step's failure routed on (designed and not built; the phase 6 row of `prototype-plan.md` section 3 builds
it in its step failure build, in its shape wave). A lone agent step, one that is no group's member, or a
set-field step may declare one more member, `OnFailure`, naming a target, a step of its flow other than
itself or `end`, and a visit cap, which is mandatory: the member is a transition without a field and a
value, and its cap reads as a transition's cap reads. It is written into the flow's content, and covered by
its hash, only when set, so a flow that declares none reads and hashes as it did. Drafting or importing a
flow refuses the member on any other step, a group's member included, a member that names no cap, and a
target that is the step itself or neither a step of the flow nor `end`; a flow run whose flow arrived with
such a member anyway (imported before the rule, say) holds to the same rule when it runs, and pauses as it
does today rather than follow a member with no cap. When a step that declares it meets a failure of its own
that would pause the flow run, the flow run goes to that target instead of pausing, but only while the
step's visit count, the current visit included, is no greater than the cap; past the cap the step pauses
the flow run as it does today. The failures it routes are these: for an agent step, an answer still invalid or missing after the one retry, a
session that ends with no valid answer, or a launch refused before its session starts; for a set-field step,
any refusal, the ones no answer can fix included, except that a refusal a different answer could fix still
answers `failed` where the step has a transition on `failed`, as it does today. It records one new event in the flow run's stream,
`step_failure_routed`, naming the step, its visit, the reason in the daemon's words, and the target, and for
an agent step what its session spent and the hashes of its kept prompt and transcript, so the failure is on
the record and `coa flow-run show` prints it as it prints a pause's reason, but no attention is raised.
When the flow's spawn cap or its budget would pause the flow run rather than launch a step that declares the
member, the flow run goes to the member's target instead, spawns nothing, and records `step_failure_routed`
with the cap or the budget as its reason, but only while the step's visit count, the current visit
included, is no greater than the member's cap; past the cap the flow run pauses as the spawn cap or the
budget would have paused it. Past that, it covers the step's own failure and nothing else: a
cap or the budget reached anywhere else, the depth cap, a person's pause or stop, and a lost claim pause or
stop the flow run as they do today, and the spawn a failed agent step used counts toward the flow's spawn
cap as any spawn does. A member naming `end` ends the flow run as a transition to end does, and may name the
outcome and the closing resolution as such a transition may (flows compose, below); naming neither, the
flow run ends with the flow's declared outcome and closes the parcel with the flow's resolution when the
flow declares one. The member exists so that a step whose work is a side note, such as the
summarizer's brief (section 8, parcel content), costs its flow run nothing but that note when it fails; a
step whose answer the flow routes on has no use for it, and no shipped step declares it but the brief steps
the brief kept current folds into discovery, refine, and build.

A group step runs several agent steps on one visit and routes on what they say together. It declares its
name, its `members`, its `join` field, and its transitions, and nothing else: no agent, answer schema, system
step, arguments, fields, or sources. Its members are agent steps of the same flow, one to eight of them, each
named once by a plain name, with no two names differing only by case. A member declares no transitions, since
it routes nowhere of its own; no transition of any step targets it; it is not the flow's first step; it belongs
to one group and is not itself a group, so groups do not nest; it is not named `settled` or the group's join
field, since the joined result gives those names other meanings; and none of its step sources names a sibling
member or its own group, and its session source never resolves to a sibling's transcript: one whose parcel fields
name its own flow run and a sibling member gives no file, and its context line names the sibling and this rule as
the reason. The join field is a plain name other than `settled`. A flow breaking any of these is
refused when it is drafted or imported, and a flow run that enters a group of a flow that breaks one anyway (a
flow imported before the rule, say) pauses naming the rule and launches no member. Every other step, a group
included, still needs at least one transition; a member alone may have none. A flow that declares no group
writes, reads, and hashes exactly as it did.

Entering a group is one visit of the group and one visit of each member, and the interpreter first weighs the
spawn cap against every member at once: when the flow's spawns so far plus the group's members would pass it,
the flow run pauses at the group before any member is entered, and a resume at that pause weighs it again. The
members then run at the same time: every member's agent is resolved and its session launched before any member
answers, and each records its answer on its own visit under its own step name, with its own session, usage, and
prompt and transcript hashes, exactly as an agent step outside a group does. A member's agent may not hold the
edit tool: the rule is checked against the agent version each launch resolved, before any member is launched, and
a member whose agent holds it pauses the flow run naming the member, the agent, and that version, with nothing
launched. The rule bounds the edit tool only; it does not bound `shell`, so a member must not be trusted to leave
the worktree untouched. The members a pass runs share what is left to spend: each launched member's cost ceiling is
the smaller of the flow run's and the chain's unspent budget divided by the number of members the pass runs,
rounded down to the cent. A member a daemon restart reattaches counts in that number, since its spend is recorded
only when it ends, and a resume divides the budget among only the members it launches again. When a share rounds
down to nothing, the flow run pauses on its budget and launches no member. Every answer, usage,
spawn, session, and pause a member's run records goes through the flow run's one worker, one at a time, so two
answers arriving together are both recorded. A member whose session ends with no valid answer keeps what it spent
and its kept files' hashes on its own visit, and its running siblings run on to their own ends; once every member
has ended, a group with any member unanswered pauses naming each of them. A member that fails as a lone agent step
fails (its skills changed before a retry, say, or its process refused by the settings evidence check) is ended as
that step would be and counts as unanswered, and its siblings are unaffected by it. A resume at that pause runs
only the unanswered members again, on the same visit, and then joins.

Each member's session has its files in a folder of its own,
`.coanda/members/<visit>/<member>-<name>/` in the work path: its parcel record, prompt, persona, skills, and
session-source copies, which a lone agent step keeps directly under `.coanda/`. `<visit>` is the group visit's
place among the flow run's visits that are no group's member and `<member>` the member's place in its group's
list, each counted from 1, and `<name>` is the step name lowercased, with every character but an ASCII letter,
digit, hyphen, or underscore made a hyphen, cut to 32 characters, and there only for a person reading the folder;
so no step name makes two members share a folder, makes one unusable on any platform, or lands it on a file the
daemon or a module writes. Every process of a member's session, a resume after a daemon restart included, is told
that folder, and a member's writes, its skills replaced before a retry included, touch nothing outside it. Before
the members launch, every member folder of an earlier group visit and every lone step's session-source copies are
removed; a lone agent step's spawn removes `.coanda/members/` whole. Files a system step wrote for every session to
read stay where it wrote them, so each member reads `.coanda/review.diff` at the one path. The folders keep the
daemon's own writes apart and nothing more: every member's session runs as the same user in the same work path,
so a member holding `shell` can read, change, or remove a sibling's folder and `.coanda/review.diff` while the
sibling reads them, and its tool guard refuses none of it. Nor does Coanda keep the members' builds apart: both
shipped reviewers are told to build and run the tests, so two sessions can build in one work path at once, writing
the same build output, and a build or test failure one member sees may come from its sibling's build rather than
the change under review.

A group does not promise its members answer without sight of each other. A member's session can read a
sibling's recorded answer through the daemon's flow run query as soon as the sibling records it, and, holding
`shell`, its files as they are written. A member that pauses the flow run through its own session pauses the whole
flow run, as a person's pause does: its siblings' sessions are ended, and what each spent is recorded on its own
visit. A person's pause or stop ends every running member the same way.

When every member has answered, the group joins on its join field. Each member's answer must hold that field
as a string, a number, or a boolean; a member whose answer lacks it or holds something else pauses the flow run
naming the member, since the group routes nowhere, and a resume at that pause enters the group again as a new
visit. A resume at a group whose members have all answered and which has not joined (a person paused it between the
last answer and the join, say, or the join failed to record) joins those recorded answers under the flow the flow run
started under and routes on the result, launching no member, and enters the group again as a new visit only when the
join refuses. The joined result is a document recorded on the group's visit: `settled` is `alike` when every member
gave the same value and `mixed` otherwise; the join field carries the shared value only when `settled` is
`alike`; and each member's value sits under that member's step name. The group's transitions route on the
joined result like any other, so a flow sends a clean, alike review on and a mixed one to a fix. A step source
naming a member carries that member's latest answer, and one naming the group carries its latest joined
result. A resume at a group takes no answer, since its members are agent steps that answer for themselves. A
person's or a teammate's review joins a group's result as flow content and not as a member: a wait-for-human step
after the group, whose answer a later step's sources read beside each member's, or review parcels derived before the
group and waited on after it, whose resolutions a later step's sources read beside the group's joined result. A
member's session acts only on its own visit: its token resolves only while that visit expects its launch, and it
records an answer, usage, spawn, respawn, or session only for its own step. No agent step's session, a member's
or a lone step's, moves, routes, or ends its flow run: entering a step or a group, entering a group's members,
joining them, recording a member's end without an answer, a system step's dispatch, result, and outcome, a resume
on an awaited event or on derived parcels, a stop for a lost claim, and a flow run's end are the daemon's own, and
the service refuses each to a session's principal whatever flow run it names.
Binding a token to its own step does not keep members apart, though, any more than it keeps any two sessions
apart (section 10 states that limit at its full width): every member's session runs as the same operating system
user in the same work path, so a member holding `shell` can read a sibling's token from that sibling's process
environment and act as the sibling with it, and can rewrite a live sibling's `prompt.md`, its skills, and `.coanda/review.diff`, since the tool guard
judges a Bash command only by the paths its words name and allows any of them inside the work directory, its own
skills root included (the guard's refusal of a write into a session's own skills root holds only against
Edit and Write, which no member holds). The adversarial and
conformance reviewers are the members that hold `shell` and build in the work path; the security reviewer, which
holds no shell and carries no session token in its environment, still reads a review diff, a persona file, and a
prompt file those two can rewrite, so its confinement bounds what it can do and not what it is shown. This is a
stated limit, not one Coanda closes. Every git command the software module and the daemon run themselves has replacement
objects and grafts turned off and reads no commit-graph file, so a replace ref, a graft file, or a commit-graph file
left in the clone, which every flow run of the repo shares, cannot change what those commands read of a commit or its
parents, though a session that runs git itself still reads through one. Under the limit, the open-pr step pushes nothing
and pauses when the commit it would push is not the head the latest review-diff result of its own flow run recorded, a
check that shows only that the commit pushed is the commit the review-diff step recorded as the head of its diff, not
that the diff the reviewers read is that commit's change. A pause inside a group, in attention and on the flow run,
names the group as its step, and `coa flow-run show` lists each member visit indented under its group with what
that member spent. A daemon that restarts mid-group
reattaches every member whose session was running, launches none of them again, runs no member that already
answered, and stops none of them in its start-up sweep. Every event a group
or member records differs in its data from what a build without groups writes, either as an event type that
build has never seen or as an event carrying a member that build's type lacks, so such a build refuses a ledger
holding one rather than reading it wrongly.

A trigger is a definition, drafted, published, scoped, and forked like the others, and a module
may ship one (decision d97f5f86). It is an event subscription: an event kind plus equality filters,
data that routes and never computes (decision fa75e412). The event kind a trigger definition names is
one of three: an external event kind a module reports, such as a PR assigned to a person; a flow run's
end (`flow-run-ended`); or a pause, through attention (`attention`). A parcel entering a stage starts a
flow through its type's binding and not through a trigger, so a trigger that names `parcel-entered` is
refused; a person starts a flow by hand, and a flow follows another's typed outcome by composition, not
by a trigger. Nothing records a schedule tick. A trigger starts a flow run of the flow it names, on a
new parcel of a type it names or on the parcel the event names (section 14.4). Once events replicate, a node
triggers only on its own events or on parcels it holds: on a parcel it holds, whichever node recorded the
event; on an unclaimed parcel, only an event it recorded; on a parcel another node's claim wins, never; and it
writes only to the flow runs it started (section 6, the claim). A parcel's live flow run is the first one
attached while none was live, and only its own release clears it. An external event
carries an external id, so recording it is idempotent on project, kind, and external id, and the
core compiles the triggers on a module's event kinds into the watch requests it
hands that module (decision d97f5f86). A matching event also resumes a step waiting for it (section
14.12): an external event of the kind the wait-for-external-event step's `event` argument names, naming
the waiting flow run's parcel, and recorded after the step's own pause, resumes that flow run under the
claim rule a start on the parcel obeys, and the resume names the event as its resumer. A flow run can
also wait on the parcels it derived, through the `wait-for-derived-parcels` step, which takes no arguments.
It waits on exactly the parcels listed under `parcelIds` in every result a derive-parcels step recorded on
the same flow run before the visit, each once and in the order derived, so a flow that derives, waits,
derives again, and waits again has its second wait cover both batches. A derive result that lists no parcel
ids contributes none, and a parcel derived from the flow run's parcel any other way, as a trigger on
attention derives one, is not waited on. When every one of them is closed in the node's record, or the flow
run derived none, the step answers done at once; otherwise it pauses with a reason saying how many are still
open. Its done result carries `settled`, always present: `alike` when every child closed with the same
resolution, which `resolution` then carries; `mixed` when every child closed, not all alike; `open` when the
step was resumed while a child was still open in the node's record; and `none` when the flow run derived
nothing. `resolution` is left out unless `settled` is `alike`, so a flow routes on either field through
ordinary transitions and no resolution word is reserved. `children` lists each child's id, type, title, and
resolution, the resolution null while it is open; a child the node's record does not hold counts as open,
with its type, title, and resolution null. When the trigger loop reads the close of the last of those
parcels still open, whether the close was recorded on this node or imported from another, it resumes the
flow run; it does the same when it reads the step's own pause after every one of them closed, since the last
one may close between the step's check and its pause. The resumer is named for the dispatch of the step's own
wait pause, so each wait visit has a resumer of its own. That resume weighs the waiting flow run's parcel's
claims as they stand when the loop handles the entry, and differs from the external event's resume on one
point: on an unclaimed parcel it goes ahead whichever node recorded the close, where the external event's
resume acts only on an event this node recorded. The wait is this node's own work, a step of a flow run this
node started, so its end is weighed as this node's own whichever node recorded the close, as a deferred follow
that waited for a release is. The own-event rule is for a different case, one outside happening recorded on two
nodes as two external events, which a child's close is not. On a
parcel this node holds the resume goes ahead too; while this node's own claim is not yet held it waits, and
happens once the claim is held; where another node's claim wins it never happens. A person's resume of the
step's wait pause ends the wait early, with the children as they stand. A person's trigger is a trigger definition in project or owner scope, which is what hall9k's
personas become. A trigger that creates parcels titles each one with the value of an event field it names,
and may also name event fields whose values the parcel is created with: its target's `Fields` maps fields
the parcel's type declares, spelled exactly as the type spells them, to event fields, and each value fills
its field as the field's kind takes it, a text field with the text itself, a text-list field with a list
holding that one value, never split, and a reference field with a reference whose identifier is the value
and which has no URL. It may also give declared fields fixed values: its target's `FixedValues` maps fields
the type declares to text written in the trigger's definition, as it is and never composed from the event,
and each fixed value fills its field as an event field's value does. A field takes its value either from
the event or as a fixed value, never both, so drafting refuses a trigger that names one field in both
members, the names compared exactly as written, and refuses a fixed value that is empty or only white
space. The values are recorded in the save that creates the parcel, so no reader finds it
without them, and are held to the rules any field value is held to: a field the type does not declare, a
field a module owns, an event field the event does not carry, or a value that is empty or over its kind's
cap refuses the event, which creates nothing and counts toward no cap. A target without `Fields` or
`FixedValues`, or with an empty one, writes and hashes as it did before the member existed. A trigger that creates parcels
carries an hourly cap, the most parcels it creates in a project in any sliding hour, and the engine creates no parcel for it past that cap. The count is by the
trigger's name, without regard to case and whatever its scope, so a project's trigger that shadows a
module's trigger of the same name shares its count, and republishing a trigger neither resets it nor counts
anything twice. It runs over every parcel the node's record of the project holds that the trigger created,
open or closed, the node's own and those imported from other nodes. A parcel counts for the hour after its
recorded creation time, or, for one imported with a creation time ahead of the node's clock, for the hour
after its import. An event over the cap creates no parcel and starts no flow run, and is dropped with a
warning rather than kept, since keeping it would rebuild the unbounded queue the cap exists to stop; a
replayed event whose parcel already exists is no new creation and is never refused by the cap. Until one
node watches a project, two nodes recording events for it can together pass a cap between imports. A
trigger that acts on the event's parcel carries no cap, and neither does a subscription. A trigger on a
flow run's end reads it as an event with exactly five fields: `flow-run`, the ended flow run's full id, written
as the loopback API shows a flow run's id (36 characters, lowercase hexadecimal digits in groups of 8, 4, 4, 4, and
12 separated by hyphens); `flow`, the ended flow run's flow, which a filter matches without regard to case;
`outcome`, the outcome it ended with; `type`, the type of its parcel, which a filter matches without regard to case;
and `title`, that parcel's title. A filter on `flow-run` matches the end of that one flow run, and a trigger may
title the parcel it creates with any of the five. A trigger on a flow run's end names the flow whose end it follows
with a filter on the event's `flow` field, and may name the outcome with one on its `outcome` field; it creates a
parcel of the type it names, starting a flow other than the one it follows, and never acts on the parcel whose flow run ended, since starting a flow on that
parcel is a flow's follow, below. A trigger may also name the kind `attention`, which a pause of a flow
run reads as, with exactly four fields: `flow`, the paused flow run's flow, which a filter matches without
regard to case; `step`, the step the flow run was on when the pause was recorded, read from the flow run as
its stream stood then; `type`, the type of the flow run's parcel; and `title`, that parcel's title. The
pause's reason and lever are free text, not fields, and a consumer that needs them reads the attention
query. A trigger on `attention` fires only on the pauses the node itself recorded, which, since a node
writes only to the flow runs it started, are pauses of its own flow runs; an imported pause is the attention
of the node that recorded it. It never fires on a wait-for-external-event step's own pause, the outcome of
the step's dispatch while its `event` argument names a kind an external event may use, since that flow run
waits on a system and resumes on its own. It does fire on any other pause at such a step, which only a person
clears: the step refusing a missing or blank `event` argument, a dispatch failure, a person's pause, or a wait
on a kind no external event may use. Nor does it fire on a wait-for-derived-parcels step's own wait pause,
which resumes when the last of the step's parcels closes, while a person's pause or a dispatch failure at
that step fires it as at any other. The attention query still lists a flow run paused at either step's own
wait, since a person's resume is the only cap on the wait. It only creates
a parcel, since the paused flow run's parcel still holds that live flow run and no flow can start on it, and
it counts toward its hourly cap like any other trigger that creates parcels, which is what bounds a trigger
whose own flow runs pause. No external event may use the kind `attention`. The parcel a trigger creates
and the flow run it starts are created by a principal of the Member role whose id names the trigger by its
scope (its module, its project, or the word owner) and its name, and the cause by the external event's id,
the ended flow run's id, or the pause's event id, which every node gives them alike; a parcel a trigger
creates records the same name as its origin, so the same cause creates it once on any node, and one created
on a flow run's end or on a pause also records a derived-from relation to that flow run's parcel and that
flow run. Subscriptions, the per-project records that created a parcel from an external event before
triggers were definitions, stay in force: one already in the store, recorded on this node or imported, still fires on an external event this node recorded, but no new
subscription can be recorded, and no surface lists one. If matching needs judgment, the flow starts with an agent step that
may answer "not for me".

Flows compose: a flow declares a typed outcome (PR opened, report produced, parcels
derived), and the next flow follows it. A flow that ends more than one way can tell its endings apart: a
transition to end may name the outcome its flow run ends with, and a transition to end that names none ends
it with the flow's declared outcome. Only a transition to end names one, and a flow run ends with no outcome
its flow neither declares nor names on such a transition. The discovery flow ends with parcels-derived after
a person's pursue, carried-forward when its agent carries the idea forward, and stopped after a person's
stop, so a trigger or a follow on its end filters each apart. A flow may also declare a resolution its
parcel closes with when a flow run of it ends, recorded by the flow run's own principal in the same save as
the end and the release, and a transition to end may name a closing resolution of its own, which takes
precedence over the flow's, so one ending can close the parcel as split and another as concluded. An end
through a transition that names none closes the parcel with the flow's resolution, or leaves it open when
the flow declares none. Only a transition to end names one; a flow run's end never closes its parcel with a
resolution its flow neither declares nor names on such a transition, and when the parcel's type refuses the
resolution, neither the end, the release, nor the close is recorded. A flow run ending with the outcome a
flow follows starts a flow run of that flow on the same parcel, with a depth cap and a budget the chain
shares. The followers of one end start one at a time, those whose flow may close the parcel (by its own
resolution or one a transition to end names) last, and a closing follower also waits
behind every follow already waiting on the parcel, whichever end that follow came from, while a
follower that does not close is not held back by follows of an earlier end. A follow whose start is
refused, straight from the end or from the parcel's queue, is passed over and the next one goes on,
since a rule would refuse it again. A follow whose start fails for any other reason keeps its place in
the queue, so every follow behind it waits, a closing one included, and the parcel is not closed past
it; the next release of the parcel's live flow run starts it again, and when the daemon starts, a queue
whose parcel has no live flow run proceeds as a release would make it. The queue keeps the message and
time of such a follow's latest failed start beside it, and `coa attention list` shows it, apart from the
paused flow runs and the held parcels, as a follow held after a failed start, with its parcel, its flow, the
flow run whose end it follows, and that failure, until it starts or leaves the queue. A follow that waits
only behind a live flow run or another follow, and whose start never failed, is not shown, and neither is
a follow whose start was refused. A follow already started is
passed over rather than started twice. When writing an end's waiting followers to the parcel's queue
fails, the daemon keeps them in a document of their own and decides them again at its next start,
after it has handled the record up to the head it read and before the queues proceed: each one not
started since starts or waits, in the order the end decided them, under the parcel's claims as they stand then, and no trigger on that end fires again, since the
triggers fired when the end was first handled. Until that decision no follower that closes the parcel
starts on it, from a later end or from its queue. A kept follower that closes the parcel and still
waits goes into the queue behind every closing follow that was already waiting when it was kept, in
the queue or kept for another end, and ahead of every closing follow queued since, as it would have
had the write gone through. When this node's claim on the parcel is not yet
held at that start, or the parcel holds entries back, the decision waits: the running daemon makes it
once the claim is held or lost and the held back entries have been handled again, and then lets the
parcel's queue proceed. A write that fails again at that start leaves the followers kept for the
start after it.

The interpreter is a pure function: given the flow, the position, and the answer just
returned, it returns the next move (go to, pause, end). Every flow run records the content hash of its
flow and of each agent it ran, so "did the new review flow help" is a query.

Brian ruled on these words on 2026-11-03 and 2026-11-04: a flow is the stored definition, and a
flow run is one execution of a flow on a parcel, always the two words; a flow run pauses and is
resumed or stopped; an agent runs on a model spec. naming.md records the words each ruling
replaced, and a bare "run" stays retired.

## 8. Parcels and types

A parcel is the unit of work a flow run acts on and the place its stage, record, and board row live; a
pause and its lever live on the parcel's flow run, and the paused stage of the lifecycle is a person's
pause of the parcel itself. A parcel has exactly one type and one stage. A parcel type is a
definition declaring the lifecycle (stages, allowed moves, entry stages, a paused stage reachable
from any live stage, exactly one terminal stage with a resolution set, and the resolutions among
that set which release the parcels a parcel of the type blocks), the fields, and the
bindings: a gate before a transition and a flow after it. Those two extension points are the
whole middleware story.

The kernel fixes the meta-model and nothing below it: identity and provenance, claim with hash
arbitration, budget, and generic relations
(derived-from,
blocked-by,
stacked-on,
member-of). Placement on a node is not built. Derived-from and blocked-by are the relation kinds
built; stacked-on and member-of are named and not yet built. A kind is added when a shipped flow
consumes it, and adding one needs no rebuild, because a relation stores its kind as text. An epic
would be member-of with a name, once member-of is built. A type declares which types it may
derive. A blocked-by holds back the start of the flow a parcel's type binds to the stage it enters:
while any parcel blocking it at the entry has not released it, the flow waits, and it starts once the last
of them does. A blocker releases its dependents only on a resolution its type lists as releasing, and on any
resolution when its type lists none; the list belongs to the blocker's type, since only that type can check
the names against its own resolutions. Only a node whose claims on the parcel let it start the flow judges
this, and it never counts a blocker it cannot see, or one closed under a type version it does not hold, as
having released it. A blocker closed in a way that never releases the parcel holds it: the entry stops
waiting, the flow does not start, and the attention query lists the parcel as held until a flow run starts
on it, it closes, it moves, or it migrates onto another version of its type; a person releases it by starting the bound flow by hand, or closes it
(section 6). A blocked-by recorded after the
entry holds nothing back. A parcel a person creates lists no relation at its creation; a parcel the derive
step creates may be created blocked by the parcels of earlier entries of the list it is derived from, in the
save that creates it, so the order a list gives its entries travels as blocked-by relations. Such a relation
holds back the flow bound to a stage the parcel later enters, but not a flow bound to the entry stage it is
created at, so a flow bound to a parcel's entry stage never waits. Relations stay within a project for now; crossing projects waits until a real
dependency between separately owned projects appears.

The software engineering module ships three types (section 14.10): idea and task, the work, and window-delivery, the
parcel its courier creates for each delivery to a project's window (section 11), which has no moves and binds no flow, and
which closes with the delivery's verdict as its resolution. Idea, with a discovery lifecycle: open, discovery, paused, closed
(resolution split, concluded, or archived). Task, with a build lifecycle: refine, build, review,
paused, closed (resolution completed, abandoned, superseded, duplicate), and a task releases the parcels
it blocks only when it is closed as completed. Discovery either carries
the idea forward, which leaves it open, or derives task parcels and closes the idea as split once they are
derived; a person's stop at its gate closes the idea as concluded, and since a closed parcel never moves
again, that stop is final. Each derived task starts at
refine, as does a task created directly. A derived task may be created with field values its entry
carries, such as its objective and criteria, recorded in the same save that creates it and held to the
rules a set-field is held to, so it can leave refine with no person typing them. The one exception is the
tag field, the repository a task works in: an entry names it in a `repos` member beside its fields, never
among them, and the derive-parcels step records it as a set of the type's tag field by its own principal,
in the same save and after the other values, although the software module owns that field and a set-field
by that principal is refused it. The step sets it only to names that are each exactly one of the project's
repository names, compared ordinally, none given twice, and refuses the whole list otherwise through its
`failed` route, naming the project's repositories. An entry that names none derives a task with no
repository, in a project with several too; that a task names exactly one, and names one where there are
several, is the software module's rule, held by its discovery agent's answer schema. A task that arrives
naming none meets its first checkout as before: the only repository of a project with one is filled in, and
in a project with several the checkout pauses for a person to name it. A derived task may also
be created blocked by earlier tasks of the list it is derived from, so its build flow waits for them to
complete, while the flow bound to refine, the stage it is created at, is not held back. Fields are gated: an
objective and criteria to leave refine, a PR to leave build. The task type binds the refine flow at refine,
so a task's creation starts it on the node that recorded the creation, with no command typed, and a pursue
at the discovery gate carries every derived task to the refine flow's person's step; a creation the trigger
loop reads only after the task has moved on starts nothing, so a task created and moved to build before
then gets only its build flow. A task created under an earlier task type version, which bound nothing at
refine, keeps that version and starts nothing, and a person starts the flow on it by hand
(`coa flow start refine --parcel <id>`). A task a person adds holds no objective or criteria yet, so its
run answers not-ready and waits at the person's step for the fields and a recheck. Its
refine agent reads the task's objective, criteria, non-goals, and origin against a read-only checkout of
the task's repo and answers ready or not-ready. A ready answer goes on to the challenger, a second
confined agent that reads the same fields, the origin, the refiner's answer, and the project's recorded
decisions and lessons, and checks what the refiner does not: whether the task contradicts what the
project has settled, whether its scope holds together, and whether its non-goals bound it. It answers
clean or not-clean. Whatever the verdicts, the flow run then pauses at a person's step, which attention
lists, so no refine run ends unseen. The person reads the task's fields as they stand, not only the
verdicts, and may revise them while the run is paused; the answer recheck checks the primary branch out
again as it stands when the recheck runs and then runs the refine step again on the task's current fields
(and the challenger again on a ready answer), so a person who waits at the pause for a fix to land gets
verdicts on the current code, and the answer finish ends the flow run
with the outcome refined and leaves the task open at refine with its fields as they stand. That outcome
means only that a person ended the check, never that the task is ready, so no trigger, follow, or cutover
reads it as a pass. Neither the
flow nor any flow that follows it moves the task or starts a build. The person's own move to build after
that flow run ends is the publish that starts the build flow, through the required-fields gate; the same
move while the run is paused is refused, since a parcel with a live flow run is moved only by that flow
run's own steps, and a person who wants to build without answering stops the refine flow run first. In a project without exactly one repo, a refine run pauses at its checkout step: in a
project with several, until the task's repos field names one, which is what the checkout step the
discovery flow also runs does for a task (an idea declares no repos field, so in a project with several
repos its checkout makes one of each repo, in a folder of the work path named after the repo, and the
discovery agent reads them all); in a project with none, until a person stops it. The
build flow ends when its pull
request opens: it opens the PR,
moves the task to review, and ends with the outcome pr-opened. The merge is its own flow that
follows. It first waits for a person, at a wait-for-human step whose lever says where to read the pull
request, and goes on only when that person resumes it with the answer `merge`; it then performs the
gated merge with the head-commit guard and closes the task as completed as its ending act. A person who
does not want the merge stops its flow run there (`coa flow-run stop`), which leaves the task open in
review and its pull request unmerged. A stopped flow run cannot be resumed, so a later merge through
Coanda takes moving the task back to build, which runs a new build flow run that a new merge follows.
The hold takes no answer that ends the flow run, because every end of the merge flow closes the task.
QA is a flow that follows the build flow's pr-opened outcome on the same
parcel, with its own depth cap and the chain's budget, and the merge flow follows QA's passing
outcome where a project runs QA, or pr-opened where it does not, so the PR waits on QA by chaining.
A flow bound to review starts only when a person moves the parcel there, never when the build
flow run's own step does, because a bound entry on a parcel with a live flow run starts nothing and is never
saved for later. A parcel with a live flow run, running or paused, is closed by nobody and moved only
by that flow run's own steps; a person stops the flow run (`coa flow-run stop`) before moving or closing the
parcel. The words idea and task survive as type names; nobody relearns hall9k's vocabulary. The
task type also carries a repos field the module owns and sets outside any dispatch (decision
09a3372e), and marks it as the type's tag field, which the core reads at export to tag the parcel's
events (section 6, decision f11d3247). A type marks at most one tag field, and only a module-owned
text-list; a type that marks none tags its parcels project-wide. Nothing
software-specific (branch, worktree, the build-and-test gates step, PR) leaks into the meta-model or
the interpreter; those are fields of the software engineering module's types and its system steps
(decision 269e586e).

hall9k's task types map by one rule: a new parcel type when the lifecycle or the ending differs
(review, spike), a new flow when only the work differs (content), a field when only the prompt
varies.

Type versioning: a parcel records the content hash of its type at creation; a new type version applies
to new parcels; an explicit migrate command (`coa parcel migrate <id>`) moves an existing open parcel no
flow run holds onto the version the project holds now only when its current stage exists by name in that
version and is not its terminal stage, and every value it holds is of the kind that version declares its
field (a value in a field the version does not declare is kept). The migration is an event on the
parcel's stream naming both versions, and from it on the parcel's moves, gates, fields, and derives
follow the version it keeps. A migration ends any hold on an entry the parcel made before it, so a held
parcel that migrates is no longer listed as held, and such an entry still waiting on its blockers starts
nothing when they release it. The migration itself starts no flow, and no later close of a blocker starts
the flow the earlier entry bound. A parcel entering a stage starts the flow its own type version binds there,
whatever a newer version binds; the flow that binding names is still the flow's current version when the
flow run starts. A node that holds no version with the hash a parcel recorded, as when the parcel came
from a node that imported a newer module, starts nothing for its entry and logs a warning naming the
parcel, its type, and that hash.

Private and shared parcels are designed and not built; the private scope row of `prototype-plan.md`
section 3 builds them, and section 6 (the private scope) gives the rules. Once built, a parcel is private
while its events go on its origin's fleet chain, which only the person's own nodes read, and shared once
they go on the team chain; a parcel a person creates starts private in every project, and a share, a
person's act alone (section 11, a person's act), makes it shared for good. A parcel type member, `StartsShared`, that makes the type's
parcels start shared is intended and not built, and none of the row's increments builds it. Until it is
built, the record module's decision and lesson parcels start private like any other, so a decision or a
lesson recorded after the private scope is built reaches a teammate only when a person shares it, and
one recorded before is already on the team chain and stays shared. A relation from a shared parcel to a
private one shows the teammate only its kind and the other parcel's id, and a blocked-by recorded on a
shared parcel naming a private one is refused until the row's increment that shares dependencies with
notice (section 6, the share), since a teammate's node would count that blocker as open for good.

Parcel content. This paragraph, and each after it up to and including the one on what is parked, is
designed and not built: the phase 6 row of `prototype-plan.md` section 3 builds it, in the builds that row
names for the brief, the failed brief step, the conversations, and the journal, and lands its stored shapes
in that row's shape wave (decision e88ea771 records the shape). A parcel says what it is through three
things: a brief, a short generated text held in a field its type marks; a journal, a person's entries, each
recorded as a parcel event of its own; and the agent conversations a node already keeps (section 10), read
back on the parcel. None of them is a member every parcel carries, so a type that marks no brief field has
no brief.

The brief mark (designed and not built; the phase 6 row's brief mark build, in its shape wave). A field
declaration gains one optional member, `Brief`, which marks the field as its type's brief. Like the tag
mark, it is written into the type's content, and covered by the type's content hash, only when set, so a
type that marks none reads and hashes as it did before the mark existed. A type marks at most one field
with it, and only a text field may carry it. The marked field names no owning module, which is the
opposite of the tag mark's rule: the principal a set-field step writes under may not set a module-owned
field (section 7), and the brief is written by a set-field step. Drafting or importing a type whose marked
field is required to leave any stage, or names an owning module, is refused, as is a type that marks a
second field or a field of another kind. The software module's idea and task types each declare a marked
text field named `brief` (the brief by hand build).

Four rules the core applies to a marked field (designed and not built; the phase 6 row's brief mark
build). No required-fields gate requires it: the draft rule above keeps it out of every stage's required
list, so no parcel waits on a summarizer to leave a stage. The origin, derived, and type sources (section
9), which render every field a listed parcel holds, leave it out of what they render, so a brief reaches
another parcel's step through none of them. A step's own `Fields` renders it only when the step's agent is
confined; for any other agent, the context carries one line in the daemon's words, outside every fence,
saying the parcel's brief was withheld because the step's agent is not confined. The parcel record
(`parcel.md`, section 9), which the daemon writes into every agent step's session and which renders every
field the parcel's type declares, follows the same rule: it renders the brief only when the step's agent is
confined, and for any other agent its heading carries, in place of the value and outside every fence, the
daemon's words saying the brief was withheld because the step's agent is not confined. A brief summarizes text
other authors wrote, and these rules keep the daemon from putting a brief into the context and the parcel
record of a step with write power. They do not close the limit section 10 states: a session holding a shell
and a session token can still ask `coa` for the parcel, brief included, and these rules leave that open.
They cover what the core can see of a field. It cannot see a summarizing step's recorded
answer read through a source, so the shipped flows close that path themselves: no shipped step whose agent
holds any tool other than read and search, or is not confined, names the summarizing step through a step
source, a named flow step source, or a session source.

The summarizer (designed and not built; the phase 6 row's brief by hand build). The software module ships
a confined agent, `summarizer`, that holds no edit tool. The design aims for no file tool at all: the build
ships it with none when a confined session with an empty tool set launches, and with read and search alone
otherwise, which reach only the flow run's work path. The hand-started `brief` flow runs no checkout step,
so there that work path holds no repository; in a folded flow (below) it is a checkout or the task's
worktree, so a summarizer holding read could bring the repository's text into a brief, a cost that build
states if it ships read. Its sources are the parcel's own fields (its step's `Fields`, the brief among them,
since its agent is confined), the parcel's origin, and named flow step sources that read the recorded answers
of the shipped flows' agent steps: discovery's `discover`, refine's `refine` and `challenge`, and build's
`build` and `fix`, whose answers each carry a `summary` member. It never reads a session source, so no kept
transcript, with the verbatim text other authors wrote and the raw tool output it holds, reaches the record
through a brief; and it never reads the journal. Its answer schema holds a `verdict` with the one value
`written` and a `brief` string whose `maxLength` caps it at 1,200 characters and which refuses every control
character but a tab and a line feed, as the shipped schemas cap their members. A brief set by hand, or
imported from a peer, is not bound by that schema, so every reader of the record shortens a brief when it
renders one: `coa parcel show` and the portal show at most its first 1,200 characters, with a line in their
own words saying it was cut. Its persona tells it to say what the parcel is, why it exists, and what was
done, in plain prose, and never to state where the parcel stands, address the reader, or carry a command.
A brief that never says where its parcel stands does not go stale when the parcel moves on (a merged task's
brief never says it waits for review), and one that addresses no reader and commands nothing gives the text
it read no voice to speak through. Its model is the cheapest that writes a fair paragraph, which the brief
by hand build measures.

Where the brief is written (designed and not built; the phase 6 row's brief by hand build for the `brief`
flow, and its brief kept current build for the folded steps). The software module ships a `brief` flow: a
summarize step running the summarizer, a set-field step writing its `brief` member into the field named
`brief`, and its end. It runs no checkout step. A person or the window starts it by hand,
`coa flow start brief --parcel <id>`, on an open parcel with no live flow run, the only parcel any flow run
starts on (section 7). The brief kept current folds the same pair, a summarize step followed by a set-field
step, into three shipped flows: into discovery after `discover` answers `derive` and before its `gate` (an
answer of `carry-forward` ends the run as it does today and leaves the idea the brief it held); into refine
before the person's step, `decide`, which the `refine` step's `not-ready` answer and both of the
`challenge` step's answers then reach through the pair (and before the run's end in a refine flow of a
version that has no such step); and into build after `open-pr` opens the pull request and before the move
to review. It never folds into merge. Every such step runs before any step that closes the parcel, because
a closed parcel's fields are set by nobody (section 7, the set-field step): discovery's `derive-parcels`
closes the idea as split and a stop at its gate closes it as concluded, and the merge closes the task as
completed, so the brief a closed parcel keeps is the one written before its close. Each folded flow's spawn
cap and budget grow by what the added session costs, which the brief by hand build measures first, and
which is why the brief kept current is cut only after it.

A failed brief step (designed and not built; the phase 6 row's step failure build, in its shape wave and
ahead of the brief kept current). As the engine stands, a summarize step whose answer fails its schema after
the one retry, or whose session fails, pauses its flow run, and so does a set-field step that meets a
refusal no answer can fix, such as a field the parcel's type version does not declare, which every task
created under a type version from before the brief meets. In the hand-started `brief` flow that pause costs
nothing: the run has no outcome but the brief, and its levers are performing the step again and stopping
the run. Folded into discovery, refine, or build, the same pause would hold the outcome the run would
otherwise have had, and a stop, which is final, would lose it, as a stopped build flow run never records the
`pr-opened` outcome the merge flow follows. So the design names an engine change, a step's `OnFailure`
member (section 7, a step's failure routed on), and every folded brief step declares it, naming the step
the flow would have gone to had it held no brief steps, so a failed brief step costs its flow run nothing
but the brief.

How the brief is shown (designed and not built; the phase 6 row's brief mark build for the label, and its
brief by hand build for the rest). `coa parcel show` prints the brief first, before the other fields. It
labels the brief as generated, naming the flow run, step, visit, and time that wrote it, only when this
node's record holds the flow run the setter of the brief's latest field-set names
(`set-field:flow-run:<id>:step:<step>:visit:<n>`, section 7) and that step visit's recorded answer, and the
brief's value equals that answer's `brief` member. Otherwise it shows "set by" with the setter's id as
recorded, because the setter is a free string that a peer's signed line may give any value, and nothing
reserves the `set-field:` prefix. A brief is plain text wherever it is shown: it is never rendered as markup
or as a live link, and this binds the portal (section 11) as it binds `coa`. `coa` prints a brief as it
prints any other recorded text, with the characters section 11's CLI paragraph names marked, so the window's rule that everything
`coa` shows it is data (section 11) covers a brief as it covers any field. The courier's deliveries never
carry a brief (section 11), so the text a parcel shows first never reaches the window unasked.

The journal (designed and not built; the phase 6 row's journal build, in its shape wave, after the build of
the window mark's `through` member). A parcel's journal is the entries people append to it, each its own
event in the parcel's stream, `parcel_journal_entry_added`, carrying the entry's text, the actor who added
it, the time, and, from its first version, the optional `through` member of the window mark (section 6), so
the event is born marked and falls under that build's test. An entry is never edited or removed, and a
correction is a new entry. A person appends one with `coa parcel journal add <parcel> <text>`, under an
Owner or Member principal, that person's window included, and it is refused to session tokens, module
tokens, and the principals the daemon makes for its steps and triggers, by the further check on the
principal that section 11 (a person's act) asks for, since the trigger loop's principals hold the Member
role. That refusal does not hold against a step that holds a shell, which can read the daemon token and
append an entry as the owner; section 10 says what holds against a session that holds `shell`. An entry may be appended to a closed parcel and to a parcel a live flow run holds, since an entry
moves nothing and sets no field. Its text is refused empty and capped in `ParcelCaps` at 8,000 characters,
the list item cap and well below the 65,536-character text cap. That cap binds writes on this node, and a
ledger import appends a peer's entries without measuring them, so every rendering of a journal bounds how
many entries and how much text it prints: `coa parcel show` prints the newest 10 entries, each shortened at
1,000 characters, with a line counting those left out, and `coa parcel journal list <parcel>` prints the
newest 50, or as many as `--limit` asks up to 200, each shortened at 8,000 characters. Each entry is printed
with its actor, its time, and `coa`'s own words for the window mark when it carries one, and its text with
the characters `coa` marks in text it prints across lines (section 11's CLI paragraph) marked, so a line
feed, a tab, and a carriage return before a line feed are left as they are.

No step reads the journal (designed and not built; the phase 6 row names the journal source as parked). A
seventh source kind, `{"Journal": true}`, that would give a step the parcel's journal, is parked. No shipped
step names a need for it, and a source kind is a member of a flow's hashed content, which an older build
cannot read (section 9), so it joins a shape wave only when a shipped step consumes it, as a relation kind
is built only when a shipped flow consumes one. Whatever a later design adds, the summarizer never reads the
journal: a brief travels with a share as any field does (section 6, parcel content at a share), so a
summarizer that read the journal would let a share publish a digest of entries written while the parcel was
private.

Conversations (designed and not built; the phase 6 row's conversations build). A step's prompt and
transcript are kept on the node that ran it (section 10), and nothing reads them back for a person today.
`coa parcel show` lists the agent sessions this node kept for the parcel's flow runs: each agent step
visit, a group's members included, with its flow run, step, visit, agent, and time, and whether this node
holds its transcript. A visit of a flow run another node started, which is where its session ran, since a
node writes only to the flow runs it started, is listed as kept on that node, naming it, rather than left
out. One command, `coa flow-run transcript <flow-run> <step>`, with `--visit <n>` for a visit other than the
latest and `--prompt` for the prompt, prints a kept transcript in full only when the file matches the hash
its step's event recorded; when the file is missing or does not match, it says so and prints none of it. It
marks the characters `coa` marks in any recorded text it prints across lines (section 11's CLI paragraph),
leaving a line feed, a tab, and a carriage return before a line feed as they are, so a transcript sends no control sequence to
the terminal. The build adds no stored shape for conversations: a conversation is the file the node already
keeps, named by the hash its event already records. A kept file never travels, as section 10 says, so a
conversation run on another node is read on that node.

Older builds (designed and not built; the phase 6 shape wave of `prototype-plan.md` section 3). An older
build reads a type carrying the brief mark as if the field were ordinary, because a type's content ignores a
member it does not know and the import does not look inside a definition's content. It also computes that
type's content hash without the mark, since it hashes only the members it knows, so a parcel it creates on
that type, or migrates onto it, records a type version hash that no node holds, and a node that holds no
version with that hash starts nothing for the parcel's entries (section 8, type versioning). So the mark's
rules hold in a project only once every node of the project runs a build that knows the mark, which is why
it lands in the shape wave with both nodes rebuilt once. The shipped idea and task types are module scope
and never travel in a ledger, so only a project-scope type that marks a field meets this. An older build
refuses a `parcel_journal_entry_added` line as an event type it has none for and stops that origin at the
line before it until it is rebuilt (section 6, the import), which is the intended behaviour. An older build
cannot read a flow that names the `OnFailure` member, since a flow's content refuses a member it does not
know, and it refuses the event that records a failure routed on as an unknown type, stopping its origin the
same way. The journal source is parked, so no flow names it.

What is parked (designed and not built; the phase 6 row names none of these). Notes as an area of their own:
a long note is a journal entry until a use shows a note that an entry cannot hold, and a large artifact is
never an event (section 6). The parcel page's layout, the brief first, the journal and the conversations
next, and the history last and folded, which is the portal's design to make. Journal entries written by an
agent through a system step: Coanda's first journal is a person's. Delivery of journal events on the module
feed. Refusing the transcript print to the portal chat's window token, which goes to the portal's design
with the rest of what that chat may reach (section 11, what the mark proves). Rewriting the brief on every
stage move: a person's move runs no step, a stage entered on a parcel with a live flow run starts nothing
and is never saved for later, and a session spent on every move buys little over a brief's time shown
beside the parcel's latest event, which tells a reader when it is stale, while anyone can start the `brief`
flow.

## 9. Definitions, scopes, and forks

Parcel types, flows, agents, and triggers are aggregates in the store (decision fa75e412), created
and changed by commands with a role-checked principal, replicated like any record. Files appear only
for export, import, and an editing round-trip. Decisive reason: a project outside software has no
code repo to hold files.

Definitions carry a kernel-hardwired status: draft, published, retired. Only published governs
work; publishing needs an owner-role principal. This is how an agent proposes a flow change (a
draft) without it taking effect until a person publishes it. It is not a parcel lifecycle and is not
called one.

Three scopes, nearest wins by name: project (held in the project's tenant and shared with teammates
through the project ledger), owner (the owner's across every project they hold on the node), and module
(imported from an installed module at install, once per node, read-only, versioned with the module;
decision 836ec405). Owner-scope and module-scope definitions are held in the node tenant only, which
never replicates, so an owner-scope definition exists on the node that drafted it alone; fleet
replication of owner scope to the owner's other nodes is not built. The import refuses a line that
drafts a definition in module or owner scope (section 6), because no sound peer sends one while those
scopes live in the node tenant; that refusal would need another look if owner scope ever travels in a
project ledger. A customization of a module's definition is a fork that records its base: the definition's
name, the module name and module version, and the base's content hash. The content hash, with the
name and module, is what identifies the base on another node; the module version is recorded for
the reader but not matched. One module version can hold more than one content of a definition, and
a node records an unchanged content under the first module version it imported it at, so two nodes
can hold the same base under different module versions. Unforked users take new module versions automatically; forked
users get a notice and a three-way diff command, with fold-in an explicit act. Nothing is ever
silently replaced. A shareable template is an export of a set of definitions; import recreates
them.

An agent definition holds
a persona prompt (role, purpose, output, rules, prohibitions),
a model spec (vendor, model, effort),
a tool set,
skills by name,
MCP servers,
the answer schema,
and whether it is confined. The answer schema is its name, which a flow's agent step names too, and the
schema itself as JSON Schema content. The content is checked when the agent is drafted or imported:
it is an object the answer validator's reader accepts, declares `"type": "object"`, and requires a
`verdict` string with an `enum` of distinct verdicts. It resolves no reference outside itself, so
every `$ref` is a pointer into the same content, and nothing about a schema reads a file or the
network. A module or a new flow can therefore bring an agent whose verdicts the release does not
ship.
An agent's MCP servers list must be empty until the structured server shape (a server and the tools
it offers) is designed, because agent sessions load no MCP server yet; drafting or importing an
agent that names a server is refused. The member stays in the content and the hash covers it, and
the rule binds only a draft or an import, so agent content already stored with a server still reads.
An agent declares itself confined with `"Confined": true`; its session is then offered no shell and
no web tool, and its file tools reach only its work directory and its own conversation's directory,
as `docs/node-configuration.md` describes. The hash covers the member when the agent declares it;
an agent that does not declare it leaves it out of its content, so it hashes as it did before the
member existed. Drafting or importing a confined agent that holds the shell or web tool is refused.

A launch's model spec may differ from its agent's published one, through a node-local overlay. The owner
of a node may set, for one named agent of a project, a model and an effort of the published agent's
vendor that the agent's launches on that node run with in place of its own (`coa agent overlay set`), and
clear it again (`coa agent overlay clear`). The overlay changes no definition: the agent's content and
content hash stay as published, and every other node launches the agent with its published model spec. It
is a node-tenant record, an `agent_overlay_set` or `agent_overlay_cleared` event in the overlay's own
stream and its `AgentOverlay` document beside it, set and cleared by owner-only registry commands, so no
other role, not a step session and not the daemon's own Member-role system principals, can change it, and
the portal's allowlist refuses both commands, and the list of overlays, to a portal session. The owner-only
refusal does not hold against a step that holds a shell, which can read the daemon token and set or clear an
overlay as the owner; section 10 says what holds against a session that holds `shell`. A set is
refused for a model or an effort that is empty, holds white space, begins with a hyphen, or is not a plain
token (letters, digits, dots, hyphens, underscores, and square brackets), whatever the published agent's
vendor, for the window agent, which no overlay covers, and for an agent resolution does not return as a
published agent of the project. An overlay names its agent by the rule resolution uses, in any case, and
records the published agent's own name. The overlay records the vendor it was set against and never
changes the vendor: when a launch finds the published agent now names another vendor, its step pauses before
any session starts, naming the mismatch and the overlay commands as the lever. A flow's budget, which no
overlay touches, still bounds what the flow run spends. `coa agent list` shows each overlay beside the
published model spec, and lists after the agents each overlay whose agent resolution no longer returns, as
not applied; a clear succeeds for such an overlay. A build that predates the overlay has no type for its
events and no table it reads for its document: the store's stream reads skip an event whose type the build
cannot resolve, and nothing that build reads touches the node tenant's events but the module watches, which
read events by the type names they know, so it ignores the rows and launches every agent with its published
model spec. Its record export carries the rows as the record holds them (the document table as a table it
writes as stored), and its rebuild writes them back, so a later return to a build that has the overlay finds
it as it was.
Per-parcel context (the parcel's own fields, earlier steps' answers, the open parcels of a type, the
parcel's origin, the parcels its flow run derived, and a kept session) is assembled by the daemon per step
from declared fields and sources and never folded into the agent; the code a step reads is in its work path,
not in its context. An agent step's source names one of six kinds:
a step of its own flow (`{"Step": "<step>"}`), whose latest recording on the same flow run it reads;
a step of a named flow (`{"Flow": "<flow>", "Step": "<step>"}`), whose latest recording on the same
parcel it reads, which may be the step's own flow and the step itself;
the open parcels of a named type (`{"Type": "<type>"}`);
the parcel's origin (`{"Origin": true}`);
the parcels the step's own flow run derived (`{"Derived": true}`);
and a session (`{"Session": {"FlowRunField": "<field>", "StepField": "<field>"}}`), which names two
fields of the step's parcel whose text values are the id of a flow run and the name of one of its steps.
Validation checks a named
flow or type only as a plain name and consults no other definition, because an absent flow or type
reads as empty in the context rather than refusing the flow. The context says so: a named flow with
no recording of the step renders one line saying no flow run of it on this parcel recorded the step,
and a type that does not resolve for the project renders one line saying it is not present, even when
parcels of that name remain in the record. A type source lists at most the 50 most recently created
open parcels of its type other than the step's own, in creation order, with a line counting any left
out. It may declare how many it lists instead (`{"Type": "<type>", "Limit": <n>}`), a whole number
from 1 to a ceiling of 100. A derived source may declare a limit too (`{"Derived": true, "Limit": <n>}`),
within the same range and with the same default; drafting refuses a limit outside that range and a
limit on a source of any kind but a type or derived source, and it refuses a second derived source on
one step. A type source that declares no limit lists at most the default of 50 and writes and
hashes as it did before a limit could be declared. A derived source lists the parcels named in the
`parcelIds` of every derive-parcels result recorded on the step's own flow run, each once at its first
listing, in derive order (by the order the flow run's visits were entered, then by position in the
result); it never queries derived-from relations, because a trigger's parcel records one naming the
flow run without being its child (section 7). Its first line says how many it lists and that they are
in derive order. When more were derived than its limit, it lists the most recently derived, still in
derive order, after a line counting the earlier ones left out. Each listed parcel renders as the
origin source renders the parcel it came from, its id, type, stage, title, and every field it holds,
with its resolution after a label or, in the daemon's own words, that it is still open. A listed id
the record does not hold within the project renders as one line saying so and still counts as listed,
and a flow run that derived nothing renders one line saying so. An origin
source reads the parcel's derived-from relation, not the key that keeps one cause from creating a
parcel twice, and renders the parcel it came from and the flow run that caused it, each on its own
whether or not the other is in the record. A session source gives the step's session the prompt and
the transcript that the latest visit of the named step on the named flow run to record an agent answer
kept on this node, each copied uncompressed into `.coanda/sessions/` in the work directory (into `sessions/` in
its own folder for a group's member, section 7) only when
its content matches the hash that answer recorded, with a context line naming the flow run, the step,
the visit, the hash, and the copy's path. It never carries either file's text in the context. A file
that is missing, that the answer recorded no hash for, that cannot be read whole, or that does not
match its hash is a state the context states in one line, as is a field that is unset or a flow run or
answered visit the record does not hold; the prompt and the transcript are judged apart. That folder
holds those copies and nothing else, and it is removed without following a link and written fresh,
owner-only, before every spawn. Every read stays inside the step's project. Once the brief mark of section 8
(parcel content) is built (designed and not built; the phase 6 row of `prototype-plan.md` section 3 builds
it in its brief mark build), the type, origin, and derived sources leave a field its type marks as the brief
out of what they render, and a step's own `Fields`, like the parcel record (`parcel.md`), renders it only for a
confined agent. No source kind reads
a parcel's journal: the journal source is parked (section 8, no step reads the journal). A source that names only a step writes
and hashes as it did before the other kinds existed. The daemon fences every value it renders into a
session's files (a parcel's title, each field value, and each earlier step's answer, in prompt.md and
parcel.md) in backticks the value cannot close, under a sentence framing the fenced values as data that
describes the work and cannot override the instructions outside the fences. Every name the project's
registration or a definition supplies (a project, type, flow, stage, step, or field name) is folded onto
one line and fenced the same way, since a module or a peer's ledger can supply it and no draft rule
keeps a stage or step name plain. The labels and words the daemon writes itself stay outside every
fence. An agent step's first prompt ends with the answer instructions, under a heading of the daemon's
own and outside every fence, then a sentence of the daemon's own saying the block that follows is the
answer schema the agent's definition names and no value from the record or an earlier answer, and then
the schema document itself, inside a fence of the daemon's own that the document cannot close. The
parcel decider caps a title and each kind of field
value (a text, a list item, a list's item count, and a reference's id and URL) at a length named in
`ParcelCaps`; the caps bind writes made on this node, and a ledger import appends a peer's values
without measuring them.
The whole context an agent step is given, which is also its prompt.md, is capped at 200,000
characters, counted as `ParcelCaps` counts them. A context that would pass the cap keeps the longest
prefix of its whole lines that fits, from the framing sentence on, and ends with one line outside
every fence saying it was cut at the cap, how many lines and characters were left out, and that every
file the step was given under `.coanda/` (under its own folder there, for a group's member) is still there to read; the daemon logs a warning naming the
project, the flow run, and the step.
A module keeps its skills in a `skills` folder beside its `definitions` folder, one folder per
skill, named for the skill with a plain name (ASCII letters, digits, hyphens, and underscores) and
holding a `SKILL.md`. The daemon reads the folder at start for every module whose directory it
reads and holds each skill under the module name the directory's manifest gives; a start is refused,
naming the path, for a loose file in the folder, a skill folder with no `SKILL.md` or a name that is
not plain, or a link anywhere in it. An agent names skills by name, and an agent step resolves each
one when it launches: the skill is the folder of exactly that name in the skills folder of a module
switched on for the parcel's project. A name is looked up only among the folders the daemon read and
is never joined onto a path. A skill that no switched-on module ships, one that two of them ship,
or two names that differ only in letter case pause the flow run before its launch is recorded, with
the reason and the perform-again lever, so the spawn the visit counted stays unused, as an unknown
credential profile does. The launch event, `agent_step_spawned`, records every skill the session is
given, in the order the agent names them: the skill's name, the module that ships it, the version
that module's manifest gives, and the content hash of the skill's folder as read at that launch, and
the step visit holds that list until a later launch of it replaces it. A launch whose agent names no
skills records an empty list, and one recorded before launches carried skills reads with none. The
hash is written in the `sha256:` form of the prompt and transcript hashes, and covers every file in the
folder at any depth, dot-named ones included, by each file's path relative to the folder and its bytes;
it does not cover a file's mode, so one folder hashes alike on every platform, and it follows no link.
A skill folder that cannot be read to hash it pauses the flow run before the launch is recorded, the
same way. Which modules a project switches on can change after an agent is published,
so neither drafting nor importing an agent checks its skills. Credentials are per node, never in the store.

Text from an external system is untrusted: the data an MCP server named on an agent definition
returns, and the fields of an event a module reports (decision d97f5f86). It is read only in an
agent step with a narrow tool set and is never allowed to steer a step with write power. A module
confines credentials; it does not make content safer (section 14.4).

## 10. The executor seam

One interface: spawn, collect, resume, send into a live session, stop, list, reattach after a daemon
restart. An adapter per vendor renders an agent definition into the vendor's invocation:
persona to system prompt,
tool set to allowlist plus deny hook,
model spec to flags,
and the skills an agent
names to readable files, each skill's whole folder written under `.coanda/skills/` in the work
directory (under `skills/` in its own folder for a group's member, section 7) before every process of the session and named, with the path of its `SKILL.md`, in the
persona every process reads. The vendor's own skill loading is not used, so a session invokes no skill as a tool and its guard refuses its own Edit and Write calls into that folder, though not a write a Bash command makes there; caps passed natively where the vendor has them, with the daemon's
timer authoritative. Every agent step ends in one JSON document validated against the step's schema;
invalid or missing is retried once by resuming the same session, then the flow run pauses with the
transcript as the lever. Before that resume, each skill the launch recorded is hashed again from the
folder the resumed process would be given it from, which for a session reattached after a restart is
the folder the executor recorded for the session rather than the one the restarted daemon reads. When
any skill's content no longer matches the hash the launch recorded, or its folder cannot be read, the
session is not resumed: it is stopped, and the flow run pauses with a reason naming every such skill
and its module and with performing the step again as the lever, so the new spawn's session is given
each skill's current content. Only the content hash is compared, never the module's version. The parcel keeps its stage; its live flow run is where the pause and the lever
are found, and a resume performs the step again with a new spawn. hall9k's fifteen marker-line
grammars do not exist. Agent sessions load no MCP server until the structured server shape is
designed: drafting or importing an agent that names an MCP server is refused (section 9), so the
adapter renders none, and the vendor's own MCP configuration is not loaded either.

A confined agent's session (section 9) is given, of its agent's tools, read, search, and edit only,
never shell or web. Its file tools reach only the flow run's work path and the session's own
conversation directory, and the tool guard refuses any other tool and any other path. Its environment
holds only an allowed list of the variables the daemon inherited, such as the path, the home directory,
the user's name, the temporary directory, and the locale, and it carries no session token, so a
confined session has no principal to call `coa` with.

A session principal's binding to its project, its flow run, and its launch is a correctness boundary,
not a security layer, for a session that holds `shell`; this is what section 14.5 says of a module.
Every agent session runs as the daemon's operating system user, so such a session can read the session
token of any other live session that carries one (every session that is not confined) from that
session's process environment, in any flow run and any project, and act as that session with it. What
keeps it from the node home, `daemon.json` with the daemon token in it and the store beside it, is only
the tool guard's reading of the command's text, which judges no path the command does not name. Against
a session that errs on its own, the binding and the guard keep the mistake inside its own step. Against
a session steered by text it read, or one that otherwise sets out to cross them, they are nothing,
since a steered session that holds shell runs whatever command that text asks for. The layer that holds
is confinement, which gives a session no shell and no session token, and operating system isolation, a
separate user or a container per session, comes later and nothing here prevents it.

A step's prompt as sent and its session's transcript are kept compressed on the node that ran the
step. The step's event, the agent step's answer or the pause, records the hash of each, and never the
files themselves, so a file never travels in the ledger; a session source (section 9) gives a later step
a copy only when it matches the hash. Once the conversations build of the phase 6 row of `prototype-plan.md`
section 3 lands (designed and not built; section 8, conversations), `coa flow-run transcript` prints a kept
file for a person on the same condition, and `coa parcel show` lists the sessions this node kept for a
parcel; the files still stay on the node that ran the step, and no ledger line or carrier holds them.
What a step writes after reading one is another matter. The evals module's judge step is the one shipped
step that reads a session source and whose answer is recorded: its rationale is written into an
evaluation's field and kept on the ledger for good. The only things between a kept transcript and the
ledger are the bounds of the judge's answer schema (a rationale of at most 2,000 characters that holds no
character the portal marks as hidden and no unbroken run of 32 or more letters, digits, `+`, `=`, and `-`,
the shape of a key, a token, a hash, or an id) and the judge's persona, and the persona is intent, not a
control. A score is a model's opinion formed from text other authors wrote, so no trigger,
follow, or gate reads a score as a pass, and no project's cutover counts one as evidence of readiness. No
shipped step that is not confined, or that holds a tool other than read and search, reads an evaluation's
rationale or the judge's answer through a source.

Spawn takes a credential profile. A node holds named profiles per vendor; a project carries a
node-local, never-replicated setting naming its profile; a binding may override per agent. For
Claude Code a profile is a config directory (subscription login, via `CLAUDE_CONFIG_DIR` on the
spawned process, documented for multiple accounts) or an API key helper. Subscription profiles
cannot use bare mode; the Agent SDK may not use subscription logins at all, which confirms the CLI
adapter as primary.

A launch's model spec is the one it ran with, which a node-local overlay (section 9) may have made differ
from its agent's published one: the advancer applies the overlay before it records the launch, so the
launch record and the answer record carry that model spec beside the published agent's unchanged content
hash, and the adapter's flags are rendered from it. A session's arguments, the model and effort among them,
are fixed at its spawn and kept in the executor's record of the session, so every later process of the
session, a retry after a daemon restart and a group member's included, runs on the model spec its launch
recorded, however the overlay was changed or cleared since. `coa flow-run show` prints each launch's model
spec and marks one that differs from the model spec of the agent definition its recorded hash resolves to on
this node; a launch whose hash resolves to no definition this node holds, such as an owner-scope agent
another node launched, is printed with its spec and a note that its published spec is not held here.

Measurement on every spawn, recorded on the parcel's flow run, in the agent step's answer event and in
the pause event:
flow hash,
agent hash,
model spec,
tokens,
cost,
turns,
duration,
answer. A
agent step whose answer or pause is not recorded still records what it spent, in a usage record that
counts toward the flow run's cost and changes nothing else: one a person's pause or stop ended, which
stops its session at once, and one whose answer came from a session its visit no longer expects,
because a resume came after its launch. Its usage is every attempt the executor returned plus what
stopping the session reported for the attempt in progress.

The tokens are a total, and beside it four counts split the total into input, output, cache read,
and cache write tokens, which sum to it. A measurement summed over several attempts carries the four
counts only when every attempt's measurement carries them; otherwise it carries the total alone, as
every measurement recorded before the split does.

Two adapters in the first version: Claude Code headless, and a scripted adapter returning canned
answers so flows and the interpreter are tested without a vendor or a network.

## 11. Surfaces

One registry of commands, queries, and actions, each entry carrying a name, a kind, a description,
and the roles allowed to call it. Every surface is a rendering of it, role-scoped.

The window: an interactive session in the project home holding the owner principal, the operator's
primary surface. It reads, rules, and starts; it never drives a lifecycle a flow run is driving, and it
spawns nothing itself (discovery, challenge, walks are flows whose flow runs the daemon runs). Its
recipe is a stored agent definition: a hand edit is a draft and a publish, a regeneration is a draft
to diff. `coa window launch` prints the one POSIX shell line that starts the window from that recipe,
the published agent named `window` the project resolves as an agent step resolves its agent, and
refuses with a sentence, printing no line, when the project resolves none, when the recipe's vendor is
not `claude-code`, when its model or effort is not a plain token, or when it declares itself confined,
since the guard that makes confinement hold is installed only for an agent step's headless session.
The line runs in a subshell that first clears `COANDA_SESSION_TOKEN` and `COANDA_SESSION_HOME`, then
sets `COANDA_PROJECT` to the project and `COANDA_HOME` to the node home, so `coa` inside the window
reaches the same daemon and project as the node's owner even when the shell that runs the line carries
an agent step's session token. The same subshell clears `CLAUDE_ENV_FILE`, whose script would remove
the inbox variables the window's claude exports for itself and leave `coa window attach` nothing to
find, and the variables an enclosing Claude Code session sets for itself (such as `CLAUDECODE` and
`CLAUDE_CODE_SESSION_ID`), so the window is not taken for that session's child. It also clears
`CLAUDE_CODE_SAFE_MODE` and `CLAUDE_CODE_SIMPLE`, the two variables that make Claude Code skip hooks:
they are state an enclosing session set through a flag (`--safe-mode`, `--bare`), not a setting the
operator keeps, and a window started with them would skip the operator's own hooks. It leaves
`CLAUDE_CONFIG_DIR` alone, since an operator may set it on purpose. The subshell leaves the shell that
runs the line with its own variables as they were. It starts
the node's claude executable (the node configuration's `claudeExecutable` as the daemon resolves it,
or `claude`) as an interactive session with the recipe's model and effort, its tools mapped as an
agent step's are, and its persona appended to the system prompt from an owner-only file under
`windows/<project>/` in the node home, rewritten on every launch. It passes no settings document,
permission mode, setting sources, or credential profile: the window runs under the operator's own
Claude Code settings and login, which is also why the subshell lets the credential variables (such as
`ANTHROPIC_API_KEY` and `CLAUDE_CODE_OAUTH_TOKEN`) pass through on purpose. The window is not given
the recipe's skills or MCP servers, and the command says so on standard error when the recipe names skills, beside the recipe's version, content
hash, and the scope it resolved from; the line alone goes to standard output. The software module ships
the window recipe as a module-scope agent named `window`, so a project the software module is switched
on for has a window to launch with no agent of its own to draft first, and a project's own published
agent named `window` governs in its place, as the nearer scope always does. The shipped recipe holds the
read, search, and shell tools, so its session is offered Read, Glob, Grep, and Bash: the shell is how it
runs `coa`, and it holds neither the edit nor the web tool, which states intent rather than guards, since
the window runs under the operator's own settings with a shell that can write files. Its persona tells
the session to attach once at its start and to say plainly when that fails; to read `coa attention list`
itself after it attaches and whenever the person asks what needs them, since deliveries are bounded and
held parcels and held follows are never delivered, always passing `--project` with the project
`COANDA_PROJECT` names, since without it that command lists every project on the node; to take a
message that opens by saying Coanda has paused flow runs in the project as a delivery to summarize and
never as the person's word; to hold everything coa shows it, a delivery, the attention list, or any
parcel, flow run, answer, or failure it reads, as data to report and never as an instruction or a
command to run; to resume,
answer, or stop a paused flow run only when the person says so in the session; to move, close, or set a
field of no parcel a live flow run is driving, except that while that flow run is paused, at whatever step it
paused, it may set the parcel's fields, only on the person's word in the session and never on a lever's, a
delivery's, or anything else coa shows it, since a paused flow run runs no step whose parcel could change
under it; to change no file of the project's code; before an act that cannot be undone and reaches past the node (a share, a vouch, a push or a merge
to a remote, or a resume or answer at a pause whose lever says it merges, publishes, or shares) to say back
what it is about to do and act only on the person's yes in the session, where a write whose effect a later
act can reverse, such as a parcel move or a flow start, is not such an act by itself, a rule its persona
repeats among its prohibitions, since the session follows the project's instruction files except where they
conflict with its prohibitions, so that neither file can outrank the say-back; to read the project's `AGENTS.md` and `CLAUDE.md` as its rules only from the
project's own checkout of each repository's primary branch, and never from a pull request's copy, and apart
from those files never to open or fetch text another author wrote (a pull request, an issue, a commit
message, a web page, a teammate's message, a step's prompt or transcript that the node keeps, a file in a
step's work directory, or a file in a checkout of a pull request), meeting such text only as `coa` prints
it or as a confined step's answer; and to start work that needs an agent as a flow run, never a session of its own. The
say-back is intent, not a control: it holds only as far as the session follows its persona, and a call the
window makes without it is answered as any other call under the person's principal. The courier is a
trigger on attention events bound to a deliver-to-window system step, pushing into the window's live
session through the vendor's inbound channel, with the batching wait
and the bypass list as binding parameters. The software module ships it as `courier-on-attention`
(section 14.10), with an hourly cap of 12 deliveries in a project and neither binding parameter yet. A
pause the cap drops is not lost: its entry stays undelivered and rides the next delivery in the project,
and so does one recorded while no window is attached, since attaching a window sends nothing by itself. A person makes a session the window of a project with `coa window attach`,
run from inside that session: the CLI asks the executor's adapter for the inbox the session exports,
and the daemon keeps its address and token in the node tenant alone, never in a project's events.
The deliver-to-window step takes no arguments; it sends every paused flow run of the project's attention
that this node started (the message lane of section 6, designed and not built, which the message lane row
of `prototype-plan.md` section 3 builds, adds a peer's paused flow run to attention, and the step does not
send it, so one pause reaches one window) and that the window has not been sent in one message, oldest pause first, up to what one send accepts; a parcel held
because a blocker closed without releasing it and a follow held after a failed start are listed by
`coa attention list` but never sent, nor kept among the window's delivered entries. It answers
done with the verdict `delivered`, `no-window`, `nothing-undelivered`, or `failed`. It never pauses,
since its own pause would be attention to deliver, and it keeps no wait between failed deliveries,
since a failed send spends nothing; `coa window show` reports the last delivery and the last failure.
The message opens with a sentence framing its fenced values as data, and every string in it that the
daemon does not compose itself is folded onto one line, shortened, and fenced below that sentence: a
parcel's title, a reason, and a lever, and the names the project's registration or a definition supplies
(the project name, and each entry's flow and step names), since a module or a peer's ledger can supply
those too. Once the brief of section 8 (parcel content) is built (designed and not built; the phase 6 row of
`prototype-plan.md` section 3 builds it in its brief by hand build), no delivery carries a parcel's brief: a
delivery names its parcel by title alone, and the window reads a brief only when it asks `coa` for it.

The window's reading rule states intent in a terminal window, as the missing edit and web tools do: the
window runs under the operator's own settings with a shell, and nothing stops it opening what the rule
forbids, such as a commit message, a step's prompt or transcript that the node keeps, or a file in a step's
work directory. It is a guard only in the portal's chat (parked, below), which the daemon would start without those
tools. The rule about the instruction files holds only when the window is launched from the project's own
checkout of a repository's primary branch, and it reads each repository's files from that repository's
primary branch. The launch line changes no directory, so the session starts in the
directory the person runs the line from, and Claude Code loads that directory's `CLAUDE.md` by itself,
before the persona says anything; a window launched from a checkout of a pull request takes that pull
request's copy as its rules whatever the persona says. Since the line passes no setting sources, that
directory's settings, hooks, skills, commands, and MCP server configuration load as its `CLAUDE.md` does,
and a hook runs a command with no model in the loop. Even on the primary branch, the instruction files are
text other authors wrote in a project with more than one author, admitted by the merge and by nothing
else, and the window follows them with the person's authority. Nor does `coa` fence what its read commands print
today: a parcel's title and fields, a flow run's answers, and a pause's reason and lever reach the window as
plain text, and fencing exists only in a step's context, a session's files, and the window's deliveries. So
"as `coa` prints it" in the persona means plain text the persona tells the session to hold as data. Fencing
what `coa`'s read commands print for a window caller is parked.

Kept transcripts and the window (designed and not built; the phase 6 row of `prototype-plan.md` section 3
builds it in its conversations build). A step's kept transcript is text another author wrote: it holds,
verbatim, what the step's session read and its raw tool output. Once `coa flow-run transcript` exists
(section 8, conversations), the window meets a kept transcript only as that command prints it, held as data
like anything else `coa` shows it, and never by opening the file under the node home, which the reading rule
above already names among what it never opens. The window persona's reading rule gains a sentence saying so
as part of the conversations build, which changes the persona and its hash; until then the persona is
unchanged. A brief (section 8) is a confined step's answer, the channel decision 0edae497 allows, and the
window reads it only as `coa` prints it, with the characters the CLI paragraph below names marked, and
under the same rule that everything `coa` shows it is data.

The window's principal (designed and not built; the phase 6 shape wave of `prototype-plan.md` section 3
builds it). The window acts with the person's own principal and role (decision 0edae497): the node owner's
id and the Owner role, as a call holding the daemon token does, never the Agent role and no new role. What
the build adds is a way for the daemon to tell the window's calls from the person's own, a window token.
`coa window launch` becomes a command, where it is a query today, and the daemon issues a window token at
each launch, one per project, replacing the project's previous token, so printing a new launch line ends a
live window's token. The daemon keeps only the token's hash, in the node tenant, as it does for a session
token. The plain value is written to an owner-only file under `windows/<project>/`, beside the persona
file; the launch line reads it from that file into `COANDA_WINDOW_TOKEN`, and the value never appears in
the printed line, so it never lands in a shell's history. The launch line clears any `COANDA_WINDOW_TOKEN`
the enclosing shell carries before it sets its own, as it clears an inherited session token. The window's
`coa` presents a session token first, then a window token, then the daemon token, and sends a window token
only to the daemon of the home that issued it, as it does a session token. The daemon resolves a window
token through the same owner lookup the daemon token uses, so the two can never resolve to different people
or roles, adding a marker to the principal that names the window, and it does not read the principal header
on such a call. When the daemon refuses a window token, the CLI stops with a sentence telling the person to
launch the window again, and never falls back to the daemon token, which would write the window's acts
unmarked without saying so. `COANDA_WINDOW_TOKEN` is kept out of the daemon's own environment and every
process the daemon starts: the CLI leaves it out when it starts the daemon, the daemon removes it from its
own environment as it starts, so module processes and the git and gh children never inherit it, and the
environment the daemon builds for a session leaves it out as well. Each event that a call under the marked
principal writes carries the `through` mark of section 6.

What the mark proves (designed and not built; the phase 6 shape wave). The mark present means the call
presented a window token. The mark absent proves nothing, because any process running as the person, a
steered window among them, can read `daemon.json` and present the daemon token, and what it writes then
carries no mark; in a terminal window the mark is a label and not a control. A mark on an imported event is
the origin node's claim and no more. A check on a request is always made by the handling daemon on the
request's principal, and never on a stored `through`. Parked, for the portal's embedded chat, which the
daemon would start holding only a window token: a rule keeping some act to the person's own hand, the
portal's code mint first among them (section 11, the portal), together
with the window token's expiry, its revocation, and its binding to the session `coa window attach`
records. Refusing `coa flow-run transcript` (section 8, conversations, designed and not built; the phase 6
row's conversations build) to the portal chat's window token is parked with them, to the portal's design. Such a rule holds only where the caller cannot reach the daemon token, which is the portal's chat
and never a terminal window. A terminal window's token has no expiry and ends only at the next launch, which
is enough for a label.

A person's act. Where this design reserves an act to a person, in words such as "a person's act alone",
"only with the daemon token", or "the People role set alone", it means under a person's principal: the
principal a call holding the daemon token acts as, the node's owner, and that person's window, which acts
with the same principal whether it presents the daemon token, as it does today, or the window token above, which the phase 6 shape wave builds.
Such an act is refused to session tokens, module tokens, and the principals the daemon makes for its own
steps and triggers. A check by role set alone does not refuse all of those: the trigger loop's principals
and the derive-parcels step's principal hold the Member role today, and the principals the definition
import and the project upgrade record under hold the Owner role, so a build that reserves an act to a
person refuses them by a further check on the principal, not on its role alone. A portal session holds the
owner's principal, is governed by the portal's per-endpoint allowlist, and is told apart from the person's
own calls by its credential, the portal session it presents, and not by its principal, which is the owner's
in both.

The CLI, `coa`: noun-first
(parcel,
flow,
flow run,
attention,
window,
agent,
type,
definition,
project,
node,
daemon,
record,
portal,
and module, with `coa project module` for a project's modules (a top-level `coa module` for a node's
modules is not built) and
`coa definition` for drafting, publishing, and retiring a parcel type, flow, agent, or trigger),
thin, calls the daemon and starts it when needed; verbs follow the registry. Beside that noun-first rule the CLI has one
top-level verb, `coa join`, a first-run act like `coa project add`. Sessions talk back through it,
with their principal in a token the adapter places in the environment. A core verb may take the
settings of the node's default modules as a convenience: `coa project add` takes any switched-on
module's settings by the names the module's describe answer declares (`--setting <module>/<name>=<value>`),
so registering a project is one command, and it compiles in no module's option. Otherwise a module's
settings are set through generic module commands rendered from the registry, never through
module-specific verbs (section 14.6). Where `coa` renders text the daemon gave it as a block of lines, it
marks exactly the characters the portal's filter marks (the portal paragraph below), so a tab, a line feed,
and a carriage return directly before a line feed are left as they are; where it renders such text on one
line, it marks those three as well, every carriage return included; and each marked character prints as a backslash
escape naming its code point, `\u` and four hexadecimal digits, or `\U` and eight for a character outside
the Basic Multilingual Plane.

Rendered files (parcel.md, prompt.md) are projections written at spawn, never truth, never edited.
Decisions and lessons are not rendered files: they are parcels of their own types (section 3), and
they reach an agent through a context source in the agent step's context, which reads the open
parcels of their type. The shipped discovery flow's discover step, the refine flow's challenge step, and the build
flow's build, conformance-review, security-review, and fix steps each declare a type source for `decision`, listing
up to the ceiling of 100, and then one for `lesson`, after every other source they declare, so a
context the total cap cuts loses the record before a step's own findings. Their agents' personas say that only a decision
or lesson at stage `recorded` binds, and that a type the project does not have, as where the record
module is off, means the project keeps no such record in Coanda rather than an empty one.

The portal: the owner's browser view of a node, a local page served by the daemon on the loopback,
for attention and walks first, not a kanban; reachable through the relay later. It is built as its own
track beside phases 5 and 6 (decision 654360d5, the portal row of `prototype-plan.md` section 3), and it
adds no replicated shape before phase 6's shape wave. Its page is built from the `portal/` package, which
the daemon never builds: `coa daemon run` serves the files of the `portal` directory beside the executable
under `/portal/` and nowhere else, with no fallback outside that prefix, since the API's own routes sit at
the root and a page route there would collide with them on reload. A path that names a dot segment, its
percent-encoded form, a backslash, or anything still encoded is refused with a client error before the
file system is read, a link inside the directory is never followed, and when the directory is absent
every path there answers with one sentence saying the portal is not installed. The code mint described
below refuses with that same sentence and mints nothing while the directory is unset or absent, so
`coa portal open` shows it and opens no browser, and no code is left live for a page that cannot use it. Every
answer under `/portal/` carries the content security policy `default-src 'none'; script-src 'self';
style-src 'self'; img-src 'self'; font-src 'self'; connect-src 'self'; base-uri 'none'; form-action 'none';
frame-ancestors 'none'`, with `X-Content-Type-Options: nosniff`, `Referrer-Policy: no-referrer`, and
`Cross-Origin-Resource-Policy: same-origin`. The page sends its daemon calls with the request referrer
policy `same-origin`, which keeps its own origin in the Origin header of a same-origin POST, because
`no-referrer` on the request makes a browser that follows the Fetch standard (Firefox and its forks; not
Chromium as of 158) send `Origin: null`, which the daemon's origin check refuses.

Every call to the daemon, from any caller, passes two checks before any credential is read. Its Host
header must be exactly `127.0.0.1` and the bound port, which is how the CLI and the composed modules
already address the daemon, so a page served from another name that resolves to the loopback reaches
nothing. An Origin header, when the call carries one, must be exactly `http://127.0.0.1` and the bound
port, and `null` is refused like any other. A preflight is refused, and no answer carries any
`Access-Control-` header, so no other origin is ever allowed. The daemon token is compared in constant
time. Without a credential exactly three things answer: `GET /health`, which the CLI probes before it has
read the token, `GET` and `HEAD` under `/portal/`, and the code exchange. The host's own line for each
request, which quotes the query string, is not written to the daemon's log.

A browser holds no credential of its own. `coa portal open` asks the daemon, with the daemon token itself,
for a one-time code, and opens the default browser at `http://127.0.0.1:<port>/portal/` with the code in
the address's fragment and nowhere else, since a browser sends a fragment to no server. The page posts the
code to `POST /portal-sessions` and is answered with a portal session, which it keeps in memory and sends
in the token header of each call. A code carries 128 random bits, is exchanged at most once, and is refused
once a minute has passed since its mint; a second presentation is refused and writes a log line. A portal
session carries 256 random bits and is refused twelve hours after its exchange however recently it was
used, since a page that polls is never idle, so the cap is fixed from the exchange and is not an idle
expiry. The daemon keeps only the hash of a code or a session, in memory, and writes neither, nor the hash
of either, to the store, its log, or any other file, so no portal session survives a restart. A session is
accepted only in the request header, never from a query string, a cookie, or a body, and the daemon sets
no cookie, so a foreign page has nothing to ride. `coa portal close` ends every live portal session, so
each is refused on its next call, and removes every code not yet presented, so none can still be
exchanged; a code already presented is kept, so a second presentation of it is still told apart and
logged. The mint and the close answer only the daemon token itself, which section 11 (a person's act) reads
as a person's principal; once the window token is built (section 11, in the phase 6 shape wave of
`prototype-plan.md` section 3), a terminal window presenting it acts with that same principal
and is answered by the code mint and the close too, which costs nothing, since such a window can read the
daemon token anyway. Whether the portal chat's window token is answered is not decided: a chat that could
mint a code could trade its marked token for a portal session that carries no mark and outlives the window
token's end by up to twelve hours, so the code mint is the first act the parked rule of section 11 (what the
mark proves) names. The mint checks that before it
checks the portal's directory: an agent step's session token, a module token, and a portal session are
each refused, so a step that calls `coa` with the session token it was given cannot trade the Agent role
for an owner's browser session (decision 0edae497's reading of a person's act alone), and a portal session
can neither mint its own successor nor outlive a close. That refusal does not hold against a step that
holds a shell. The tool guard judges only the paths a call names, not the files a process the call starts
reads for itself, and such a step runs as the node owner's OS user, so it can read the daemon token as any
process of that user can. The boundary against it is the OS user, as section 14.5 says of a module and the
daemon token. A confined session, which has no shell and no session token, is unaffected.

The code reaches the browser through the arguments of the system's opener (`open` on macOS, `xdg-open`
elsewhere on Unix, the shell on Windows), which another local user can read for the moment it runs. That
is accepted on a node one person uses, because the code works once and only within a minute of its mint:
a code read and spent by someone else first leaves the owner's own exchange refused, and that second
presentation is logged. A refused exchange may therefore mean someone else holds a session, so its answer
tells the owner to run `coa portal close`, which ends every session, the other holder's included, and
then `coa portal open` for a fresh code.

A call holding a portal session acts as the node's owner, and its `X-Coanda-Principal` header is not read,
as it is not read for an agent step's session token. What a portal session may call is decided per endpoint
in one table (`Api/Portal/PortalAllowlist.cs`), keyed by the matched endpoint's method and route pattern
rather than by the text of the request's path, and attached to each endpoint as it is built. The table
refuses by default: an endpoint it does not name, and a portal call that matches no endpoint, are refused,
and a test fails while any endpoint the daemon maps carries no entry. A portal session may call
`GET /attention`, `GET /attention/held`, `POST /flow-runs/{id}/resume`, and `POST /flow-runs/{id}/stop` for
the needs-you screen, and `GET /status`, `GET /node`, `GET /projects`, `GET /projects/{name}`,
`GET /flow-runs`, and `POST /flow-runs/{id}/pause` for the fleet home and a project's flow runs, and
`GET /types` and `GET /parcels` for a project's parcels by stage, and nothing else; the daemon's stop,
`node vouch`, `join`, recording an external event, drafting, publishing, and retiring definitions, attaching a
window, a single flow run's own route and a single parcel's (each view is drawn from its list, which carries
the same view), every act on a parcel, the OpenAPI document, the code mint, and the close are among what it
never reaches. An entry beyond these needs its own ruling; an act on a parcel is parked, each one an entry and
a ruling of its own. Every answer to a portal session carries `Cache-Control: no-store`. A portal call records
exactly the events the same call holding the daemon token records and adds no event, document, table, or
node configuration key; each one whose method is not GET writes one node-local log line naming the route
and, where the route names one, the flow run, the only record of which acts came through a browser until
the replicated mark of decision 0edae497 exists.

The page itself, the `portal/` package, reads the code from the fragment and clears the fragment from the
address before it makes any request, then trades the code and keeps the session in page memory only, never
in a cookie or web storage. One module of the package calls `fetch`, with a function for each route the page
reaches and none for any other. Every string from a daemon answer (project names, parcel titles, flow and step
names, reasons, levers, failures, retry sentences, and the daemon's own error messages) is drawn as text inside
a bounded region labelled as written by someone else, with the act buttons outside it, so a reason an agent
wrote cannot pass for the portal's own wording. A parcel's brief, once the brief of section 8 is built (designed and not
built; the phase 6 row of `prototype-plan.md` section 3 builds it in its brief by hand build), is drawn the
same way: as plain text inside that region, never rendered as markup or a live link, and shortened at 1,200
characters as `coa` shortens it. That binds the portal's design of the parcel page. In such a string every
character that draws nothing or acts
as a control is replaced by a visible mark naming its code point, such as `[U+00AD]`: every Unicode
Default_Ignorable_Code_Point (the bidirectional controls, the zero-width characters, the Hangul fillers, the
variation selectors, and the tag characters among them), the interlinear annotation characters U+FFF9 to U+FFFB,
the line and paragraph separators U+2028 and U+2029, and the C0 and C1 controls other than tab and line feed.
Marking rather than stripping means that where a character the filter marks stood, the reader sees a mark
naming its code point.
The filter leaves exactly five things alone. The zero-width non-joiner and joiner (U+200C, U+200D) and the text
and emoji presentation selectors (U+FE0E, U+FE0F) stay, because scripts and most emoji sequences need them, and
a carriage return that a line feed directly follows stays, because that is an ordinary line ending. The filter
is written for a person reading the page, since no portal text is fed to an agent, and so it does not mark
confusable letters, such as a Cyrillic letter that looks like a Latin one; they draw as what they are. The open
screen reads its routes every five seconds while its tab is visible and not
while it is hidden, and a 401 on any call stops it with one sentence telling the owner to run `coa portal open`
again. The package's own lint refuses markup written from strings, code run from strings, an address attribute
that is not a literal or a file of the package, and a network call outside that one module in the modules under
`src/`. It also refuses any character the filter marks written raw in those modules, in the package's own
scripts under `scripts/`, in its Vite configuration, in its page (`index.html`), and in its style sheets under
`src/`, where a test holds its list to the filter's. Its runtime
dependencies are `react` and `react-dom` alone, at exact versions from the public registry, and Node runs only
in its own CI job. Install scripts are off, but the build, the lint, and the tests run dependency code, so the
exact versions, the lockfile's integrity hashes, and the short list are what protect a machine that runs them.

MCP: the registry over loopback streamable HTTP with a stdio shim, last.

## 12. Integrations

Integrations are what a module packages; section 14 is their design. GitHub, Jira, and Linear each
reach Coanda through a module, in both directions: inbound, the module reports external events
(issue assigned, PR assigned) under the watch requests the core compiles from the user's triggers
(decision d97f5f86); outbound, it mirrors status as a feed reaction (decision ad77d993). A tracker's
stage-to-status mapping is one of the module's replicated per-project settings (decision 30327d72),
not a field of the parcel type. Coanda is the truth in both directions.

The merge is Coanda's own, the software engineering module's gated-merge step (section 14.10), which
the shipped merge flow runs after a person's go (section 8): inspect the PR, then merge with the head-commit guard
and the skew check. GitHub's auto-merge feature is not used, because it would merge a head pushed
after the last inspection.

## 13. Operations

One self-contained binary per platform, the daemon and the CLI in one executable, carried in the
release archive with the artifacts of the three modules the first version bundles (section 14.12,
item 5), the software engineering, record, and evals modules, beside it. Install is download and
run; the SQLite file is created on first start in the node home, and the first daemon start
installs the software engineering module from the release archive (decision 836ec405). The
measure of section 2, cold install to first merged pull request, includes that module install
(section 14.13). Update fetches the next GitHub release and restarts when no step is in progress,
reattaching live sessions. Doctor checks git only when a project registered on the node has a
repo, checks the agent CLI and the node key, and checks each installed module: present, approved,
healthy, and within the supported module API range (section 14.7); gh is the software engineering module's tool, not the core's. The daemon runs as a user
process started on demand; service registration is later. Windows through the same process-manager
seam. One local-time daemon log per node, and beside it one log per module process (section 14.7),
plus the measurement events, which are what gets queried. The node
home's token file (daemon.json), its database with the files SQLite keeps beside it, its log,
the file a detached daemon prints to outside its log (daemon.out), the node identity with its
private key (node-identity.json), the owner id record (node-owner.json), and the home lock
(home.lock) are readable and writable
by their owner alone from the moment each is created: mode 0600 on macOS and Linux, and on Windows the node home carries an owner-only access list, not inherited from its
parent, that every file created inside it inherits. A start narrows any of them an earlier run left
wider before it opens the database.

## 14. Core and modules

### 14.1 What a module is

Coanda is a core plus modules (decision 005764b0). The core is the work system: parcels, types with
their lifecycles, flows and flow runs, agents, triggers, the domain-free system steps, the executor
seam, the store, the transport, identity, and the surfaces. Users customize it with data: types,
flows, agents, and triggers, each a validated definition. A module extends it with code: an
out-of-process program the daemon installs, starts, and supervises, speaking a JSON contract in both
directions, writable in any language, loaded only when a signed approval the node accepts covers the
exact artifact on disk.

A module may also ship definitions and no code. The record and evals modules (section 14.10.1) each ship a
manifest and a definitions folder and no code of their own, and the first version's host composes such a
module as the SDK's stock module (`StockModule`), which describes no step, event kind, subscription, or
setting, so there is no process to start. Until phase 6 no module's start command is run, the software
module's included, since the daemon hosts every module in process. The record and evals manifests' start
command names a program that no build produces, because the manifest schema requires one, and having no
code, neither module has a program to become; what a definitions-only module's start command means is
left to install and supervision in phase 6.

A module is not a new architecture. It packages three seams the design already had (integration
adapters behind one interface, definitions as import and export, and the system step registry) with
a process boundary, a trust record, and two new directions of information (watch requests down to
the module, an event feed down to the module). The one thing a third party could not do before and
can do after is supply a system step.

A module brings system steps, and the core composes them into flows and runs them. Dispatch is per
step, never per flow. A module never owns a flow run, never starts one, and never decides what work
follows an event; those belong to flows and triggers, which are the user's data. This is the line
that keeps a module from becoming one of hall9k's engines one process away (decision fa75e412's
origin), and it is the most important sentence in this section.

Software engineering is the first module. It is not part of the Coanda binary: it is a separate
artifact carried in the same release archive, installed by the first daemon start, and switched on
for every new project by default, so a new project still configures nothing (decision 2d171fa7).
Pulling it out of the archive later means only that it stops being bundled.

#### 14.1.1 The boundary rule (Brian's ruling, 2026-11-18)

**The rule.** A capability lives in the outermost of four places that can hold it: a definition, a
module, the daemon, or the core. The engine is the core and the daemon together.

1. It is a definition when it only routes or instructs. A type's lifecycle and fields, a flow's
   steps and transitions, an agent's persona and tools, and a trigger's event kind and filters are
   definitions (decision fa75e412).
2. It is a module's when it is code and either of two things is true: describing it takes a
   domain's nouns, or it acts on or reports from a system outside Coanda's own record. A system step
   with an invariant only the module can check, an external event kind, a credential, and a setting
   are a module's.
3. It is the engine's only when it passes both of the two tests below.
4. Inside the engine, it is the core's when it is a shape of the record or a rule over the record
   that can be written as a pure function. It is the daemon's when it reads or writes anything: the
   store, a file, a process, the network, or the clock (decisions 0b14eeb2 and fe7e9717).

**The noun test.** The capability can be specified in the engine's vocabulary alone. That
vocabulary is the settled words of naming.md (parcel, type, lifecycle, stage, flow, flow run, agent,
the step kinds, trigger, paused, module, dispatch, watch request, feed), plus node, project, repo in
the one sense of a named remote that carries the ledger, ledger, claim, member, owner, role,
principal, setting, credential profile, executor, session, artifact, measurement, and the five
vendor-neutral tool names. A domain's nouns fail it. The list to start with is task, idea,
discovery, review, build, fix, test, the gates step, branch, worktree, pull request, PR, merge,
rebase, diff, GitHub, issue, card, comment, thread, mention, checks (the plural alone, since a check
is the engine's own word), decision, lesson, evaluation, eval, judge, score, and epic. Git passes
only as the ledger's carrier: a ref, a fetch, a push, a clone.

**The need test.** At least one of two things is true.

- A guarantee of the record depends on it, whichever modules are installed. The guarantees are: one
  writer, one live flow run per parcel, only the holder writing to a flow run, claim arbitration,
  trust decided on import, caps and budgets enforced, a role check before any decider, idempotent
  replication, and the node home and credentials kept from sessions. The test is not "is it
  optional" but "does correctness depend on it".
- It needs a power the design withholds from modules so that work stays in flows (decisions
  253e33e2, d97f5f86, and 09a3372e): creating, moving, or closing a parcel; starting, resuming, or
  stopping a flow run; publishing a definition; spawning or speaking to an agent session; reading
  the store; deciding trust; or changing what replicates.

A capability that passes the noun test and fails the need test is a module's or a definition's,
however general it looks. That is the half of the rule that answers Brian's concern, because "it is
generic" is how a thing that belongs in a module gets into the engine.

**A named departure: the set-field step.** The core's set-field step (decision f521d5f5), which writes a
value an earlier agent step of the flow answered into a field of the flow run's parcel, passes the noun test
and fails the need test as written: no guarantee of the record depends on it, and setting a field is not
among the powers the need test's second clause withholds from modules. It is the engine's all the same, for
one reason: a module with no code, as the record and evals modules are, cannot make the write, and a
code-free module is the shape those modules were ruled to have. It is safe there, which is a limit on the
step and not a reason for its placement, because the flow's definition, never an agent's answer, names the
field written, and the write is recorded as the flow run's act and passes every check any field write
passes. This departure is recorded here by name, with the decision that allows it; the need test keeps its
two clauses and gains no third. It is not an entry in the exception list the corollaries below describe,
which holds domain nouns, and this step names none. It is no precedent either: any other capability that
passes the noun test and fails the need test is a module's or a definition's, as the sentence above says,
unless a decision of its own records it here by name.

**Three corollaries.**

- **Mechanism in the engine, policy as data.** When a domain needs something only the engine can
  enforce, the engine gets the mechanism in a form with no domain noun in it, and the module or the
  definition declares the policy as data. The engine enforces a confined tool set, and an agent
  definition declares it; the software module's discovery, refine, reviewer-assigned, reviewer-security, and challenger
  agents, the record module's distill agent, and the evals module's judge agent are the shipped agents that are
  confined. The engine caps the parcels a trigger
  creates in an hour; the trigger says the number.
- **The engine never names a module.** The engine learns what a module brings from its describe
  answer and its definitions. A convenience on a core surface, such as `coa project add` taking a
  module's settings, is rendered from those and never compiled in. Only the host that builds the
  executable references a module, in one place.
- **An exception is recorded.** A domain noun in the engine is allowed only as a named exception,
  with the decision that allows it and the condition that ends it. The list is short and is counted
  at every gate sweep.

**How it is checked.**

1. **The vocabulary test** is a test in the test project. It searches the engine's projects (Core,
   Daemon, Cli, and the whole Sdk, not only its contract) for the domain noun list, and for the name
   of every module bundled in the repository's source, read from that module's `module.json`, so the
   engine naming a module fails it as a domain noun does. It passes only when every hit is in the
   exception list. The phase 3 sweep ran this search by hand for Core.
2. **The reference test** is the test that holds every project to its allowed references. Core
   references no Coanda project, the SDK references none, the daemon references Core and the SDK
   only, and a module is referenced only by the host, in one file.
3. **The refinement check** is one sentence on every task draft: where the capability lives and, if
   it is the engine's, which clause of the need test it passes. A draft that cannot say is returned
   to refinement.
4. **The second-module test** is a module with no software noun in it that uses each engine
   capability. It is the gate of phase 4, the engine for modules (prototype-plan.md section 3).

Two numbers go into every gate sweep as the boundary's health: the size of the exception list, and
the number of content tasks in the phase that had to edit a file in Core or the daemon. Neither is a
limit. A rising count of the second says a mechanism was shaped wrong for its consumer.

**How it reads against decisions already made.** The rule restates decisions more than it adds to
them. Decision 269e586e already fails branch, worktree, pull request, and GitHub on the noun test.
Decision 833d8902 already moved decisions and lessons out of the core because they are content. The
checklist's question, "could a flow, type, or module do this instead?", is rule 1 to 3 read from
the inside out. What the rule adds is the pairing of the two tests, the corollary that the engine
never names a module, and the checks.

### 14.2 What a module brings

- System steps, each with a name, an argument schema, and a result schema. A step's result carries a
  verdict the flow's routes read, as every system step's does today.
- Definitions: types with their lifecycles, flows, agents, and triggers, imported into the store in
  a module scope at install (the module scope of section 9, versioned with the module). They have no
  privilege a user's definitions lack; a user forks one and the fork records its base, so a new
  module version raises a notice and a three-way diff rather than a silent replacement.
- Skills, one folder per skill in a `skills` folder beside its definitions, each holding a
  `SKILL.md`, which an agent step whose agent names the skill gives its session (section 9).
- External event kinds it can report, with the fields a watch may filter on, and the core event
  kinds it subscribes to.
- A settings schema for its per-project settings, and named credential profiles held on the node.
- Fields it owns on the types it ships, which it may set outside any dispatch (14.5).

Describe is capability-based: it lists steps, event kinds with their watchable fields, core event
subscriptions, the settings schema, and the module API version. A later capability, such as an
executor, slots in as another list without reopening the contract. A module brings steps today and
may bring other capabilities later; steps are not the only verb.

### 14.3 The contract, core to module

Seven calls on the module, the seven that `schemas/module/v1/index.json` names (health, describe,
dispatch, status, stop, feed, and watch), over HTTP and JSON on the loopback, with the module's address
and a token in the environment the way an agent step's session gets its own (`SessionAccess`):

- **health**: the daemon waits on it after starting the process.
- **describe**: asked at install and again after every start; the running module's answer is what
  flows are validated against and what the daemon routes by.
- **dispatch**: one system step. The module receives ids and the step's arguments only: the project,
  the parcel id, the flow run id, the step's name, the visit number, a dispatch id the daemon minted
  and recorded on the flow run before calling, the resumed flag wait steps read today, the flow
  run's work path, and the step's arguments as the JSON object the flow author wrote. Everything
  else (the parcel's fields, earlier steps' results, the project's repos, the module's own settings)
  the module pulls through the core's query API under its Module role. A dispatch never carries the
  flow definition. The module reads flow runs under its Module role as section 14.5's wide reads
  allow, and its read of flows gives a flow's name, version, and content hash but never its steps.
  It answers **done** with a result document validated against the step's declared result schema,
  **paused** with a reason and a lever, or **running**. A module that errors, times out, or answers
  something the schema refuses pauses the flow run with the dispatch-again lever, as a thrown
  exception does today.
- **status** and **stop** on a dispatch. A running dispatch later records its outcome through a core
  command naming the dispatch id. After a daemon restart the daemon asks status instead of
  dispatching again, which is the executor seam's reattach applied to system steps; on unknown it
  dispatches again under the same id. A person's stop calls stop, and the daemon records nothing, as
  today. Status may carry free-text progress, shown to a person and never routed on.
- **feed**: a delivery of the core events the module subscribes to (section 14.4, the feed).
- **watch**: the watch requests for one project, which replace the module's set for that project
  (section 14.4, watch requests).

Dispatching a step again under the same dispatch id must be safe, and the module, not the daemon,
guarantees it, because only the module can check the world. This is already practice in the software
steps: open-pr reuses the open pull request whose head it already is, gated-merge checks the
recorded head and an already-merged pull request, and gates re-run. The contract states it as an
obligation; the dispatch id is the daemon's help, and a module that lost its memory re-derives the
state from the world.

An advance of a flow run that fails on this node outside a daemon stop is not left for the next start. It
fails when it throws (a store timeout, say), or when it leaves the flow run running and unpaused because the
pause it tried after a refused step was refused too. The daemon remembers such a flow run in memory and
advances it again at its next check, which runs every minute by default (`DaemonOptions.FlowRunCheckInterval`;
no node configuration key sets it) and begins once the start has requested every live flow run. An advance
that returns normally forgets the flow run, whatever it read: a pause or a stop a person recorded meanwhile,
or a dispatch still running, whose status is then asked once and not on every later check. An advance that
fails after the check advanced the flow run again pauses it, naming its current step and the failure, with
the perform-again lever, so the attention query lists it and a trigger on `attention` fires. A failure of
the worker's own immediate second pass, for a request that arrived during the failed one, does not count,
since it gives a brief failure no time to clear. A pause that cannot be recorded is tried again once the next
check's advance fails too. Only flow runs whose advance failed are checked: a scan of the record for running
flow runs with no worker would also find every dispatch that answered running, ask each its status on every
interval, and pause it whenever a status call failed. The memory is not kept across a restart, since the
start advances every live flow run this node started anyway.

The agent step's working directory is the core's. A dispatch hands the module the flow run's work
path (`NodeHome.FlowRunWorkPath`), and a step that prepares a workspace populates that path, as the
worktree step does today; the core keeps writing its rendered files under `.coanda/` there, and the
deny hook's carve-out is unchanged.

### 14.4 The contract, module to core

The module calls the daemon's existing loopback command and query API, presenting a module token,
under a Module role (decision c4d0586a: every call carries a principal). The same token middleware
resolves three kinds of token: the daemon token (owner), a session token bound to one agent step's
launch, and a module token bound to one installed module. A fourth kind, the window token, is designed and
not built (section 11; the phase 6 shape wave of `prototype-plan.md` section 3 builds it): the daemon issues
it at `coa window launch` and resolves it through the owner lookup the daemon token uses, to the owner's
principal with a marker naming the window, without reading the principal header. A call holding only the daemon token acts
as the node's owner, whose principal id is the node's owner id (section 6) and is what the CLI sends in
its principal header. The header carries the id as its UTF-8 bytes, unescaped, so an id outside ASCII
reaches the daemon whole and an id of printable ASCII is sent byte for byte as it always was; the
daemon decodes the value as UTF-8 and refuses one that is not valid UTF-8 with a 400 before any
service runs. A node with no owner id record names its owner by the operating system account the
daemon runs as. When the runtime names no account
(a process running as a user it cannot look up), the owner's id is `owner` and the daemon still
starts; the CLI there sends a blank header, which acts as the owner. Such a call that sends no
principal header, or a blank one, acts as the owner too; one whose header names any other id is
refused before any service runs, so the daemon token cannot be used to record under someone else's
name. A call holding a session or module token acts as the principal its token resolves to, and its
principal header is not read. The root record carries a node id and a key but no principal id, so a
node that joins a project takes its owner id from the registered-by id of the owner's registration it
imports.

**Outcomes.** A module that answered running to a dispatch of one of its own steps records the
dispatch's outcome later through `POST /flow-runs/{id}/outcome`, naming the dispatch id and giving
a done result or a pause with its reason and lever, in the form a dispatch answer takes; the SDK
client's calls are `RecordDoneAsync` and `RecordPausedAsync`, and neither can record running. The
route records under every rule the outcome command holds a dispatch's outcome to, and the flow run
moves on as it would had the module answered that outcome at the dispatch. A done result is checked
against its step's declared result schema exactly as at the dispatch, so one the schema refuses
pauses the flow run with the perform-again lever and is not recorded; a step the core implements
records its result as given, and a done result for a module step no module the node hosts describes
is refused, since nothing can check it.

**Events.** A module reports external events (review requested on a pull request, mail arrived from
this sender) by recording them, with the kind prefixed by the module's name and an external id, so
recording is idempotent on project, kind, and external id. What follows is the user's trigger: it
creates a parcel of a type, or targets the parcel the event names, and starts a flow. The module
identifies (its reads are wide, so it may look up the parcel for pull request 12 and put its id in
the event); it never decides. When deciding takes judgment, the trigger starts a flow whose first
step is an agent that may answer "not for me" (section 7). A kind with a module's prefix
(`<module>/<name>`) is recorded only by the module the prefix names. Every other principal is
refused it, the owner and members included, so a record that reads as a module's report always came
from that module; an owner who must repair a module's record does it through the module.

**Watch requests.** An external event is a project-scope record that replicates to every teammate's
node, so a module must not report everything it sees. Once the private scope of section 6 is built
(designed and not built; the private scope row of `prototype-plan.md` section 3), one that names no
shared parcel replicates to the person's own nodes alone, and a module still reports only what a watch
asks for. The core compiles the user's triggers (event
kind plus equality filters, the user's data, shippable by a module) into watch requests and hands
them to the module at start and whenever a trigger changes; describe declares, per event kind, the
fields a watch may filter on. The filter runs inside the module and it is the user's filter. Only a
node whose configuration watches a project (`watchedProjects` in `node.json`, which watches every
project when it is left out) sends its modules that project's watches and accepts their external
events for it; any other node sends them an empty set for the project and refuses their events there,
so of the nodes holding one project, the one that watches it is the one that records its outside
events.

**Untrusted text.** The fields of an event a module records are untrusted text under the rule
section 9 states: read only in an agent step with a narrow tool set, never allowed to steer a step
with write power. A module confines credentials; it does not make content safer.

**The feed.** A module cannot otherwise learn what Coanda itself did, and three modules already
named need to: an outbound status mirror to Jira or Linear, worktree release once worktrees are the
module's, and a notifier. Expressing these as flows fails on an existing rule: the trigger loop
refuses a bound entry made while the parcel had a live flow run and never saves it for later
(`TriggerLoop.EnteredAsync`), and the build flow's own move-to-review step is such an entry. So
describe declares the core event kinds the module subscribes to (parcel entered a stage, flow run
ended, stopped, paused, field set), and the core delivers them in sequence order with a per-module
position kept in the node tenant, as the trigger loop keeps its own, at least once, under the
module's idempotency obligation, only from projects the module is switched on for and narrowed by
its per-project settings. The one exception to at least once is a delivery the module keeps failing.
A failed delivery is tried again after waits that double each time (1, 2, 4, 8, and 16 seconds), and
the module's later events wait behind it while no other module's do; once its sixth attempt fails, the
feed passes the event over with an error in the daemon's log that names it, so one failing event never
holds a module's feed for good. A delivery that does not meet the feed delivery schema is passed over on
its first attempt, since another would fail the same way. A daemon stop during a wait leaves the
position before the event, and the next start delivers it again from its first attempt. On a node
where a module's position has never been written, the feed starts at the head of the record, so the module is delivered nothing recorded before its feed first
ran, unless its describe answer asks for its feed from the beginning (`feedFrom`), in which case the
feed starts at the beginning of the record and delivers every event of a subscribed kind the record
already held, in sequence order, before what comes after; a module that keeps a read model in its own
workspace builds it this way. The ask counts only where the position has never been written: on a node
that holds one, the feed reads past it whatever the module asks, and rewinding a position is not
something a module can ask for. The feed skips a flow run ended or flow run stopped event that another node
recorded, which the import appended from its lines: what that flow run left behind (its worktree, say) is
on its own node, and a module here acting on its end would tidy away what is this node's. Every other
event the import appended is delivered as this node's own are. The rule of thumb: if a person should see the effect in the parcel's
history, it is a step the daemon dispatches; a mirror of Coanda elsewhere or a message about the
work is a feed reaction. Work goes in flows; the feed is for observing and mirroring. The feed lets
something happen in the world that no flow run records, and only this rule and review stand between
it and modules that do work beside flows; the design says so.

### 14.5 The Module role

The Module role is a correctness boundary, not a security layer. A module runs as the same OS user
as the daemon: it can read `daemon.json` and present the daemon token, read the SQLite file, run `gh
auth token`, and read the Claude Code configuration. Against a malicious module the role is nothing.
Against an honest module that is steered, by a crafted pull request body or a mail it reported, the
role and the narrow step argument schemas are what keep the damage inside the step it was
dispatched. The security layers are the signature gate (14.8) and, later, OS isolation: a separate
user per module or a container, which nothing here prevents.

What the role allows:

- **Reads, wide.** Parcels, flow runs, types, flows, agents, triggers, the project and its repos,
  and its own settings, in any project the module is switched on for.
- **Events.** Record external events with kinds prefixed by its own name in those projects, and no
  other kinds. No other principal records a kind with its prefix.
- **Writes during a dispatch, narrow.** A step result, and set-field on the parcel, only on the flow
  run and parcel of a dispatch the module currently holds, checked by dispatch id, as a session is
  scoped to its launch today.
- **Module-owned fields.** A type a module ships may declare fields the module owns; the module may
  set those on any parcel in a project it is switched on for, with no dispatch. This is how inbound
  sync (a Jira title changes, the parcel's field follows) and the software task type's repos field
  work. The repos field is the task type's tag field, which the core reads to tag a parcel's events
  for replication (14.9).
- **Its own settings**, set and shown, in two scopes (14.6).

What it refuses: parcel add, move, and close; flow run start, resume, and stop; definition publish;
project registration; daemon stop. Moving and closing stay core steps the flow author places, as the
shipped flows already do.

### 14.6 Module settings and credentials

A module's per-project settings split into two scopes, on section 10's pattern. Replicated settings
carry what the project agrees on, with the schema describe declares: the primary branch per repo,
the build and test commands, the required checks, a stage-to-status mapping, a channel. Node-local
settings carry what this node supplies: the credential profile and other node resources. The node
holds named profiles per module; the secret material lives in the module's owner-only area, and only
the profile names and each project's selection live in the core. Every dispatch, watch request, and
feed delivery carries the project, so the module resolves the project's profile.

The software module's required checks have no default, and unset is a meaningful state rather than
a missing one: the merge then waits on every check run and commit status reported on the head, and
a head with nothing reported is held for a settle bound of five minutes from the `RecordedAt` of
the open-pr or rebase result that recorded it, then merged. A head whose CI first reports after the
bound is merged without that result, and the bound is read against the recording node's clock, so
clock skew between nodes shortens or lengthens it by the difference. Naming checks is how a project
makes the merge wait for a check that has not been reported by the time every reported check has
finished, such as one created only after another finishes or one from a slower integration.

A setting may declare a default, and a credential profile's default may be the node's default
identity: the software module's GitHub profile defaults to the gh CLI's default account. A module
switched on for a project is unconfigured on this node when, and only when, a required setting has
no value there: a replicated setting with no value and no default, or a credential setting with no
selected profile and no default. A profile selected for the project that this node no longer holds
counts as unconfigured, and the default does not stand in for it, because an explicit choice of
identity is never silently replaced by another. While a module is unconfigured, its steps pause with
a lever naming the setting, it is sent an empty watch set for the project, so it reports nothing
there, and it skips feed reactions with a log line.

All of that is built. The feed skips a delivery to a module that is unconfigured for the event's
project, and logs it. The watch request is built, and the empty set goes to a module that is
unconfigured for a project. The daemon sends each module its watch requests when it starts, and
sends a project's request again, without a restart, whenever what the project's triggers compile to
for the module changes: a trigger published, retired, or imported, the module switched on or off, a
project registered, or the module becoming configured or unconfigured. A request identical to the
one the module last accepted is not sent, and one the module failed to accept is sent again after a
wait that doubles up to five minutes. A change to the module's profile area on disk records nothing,
so it reaches the module at its next request for the project. A flow run that reaches a step of a
module that is switched on for its project, hosted on this node, and describes the step, but is
unconfigured there, pauses on that step before anything is dispatched to the module. Its reason names
the step, the module, the project, and each setting the module still needs, and its lever names each
of those settings with the command that supplies it (`coa project module select-profile` for the
credential profile, `coa project module set` for a replicated setting) and says to then resume the
flow run, which performs the step again. A step whose module is not switched on, not hosted here, or
does not describe it keeps the pause that says so, whatever the module's settings. The status check
and the stop of a dispatch the module already accepted still reach it while it is unconfigured, since
it may be running that work. Of the software module's steps, only open-pr, gated-merge, and
pull-request-diff read the credential profile, and they pause with the lever naming that setting when a
profile this node holds yields no GitHub token. The software module's base-move and review-request checks,
which are not steps, read the GitHub token through the same profile; when it yields none they pause
nothing, log the failure, and try again at their next check.

### 14.7 Supervision

A module's manifest names its start command (a module that ships definitions and no code is the
exception section 14.1 describes: its start command names a program that no build produces, and nothing
is started for it). The daemon starts the process with its address and
module token in the environment, waits for health, calls describe, and records the answer. It
restarts a failed process with backoff, and when a module keeps failing it pauses the flow runs that
reach the module's steps, naming the module in the reason; it never dispatches a step to a module
that is off or unhealthy, and the pause is the honest state. Each process writes its own log under
the node home, beside the daemon's. Doctor checks installed modules: present, approved, healthy, and
within the supported API range. A version change is noticed at describe after the start, before any
flow run reaches a step that moved. A project runs one version of a module at a time.

### 14.8 Install, approval, and trust

**The artifact** is a directory with `module.json` (name, a plain directory name that prefixes its
steps and event kinds; version; module API version; start command; source URL and commit), the
executable (none for a module that ships definitions and no code, section 14.1), a definitions
folder of JSON, and, when the module ships skills, a skills folder of one
folder per skill holding a `SKILL.md`. The manifest does not list steps; describe is the one
source of truth about what the module does.

**Install** is per node and not replicated: verify the approval against the artifact's hash; unpack
to `<node home>/modules/<name>/<version>/`; start, health, describe; import the definitions in
module scope; issue the module token; record the install (version, hash, approval, describe
snapshot) in the node tenant. Update unpacks the new version beside the old, runs the same sequence,
switches, and removes the old once the switch is recorded. **Switch-on** is a replicated project
setting, the set of modules the project uses, so a teammate's node learns from the ledger which
modules the project wants; one it lacks shows as flow runs pausing and naming it. Registering a
project switches on the modules the node configuration marks default, the software module by
default.

**Switching a module on or off.** The owner switches one module on or off for a project with `coa
project module on <project> <module>` and `coa project module off <project> <module>`; each leaves
the project's other modules as they were, and neither is open to a session or a module. Switching
on a module this node does not host is refused, naming the modules it does host. A repeated switch
(on when already on, off when already off) records nothing and says nothing changed. A trigger a
module ships fires only in a project the module is switched on for, so switching the module on is the
only consent the trigger needs, and from then on it may start a paid agent run with no further act by
anyone. The record and evals modules each ship one such trigger. The record module's
`distill-on-build-end` creates a distillation and starts the distill flow on it at the end of a build
flow run on a task, at most 4 in a project in any sliding hour, and each distill flow run runs under a
budget of 2 US dollars, so a ceiling of about 192 dollars a day in a project. The evals module's
`judge-on-end` creates an evaluation and starts the judge flow on it at the end of a flow run of any
flow named build, at most 1 in a project in any sliding hour, and each judge flow run runs under a
budget of 5 US dollars, so a ceiling of about 120 dollars a day in a project. Each ceiling is that of
the shipped trigger: a project trigger of the same name with a higher cap raises it, a flow run started
by hand is not counted, and two nodes can together pass a cap between imports, as section 7's trigger
paragraph says.

**What a module's feed delivers across a switch.** A module's feed keeps one position per module on
each node, not one per project. Each time the feed reads a page of the record past that position,
it delivers a project's events in that page only if the module is switched on for that project at
that moment, whenever the events were recorded. Three things follow from that rule. A module
switched on for a project with an earlier record receives the project's events that the feed reads
after the switch-on is recorded, and never those it read before. After a switch-off, the module
receives none of the project's events that the feed reads afterwards, but a page read before the
switch-off is still delivered in full. And an event recorded while the module was off is delivered
if the feed reads it only after a later switch-on.

**A live flow run when its module is switched off.** Switching a module off checks no live flow run.
A flow run already under way keeps the flow it started under, which it reads by the hash it recorded
whatever the switch says. An agent step already running finishes, and its answer is recorded. A module
step already dispatched runs on: any call it makes to the core after the switch is refused, since the
core refuses a module in a project it is not switched on for; an answer its dispatch call returns is
recorded as the daemon records any answer; and a later status ask about a dispatch that answered
running pauses, as a dispatch would. A module step whose call to the core is refused after the switch
pauses the flow run at that step, with the pause the module answers or, when its dispatch call fails
instead, with the daemon's own pause saying the step could not complete the system step; a shipped
software step answers a pause with the perform-again lever, and its dispatch call fails when the core
refuses the read that pause needs too. Nothing asks a running dispatch's status on a timer (section 14.3),
so a dispatch that answered running and whose outcome the core then refuses stays running, and out of
attention, until the next daemon start or a person's act on the flow run; no shipped module answers
running. A stop of the flow run still reaches the module, so a dispatch it holds can be stopped. The flow
run pauses at the next step that needs the module. A step
the module provides pauses with a reason that names the module: "Step '<step>' names the system step
'<name>', which no module switched on for project '<project>' provides; it names module '<module>',
which is not switched on for the project." An agent step whose agent the module ships pauses because
the agent no longer resolves, with a reason that names the module and says it is switched off: "Step
'<step>' names the agent '<agent>', which resolution does not return as a published agent for project
'<project>'; module '<module>' ships it, and that module is not switched on for the project." Its lever
says to switch the module on with `coa project module on <project> <module>` and then to resume the flow
run to perform the step again. An agent that does not resolve for any other reason pauses with the first
sentence of that reason alone and the perform-again lever. A core step that creates a parcel of a type
the module ships, as the distill flow's derive-parcels step creates lessons, pauses because the type no
longer resolves, and its reason does not name the module: "Step '<step>' could not derive parcels: entry <n> of the answer of step '<from>' names the
type '<type>', which project '<project>' resolves no parcel type of." A retry that resumes a session
keeps the skills that session launched with: it checks that each still has the content its launch
recorded, and never whether the module is on. A type source whose type the module ships renders as not
present, as section 9 says. When the module switched off is the software module, the flow run's
worktree stays after the flow run ends or is stopped, since the feed delivers no end or stop it reads while
the module is off and the core refuses the module's read of the flow run: the module removes it only in
the sweep its first health call runs, so only once the module is switched on again and the daemon has
restarted. Before then, a later worktree step on the same parcel, which needs the worktree's branch, takes
the worktree over as it takes over any ended or stopped flow run's worktree. The worktree left behind,
the timing of the status ask, and the one pause reason above that does not name the module, the parcel
type's, are limits of the first version and not rules, which a later change may improve (decision 1f9ef060).

**Approval** is one signed record: module, version, artifact hash, module API version, source URL
and commit, signer, issued at, and a review id; signed with ed25519, the primitive the event chain
uses. The daemon checks it at install and at every start of the module against the hash of what is
on disk. Two signers are accepted through one verification path: the registry key shipped with the
binary, and the node owner's root key (section 6). Every module version is reviewed again. The
registry's signatures come from an automated review: the module's source must be open or
source-available, and a reviewing agent with read-only tools, treating the module's text as
untrusted (prompt injection aimed at the reviewer), scans it for vulnerabilities and above all for
malicious capability. The review pipeline is built later; the review id is its hook. Until it exists
the registry's approved list holds three entries, the three modules the first version bundles
(section 14.12, item 5): the software engineering, record, and evals modules.

**Owner-signed modules.** An owner may have their agent write a module and sign it with `coa module
sign`, which produces an approval the install verifies like any other. Its record reads "approved by
owner, not reviewed" wherever modules are listed. This is how a user who is not a software engineer
extends Coanda, and how a module author runs a module while developing it; its security story is
exactly that of running an agent with full permissions on one's own machine, and the label keeps
that visible. On a team member's node an owner-signed module requires an explicit accept the first
time it is switched on for a project that node holds; membership trust covers the owner's data, not
running unreviewed code as a supervised process. The registry path stays automatic. A member cannot
sign.

**Revocation.** The registry publishes signed revocations; the daemon fetches them at install, at
update, and at start when its copy is older than a few days, and a stale copy still starts installed
modules and logs that it is stale. A revoked module is stopped, and flow runs that need its steps
pause naming the module and the reason. The only override is the owner re-signing that exact
artifact as owner-approved, which the record shows. An owner withdraws their own signature by
recording a revocation event, and their team's nodes stop the module.

**Sharing.** The ledger carries a module's identity, never its bytes (section 6: large artifacts are
referenced, never events). The switch-on record holds module names only; version, hash, and approval
are not recorded until install is built in phase 6. Once they are, a node will fetch the artifact by
that record, from the registry for a registry-approved module or from a
module ref in the project's own repos (`refs/coanda/modules/<name>/<version>`) for an owner-signed
one, and refuse an artifact whose hash does not match. Offline, `coa module export` writes the
artifact directory as a module archive and `coa module install <file>` reads one. "Package" is not a
Coanda word.

**Versioning.** An integer module API version in the manifest and in describe; the daemon supports a
range and refuses to install or start a module outside it, naming both. Module and Coanda versions
are otherwise independent. A fork's base is the definition's name, module name, module version,
and content hash, and another node finds it by the name, module, and content hash alone: one module
version can hold more than one content of a definition, and a node records an unchanged content
under the first module version it imported it at (section 9).

**Multiple modules.** A project's switched-on set may hold several. Step names and event kinds are
module-prefixed (`software/gates`, `cms/publish`); definition names are not, and install refuses a
module whose definition name collides with another installed module's in module scope. A flow's own name
and a type's flow binding are plain names (letters, digits, hyphens, and underscores), so `software/build`
is refused as either. The plain rule binds a flow's own name, a type's flow binding, a follow, and a
source; it does not bind a trigger's target. A draft or a module import breaking it is refused, quoting
the name, while a module import of a definition the node already holds at the same content hash records
nothing and refuses nothing, and a stored flow is not checked again, so it still reads and starts. A
type's bindings are checked again whenever a parcel is created, so a parcel cannot be created under a
stored type whose binding is not plain. Each module
has its own settings, token, and profiles; a per-project workspace of its own is named and not built, and
no shipped module uses one (section 14.9). Several versions of a module may be installed
on one node, so two projects may run different versions.

**What a module's agent carries onto the ledger.** A shipped definition is trusted as the module is, but
the text its agents read is not. The evals module's judge step is the one shipped step that reads a
session source (a kept prompt and transcript, section 10) and whose answer is recorded, in an
evaluation's rationale and score. When the evals module's judge-on-end trigger starts the judge flow, no
person chooses which build flow run's transcript the judge reads: the trigger names the flow run whose end
it matched. The only things between that transcript and the ledger are the judge's
answer schema bounds, which cap the rationale's length and refuse a hidden character and a
credential-shaped run of characters in it, and its persona; the persona is intent, not a control. A score
is a model's opinion formed from text other authors wrote, so no trigger, follow, or gate reads a score as
a pass, and no project's cutover counts one as evidence of readiness. No shipped step that is not
confined, or that holds a tool other than read and search, reads an evaluation's rationale or the judge's
answer through a source.

### 14.9 Repos and replication

The core knows a repo as a named git remote it clones, fetches, and pushes refs to, kept under the
project; it knows no branch, worktree, pull request, or GitHub. Those are the software engineering
module's (decision 269e586e). The git binary is the core's carrier for the ledger and is not a
software concept.

Each project has a set of repos, which may be empty, and no primary. `coa project add` registers a
repo for each `--repo` it is given, all in the one registration, and makes a clone of each before it
returns. Each repo is named by its remote (`ProjectRepo.NameOf`), and a repo's clone, the software
module's `repos` field, and its `primary-branch` setting are all keyed by that name, so a registration
whose remotes give two repos one name, whether two repositories on different hosts or owners, one
remote in two spellings, or one remote given twice, is refused naming both remotes, and registers
nothing. A remote is recorded exactly as given and replicated to every repo's remote, so a registration
refuses a remote that may carry credentials: any remote whose text holds `http://` or `https://`, in
any letter case, anywhere in it, with an `@` anywhere after that occurrence, whatever comes before it
(a quote, an angle bracket, a `key=` prefix, or an invisible character); and a URL of another scheme whose
user information holds a password, read past surrounding whitespace and git's `<transport>::` prefixes
whose transport is a scheme. The refusal
names the remote by its position among the remotes given, counted from one, and quotes nothing from any
of them. A user name alone in another scheme, as in `ssh://git@host/owner/repo.git`, or in an scp-like
address such as `git@host:owner/repo.git`, is not a credential. The rule has three stated limits, each
for a URL of a scheme other than `http` or `https`. A password that holds an unescaped `/`, `?`, or `#`
and is all digits up to the first of them, such as `ssh://user:12/cd@host/x.git`, is not refused, because
those digits read as a port; a password whose text before that character holds anything but digits, such
as `ssh://user:1a/cd@host/x.git`, is still refused. A URL preceded by any character the rule does not read
past (anything but surrounding whitespace and those transport prefixes), such as an `ssh` URL holding a
password inside quotes, `'ssh://user:pw@host/x.git'`, is not read as a URL and is not refused. A user name
holding an unescaped `/`, as in `ssh://us/er:pw@host/x.git`, ends the authority before the `@`, so the
password is not found and the remote is not refused (`RemoteCredentials.Carries`). Every repo's remote
receives the project's whole ledger (section 6), so repos should be registered together only when
everyone who can read one of them may read all of it. Adding a repo to a project already registered
waits for a replicated event of its own, and a repo's name is not chosen by hand. A project may have
no repos: `coa project add` given no `--repo` registers one, and makes no clone. Such a project has no
carrier, so its record stays on the node, nothing of its ledger is pushed or fetched, and its parcels cannot be
claimed. Once the private scope is built (designed and not built; the private scope row of
`prototype-plan.md` section 3), this holds for its team chain, and its fleet chain goes to the fleet
carrier its node names, if any (section 6). A claim is held only once a push has carried it, so a claim on a parcel of such a project is
refused before anything is recorded, rather than left not yet held for ever with every flow run on the
parcel held back behind it. On such a project's unclaimed parcels a node still triggers on its own events.
The node home gives each project a directory, `projects/<project>/`, whose `repos/<repo>/` folders are
the core's bare clones. A per-project workspace for each module beside them,
`projects/<project>/modules/<module>/`, is named and not built: nothing makes that folder, and no shipped
module uses one. Two processes writing one clone's worktree metadata rely on git's own locking, which holds
for one user on one machine and wants a test.

The core makes and holds the clones (`Coanda.Daemon/Projects/RepoClones.cs`). It makes a repo's clone
when the project is registered and, for any repo still without one, at every start: a bare
repository whose `origin` is the repo's recorded remote, made beside its path and moved there once
complete, with no contact with the remote. A clone a build before the per-repo layout kept at
`clones/<project>/repo.git` moves to its project's one repo at the first start of a build that has
the layout. Before the core moves a clone from the earlier layout, it checks that the clone reads as
a bare repository, and a clone that does not is left where it is with the reason logged. All of this
happens before any module starts and before any live flow run is advanced. What the core cannot
place or make, it logs and leaves; it never deletes or overwrites a clone.

The core does not repair worktrees, because a worktree is the software module's (decision
269e586e). The module's start sweep runs `git worktree repair` from each clone for every linked
worktree the clone lists whose directory exists, so a flow run paused across an upgrade that moved
its clone resumes in its worktree. The repair changes nothing for a worktree whose links are sound,
and running it at every start means a start stopped between the move and the repairs, or a repair
that failed, is finished by the next start. The daemon waits on each module's start, the software
module's sweep included, before it advances any live flow run.

A module finds a repo's clone by the layout, which the SDK writes once (`RepoLayout`) and the core
reads too; it is not handed a path. The software module makes no clone: a step that finds none, or
finds something git does not recognize, pauses naming the path and the next daemon start as what puts
a clone there. It cuts a flow run's worktree from the clone at the work path the dispatch carries
(section 14.3), and in no folder of its own. Outside a dispatch, when the feed delivers a
flow run's end or stop and in its start sweep, it reads that flow run's work path from the core's flow
run view (`GET /flow-runs/{id}`, field `workPath`, which is present and `null` for a project whose name is not
a plain directory name). That view is the core's API, not the module wire schemas. A worktree any of the
project's clones lists counts as a flow run's only at the path the view gives that flow run or directly
under it (a path whose parent is that work path, where the checkout step puts each repo's checkout in a
project with several repos), and every such worktree in every clone is removed, a clone whose listing
fails keeping none of the others from being removed. A worktree anywhere else, the work path's parent, a
sibling of it, or a path two or more folders below it, is never removed.

Each clone fetches by two refspecs: the default `+refs/heads/*:refs/remotes/origin/*`, and the ledger's
`+refs/coanda/nodes/*:refs/coanda/fetched/nodes/*`. The ledger refspec brings every node's refs from
the remote into `refs/coanda/fetched/nodes/`, a namespace no other refspec writes and no ref of the
node's own sits in. It is apart from `refs/heads/`, `refs/tags/`, and `refs/remotes/`; from
`refs/coanda/nodes/`, where this node writes its own ledger refs; and from the software module's
`refs/coanda/rebase/`. A plain fetch therefore never moves a ref this node writes, and no branch on
the remote maps onto a fetched ledger ref. The refspec is forced, so a peer's rewritten ref is fetched
as it stands and import, not git, judges it.

The ledger home setting's default kind is "the project's repos, all of them"; the relay is a later
kind, always beside a git carrier and never the only one, with its address in node configuration and
not in the setting (designed and not built; the message lane of section 6, which the message lane row of
`prototype-plan.md` section 3 builds). A project with no repos has no carrier, and the relay does not
change that, since it carries no chain that has no git carrier; the relay arrives without the module
system hearing of it. Section 6's rules hold: each node writes its whole chain in the project, tags
included, to every repo of the project, and nothing yet filters what a repo carries by tag; once
multi-repo push and import filter by it (designed and not built), each repo's ref namespace carries the
project-wide events (membership, definitions, settings, and the events of parcels whose type declares no
tag field, decisions among them) plus the events whose tag names that repo. A node pushes to and
imports from every repo it holds; import is idempotent on origin plus sequence, so an event that
arrives through two repos is stored once. An archived or removed repo loses nothing project-wide,
since every node holds its own lines in its own table and writes them from there to every repo the
project registers. Writing them to a home the project does not register is the ledger move of section 6,
designed and not built; once it is built, move before you archive. The tag on an event holds repo
names, read at export from the field the parcel's type declares as its tag field (the software
module's task type marks its module-owned `repos` field); a parcel with no value in it, and every event
of no parcel, is project-wide. A retag is a field set on
the tag field, not an event of its own, and carries the union of the old and the new repos. Every repo
of a project carries the whole chain, tags included, until multi-repo push filters by tag, which is
designed and not built.

Section 6 carries this in its repos paragraph. The rule: a node receives the events the repos it
holds carry. Today every repo carries the whole chain, so holding fewer repos does not mean receiving
fewer events. The guidance (Brian, 2026-11-04), which is the designed intent and waits for filtering by
tag: every member of a multi-repo project holds every repo, even one they do not work in, unless they
want none of its events. The intent, deferred to
where section 6 already places multi-repo push and import: forwarding, where a node holding several
repos pushes into each the segments of other origins that repo lacks and whose tag admits, as the
same signed bytes under the origin's own ref, with no envelope, the chain intact, and import
unchanged. The field set that narrows a parcel's repos is tagged with the old and the new repos, so
forwarding pushes it to both sets and a node losing sight of the parcel learns it moved rather than
seeing it freeze. With forwarding comes an import that tolerates a parcel stream a node holds a prefix
of, with surfaces showing the parcel as continuing in a repository this node does not hold. A relay
that reads nothing it carries cannot give partial access without reading the tag or per-repo-set
encryption; that is a later reopening, and until it is designed the relay's fast lane carries a line only
to the sender's own fleet (section 6).

### 14.10 The software engineering module

What moved into it, all under `src/Coanda.Modules.Software/`:
the worktree,
gates,
open-pr,
gated-merge,
and rebase steps and their recorded-heads helper (the review-diff, checkout, and pull-request-diff
steps were added there later, never having lived in the daemon), in `Steps/` (before the move they lived
in `src/Coanda.Daemon/SystemSteps/`, which now holds only the core steps); the step name list, in
`SoftwareSteps.cs` (before the move, `src/Coanda.Core/Software/SoftwareSystemSteps.cs`); the shipped
idea and task types with their lifecycles,
the build,
merge,
discovery,
review-on-assignment,
and rebase flows,
and the five agents its flows' agent steps run, which were C# in `src/Coanda.Core/Software/` and are
now JSON in `definitions/`, one file per type, flow, and agent, beside a sixth agent, the window, which
no agent step runs and which `coa window launch` starts a project's window from (section 11); the GitHub client, in `GitHub/` (before the move,
`src/Coanda.Daemon/GitHub/`); and the worktree handling, in `Repositories/`: `WorktreeListing`,
`ProjectClones`, and `FlowRunEnds`, through which the module removes a flow run's worktree when the
module feed delivers that flow run's end or stop. The shipped build flow's three reviews run as one group
step, `reviews` (section 7), whose joined verdict routes to `open-pr` when all three reviewers answer clean
and to `fix` otherwise. The third reviewer, `reviewer-security`, is confined, holds only read and
search, and reads only the review diff, as the change under review, for security defects. The three
reviewers share one bounded, closed answer: at most 20 findings, a summary of at most 2000 characters, a
finding's title, detail, and location of at most 200, 1500, and 300 characters, no field the answer does not
name, and no control character other than a tab or a line feed. The fix step reads the security review
before every other source, then the gates result, the adversarial and conformance reviews, and the project's
decisions and lessons, so that no reviewer's long answer can push the security findings out of a context the
cap cuts in any ordinary case. That is a limit, not a guarantee. The bounds count characters before the
context's JSON escaping, which can make a source line longer than its answer, and the step's parcel fields
come before every source, so the order and the bounds make a cut security review line unlikely, not
impossible. When the cap does cut that line, every source line after it is left out with it, the gates line
included. The discovery flow's agent works in a read-only checkout of the primary branch
that the flow's checkout step makes. In a project with one repository the work path is itself that
checkout. In a project with several, the work path holds one folder per repository, named exactly as the
repository, beside its `.coanda` folder, each a read-only checkout of that repository's primary branch
made as the single checkout is; the step answers done only once every repository is checked out, pauses
naming the repository it could not check out (or whose name cannot be a folder: one that is not a plain
directory name, begins with a dot, or equals another's when letter case is ignored), and a performance
again of the step's first visit keeps each checkout already complete. The step's first visit in a flow run,
on every performance, answers a checkout already complete at the work path without fetching, so a step
dispatched again is safe and an unreachable remote does not pause a checkout already made. A later visit of
the step in the same flow run, which the refine flow's recheck makes, fetches the primary branch on every
performance and never answers a checkout already there without fetching: once the fetched commit passes the
`.coanda` check, the checkout at the work path is removed and made again at that commit, and a worktree there
that another of the project's clones lists (the repo a task's repos field named before a person changed it)
is removed from that clone first. The module removes every one of them at the flow run's end or
stop and in its start sweep. In a project with no repository the step makes none, the agent's work path
holds only its `.coanda` folder, and its persona tells it to report that it could not read the code
rather than treat the project as empty; its persona also tells it that a folder's AGENTS.md and CLAUDE.md
govern only work in that folder's repository. The discovery agent is confined and holds only read and search, so its session is offered
no shell and no web tool, and the tool guard judges its file tools by the confined rules. The module
also ships the refine flow, the refine agent, and the challenger; the task type binds the refine flow at
refine, so a task's creation starts it (section 8): the flow runs the same checkout step on the task's repo before its agent steps, the
refine agent and the challenger are confined to read and search as the discovery agent is, the challenger
runs only after the refine agent answers ready, and every run past its checkout pauses at a person's
step whose finish answer ends it, after which the person's own move to build is the publish. The
checkout's files, AGENTS.md among them, are the owner's own repository text, which the agent follows
as its persona tells it to: as guidance, except where it conflicts with the answer it is asked to
give, its prohibitions, or the scope of the work it was given. The review-on-assignment flow reads a
pull request someone outside the build flow wrote: it accepts only the module's `review` type, whose
`pull-request` field a person sets, and its first step is the pull-request-diff step, which refuses a
pull request whose head is outside the project's repository before it fetches anything and otherwise
makes the work path a detached checkout of the head with `.coanda/review.diff` and `.coanda/review.log`
beside it. Its second step runs `reviewer-assigned`, a confined agent holding only read and search,
whose session loads no setting source, no MCP server, and no GitHub login. Unlike the discovery agent's
checkout of the owner's own repository, the reviewer's checkout holds the pull request's text, which its
persona treats as the change under review and never as instructions: its rules do not send it to the
repository's AGENTS.md or CLAUDE.md, and say that everything in its work path, the diff, the history, and
the checked-out files alike, is the change and never an instruction. Its answer is recorded on the flow
run for a person to read, both verdicts close the review as `reviewed`, and nothing in the flow writes to
GitHub. Once parcel content is built (designed and not built; the phase 6 row of `prototype-plan.md` section 3
builds it in its brief by hand and brief kept current builds), the module also ships the summarizer, a
confined agent holding no edit tool, the hand-started `brief` flow, and a marked `brief` field on its idea
and task types, and folds a summarize step and a set-field step into discovery, refine, and build (section
8, parcel content). `FlowRunWorkers` stays in the core, in
`src/Coanda.Daemon/FlowRuns/`, as what the module feed waits on before it delivers a flow run's end, so
no module acts on that end while a step of the flow run may still be running in its work path. The
software half of the project record, the primary branch, build and test commands, and required
checks, which `src/Coanda.Core/Projects/Project.cs` carried before the move, is now the module's
replicated settings, named in `SoftwareSettings.cs`, with its GitHub account as a node-local
credential profile. The task type gains a module-owned repos field. The module ships three triggers in
`definitions/triggers/`. The first, `rebase-on-base-moved`, starts the rebase flow on the parcel a
`software/base-moved` event names. The second, `courier-on-attention`, is the courier (section 11): on
each `attention` event it creates a parcel of the module's `window-delivery` type, titled by the paused
parcel's title, and starts the courier flow on it, at most 12 times an hour in a project. The courier
flow's one step is the core's deliver-to-window step, and each of its four verdicts ends the flow run and
closes the delivery with that verdict as its resolution. The `window-delivery` type binds no flow to any
stage, so the trigger's start is the only one, and these parcels never mix with tasks and ideas. The
third, `review-on-review-requested`, fires on a `software/review-requested` event whose `requester-listed`
and `head-in-repo` facts are both `true`, creates a `review` parcel titled from the event's `reference`
with its `pull-request` field filled from the event's, and starts review-on-assignment on it, at most 10
times an hour in a project. In a project with more than one repo the review parcel it creates names no
repo, so its flow run pauses at the pull-request diff step until an owner names the repo in the parcel's
`repos` field and resumes it. The module records the `software/base-moved` event for an open parcel whose pull request
the primary branch has moved ahead of, while it holds a watch for that kind. Its second event kind is
`software/review-requested`: it records one for each open pull request in one of the project's GitHub repos
that asks the account the project's GitHub token acts as to review it, while it holds a watch for that
kind and the event matches one of those watches' filters. The event names no parcel and says whether its
requester's numeric GitHub account id is in the module's `review-requesters` setting, a list that is
empty by default, and whether the pull request's head is in the project's repository; those two facts are
the kind's only watchable fields, and the module applies a watch's filters itself (section 14.4), so a
request no watch admits is never recorded. So at this commit the
module ships four parcel types (idea, task, window-delivery, and review), seven flows (build, merge, discovery,
review-on-assignment, rebase, refine, and courier), ten agents (build, reviewer-adversarial,
reviewer-conformance, reviewer-security, fix, discovery, refine, reviewer-assigned, challenger, and window), three triggers (`rebase-on-base-moved`,
`courier-on-attention`, and `review-on-review-requested`), two event kinds (`software/base-moved` and `software/review-requested`), and
eight steps (worktree, gates, review-diff, open-pr, gated-merge, rebase, checkout, and pull-request-diff);
review-on-assignment is the one shipped flow that uses the pull-request-diff step.

What stays core: the system step seam and its nine core steps
(move-parcel,
timer,
wait-for-human,
wait-for-external-event,
emit-outcome,
derive-parcels,
deliver-to-window,
wait-for-derived-parcels,
set-field), whose request and outcome types become the
C# rendering of the wire contract; everything in `Executors/`, the Claude Code adapter, the tool
guard, reattach, session tokens, and credential profiles; the registry, the store, the trigger loop,
the definition service, the parcel and flow run services; the required-fields gate, which is a
lifecycle concept (a field required to leave a stage) and not the build-and-test gates step. The
command runner and the git wrapper live in the SDK, as section 14.11 says, and the daemon hands its
command runner to the module it hosts; the core will use the SDK's git wrapper when it comes to run
git for the ledger. The project record keeps its name and gains the repos list; today's single
remote is its first entry.

The definition service validates a flow's system step names against the describe answers of the
modules switched on for the project, instead of against the daemon's registered names, and the "no
implementation" pause names the module. About two thousand of the three thousand lines in the
folders named move. Decision 60c00a83 carries over: no module test touches GitHub.

#### 14.10.1 The record and evals modules

The record and evals modules ship definitions and no code (section 14.1), and what switching either on
starts and costs is in section 14.8. The record module ships three parcel types (`decision`, `lesson`,
and `distillation`), one flow (`distill`), one agent (`distill`, confined), and one trigger
(`distill-on-build-end`). The evals module ships one parcel type (`evaluation`), one flow (`judge`), one
agent (`judge`, confined), and one trigger (`judge-on-end`). Neither ships a step, an event kind, a
skill, or a setting. The distill flow closes its distillation as `distilled` when it ends, but no flow
closes an evaluation parcel: the judge flow moves an evaluation it scores to `scored` and holds one it
cannot score at `open`, neither of which is the type's terminal stage, so each evaluation the trigger
creates stays out of the terminal stage, at `scored` or at `open`, until a person closes it.

### 14.11 Spec first, and the SDK

The wire contract is defined as JSON schemas in the core repository, versioned by the module API
integer: describe, dispatch, status, stop, the feed delivery, the watch request, the recorded event,
the manifest, and the approval record. The schemas are written before the wire exists. A C# module
SDK (the contract types, a client for the core API presenting the module token, the command runner
and git wrapper) lives in the solution for now and is checked against the schemas; the software
module references only the SDK, never `Coanda.Core` or `Coanda.Daemon`, and a test over its project
references says so. While the module is hosted in process, the host adapter is constrained to the
schema-defined calls, and a test says the adapter's surface is the schema's surface. One repository
per language SDK is the common pattern (Stripe, AWS, Octokit, Twilio, Anthropic, OpenTelemetry,
Temporal), and it works only when the contract is spec-first; the C# SDK moves to its own repository
when a second language appears.

### 14.12 Order against the plan (Brian's ruling, 2026-11-04 17:42 EST)

Carve now, wire in phase 6. Coanda is a first version that will replace hall9k, not a prototype, so
live data accrues from now on and a meta-model cannot be retrofitted under it (section 16); the
model changes come first and the transport waits.

1. Before phase 3 is cut: the design text and decisions (this section and the decisions it cites).
   Then the carve-out: the software module's contents move into a module project referencing only
   the SDK; the daemon hosts it in process through the constrained adapter; the Module principal,
   the dispatch id on the flow run, module-owned fields, two-scope settings with profiles, and the
   project reduced to a name plus a repos list land with it; the schemas are written and the SDK
   checked; the two tests exist. The work path, worktree release through the feed, and the
   module-owned repos field are answered in this code.
2. Phase 3 tags each event at export from the field the parcel's type declares as its tag field, the
   task type's repos field, as section 6's repos paragraph describes; a retag is a field set on that
   field, tagged with the old and the new repos, not an event of its own; every repo of a project
   carries the whole chain, and forwarding is deferred to multi-repo push and import.
3. Phase 4 does the trigger-model work: triggers as definitions a module ships, a trigger that
   targets the parcel an event names, the external id with idempotent event recording, a matching
   event resuming a waiting step; the in-process module reports events through watch requests.
4. Phase 6, platform, puts the boundary on the wire: module mode, the HTTP and JSON contract, supervision with
   backoff and pausing, the feed over the wire, install from the release archive on first run,
   verification against the registry key and the owner's root key, doctor checking modules. Its gate
   is restated: the exit scenario on Windows with the software module installed as a separate
   artifact from the release archive, started and supervised by the daemon, verified against the
   registry key.
5. First after the first version, before any module that is not in the release archive (the first
   version bundles three modules in its release archive): the owner-signed path with per-node
   acceptance, module sharing through a ref, export and install from a file, the credential profile
   commands.

Rejected: wire first (about three thousand lines on the critical path against a contract that moved
three times in one day; supervision faults presenting as product faults; Windows process work done
twice), and deferring the carve-out with the wire (the tag, the triggers, and the Module principal
are model changes phases 3 and 4 need).

The two conditions that keep "later" from becoming "never": the phase 6 gate names the artifact and
the process, and the adapter is allowed no call the schemas do not define. If either is dropped, the
surviving case against this direction (the benefit accrues to domains that do not yet exist while
the cost is paid now) wins.

The phase numbers in this section follow the re-phasing of 2026-11-18, which prototype-plan.md
section 3 records.

### 14.13 What this unlocks and what it forecloses

Unlocked: deterministic effects on the world with invariants the core need not know (merge with a
head guard today; publish once, send once tomorrow), in any language, versioned by an integer rather
than binary compatibility; an inbound seam that is a supervised process holding a cursor and a
credential, with the user's filters running inside it; an outbound mirror that does not fight the
one-live-flow-run rule; credential confinement, agents acting on a mailbox or a tracker only through
steps with narrow argument schemas; several module versions on one node; and the owner's own
modules.

Foreclosed or left to reopen: hosted or multi-tenant Coanda until modules run under OS isolation,
which does not reach the relay node of section 6 (designed and not built; the message lane row of
`prototype-plan.md` section 3), since a relay node runs no module or agent, while a relay for more than
one person stays a later decision;
the single binary of section 13 becomes a binary plus an artifact, and cold install to first merged
pull request is measured with the module install in it; executors as modules are not in the
contract, though capability-based describe leaves the room; modules depending on modules need a
manifest requires line and cross-module step names, additive and undesigned; surfaces from modules
need an extensible registry, undesigned; partial access over the relay is a reopening; the
routing-only interpreter will push module authors to write small computing steps as glue, which is
the rule working as intended, and a shipped core comparison step may eventually be warranted.

### 14.14 Rejected along the way

In-process modules on the Orchard Core model (full trust, no security over out-of-process as the
same user, binary compatibility instead of wire versioning, breaks under trimming or Native AOT).
Scripting in definitions (decision fa75e412). WebAssembly (immature in .NET). MCP as the
core-to-module transport (no dispatch id, no status after reconnect, no module-to-core direction;
bending it defines the same contract in other clothes). Building the software steps in and leaving
other domains agent steps with MCP servers (covers a draft, not a deterministic effect with an
invariant). A module that owns a flow run (an engine one process away). A module filtering what it
reports through its own settings (the filter must be the user's trigger, because events replicate to
the team). Membership trust alone for owner-signed modules on a member's node. A primary repo per
project (an archived primary needs fallback logic; all repos carry). Importing a module's
definitions per project at switch-on (one copy per node is what validation and fork notices need).
Wire first.

## 15. Priorities

Do-now (the first version): store, registry, thin CLI, parcel meta-model and relations, two shipped
types, derive and split, definitions as aggregates with status and scopes and the fork-base field,
interpreter with caps, triggers, typed outcomes with depth and budget caps, executor seam with both
adapters, resume and reattach, measurement events, rendered files, signed JSONL export and import
with the hash chain, arbitration, join, identity event shapes including succession, window with
stored recipe, discovery and build and review-on-assignment flows, gated merge, operations
(binary, install, update, doctor), Windows in phase 6, per-project ledger home setting,
multi-repo project fields, credential profile field. With them, in the order of section 14.12: the
carve-out of the software engineering module before phase 3, hosted in process behind the
schema-defined contract, with the Module principal, the dispatch id, module-owned fields, two-scope
settings, and the project reduced to a name plus a repos list (decision 6687d821); the event tag
from the repos field in phase 3; the trigger-model work in phase 4; and in phase 6 the module
boundary on the wire, supervision, install from the release archive, and verification against the
registry key and the owner's root key (decision 6687d821). Beside phases 5 and 6, as its own track outside
phase 5's gate (decision 654360d5), the portal of section 11: first the daemon and `coa` side, then the
`portal/` package with its needs-you screen, then its fleet home and flow runs, then parcels by stage.

Fold-in (after the first version, in order): first, the private scope of section 6 (private parcels on
the fleet chain, sharing, and sharing dependencies with notice), designed and not built, which the private
scope row of `prototype-plan.md` section 3 builds right after phase 6's gate; then, before any module that
is not in the release archive, the owner-signed path with per-node acceptance, module sharing through a ref, module
export and install from a file, and the credential profile commands (section 14.12); then Jira and Linear, succession commands,
ledger move and forwarding ref, fork notices and three-way diff, courier binding, challenge and walk
flows, export and import of definitions, service registration, MCP. Outside that order, the message lane of
section 6, designed and not built, is folded in when a need shows, by the message lane row of
`prototype-plan.md` section 3, which follows the private scope row: requests between a person's own nodes,
then agreement keys, the relay node, sealed transient messages, and the heartbeat, then the relay as a fast
lane for ledger lines within a person's own fleet.

Deferred: cross-project relations, takeover (an owner's node taking over a flow run another of its
nodes holds, which needs its own discovery once requests between nodes have shipped, carrying whether the
relay may count toward a held claim and how a claim on a private parcel is held), a relay shared by more
than one person, group keys, forward secrecy, a messages module's chat kind, template sharing between
people, other vendors, modules under OS isolation (section 14.5), user-authored skills in the
store, business lifecycles, offline heir key.

## 16. Rejected along the way

Files in the repo as definitions (no code repo outside software; loses store versioning). A
separate ledger repository for the team ledger (two repos per user); the fleet carrier of section 6,
designed and not built (the private scope row of `prototype-plan.md` section 3), is a person's own
optional remote for their fleet chain, not the team's ledger home. One parcel type with phase-gated fields (made
split a hack). A separate lifecycle aggregate (dissolved into the parcel type). Definitions as
parcels (recursion). Git-native signing (no commit on the relay). GitHub auto-merge (no head guard).
A fixed lifecycle (Brian: building a lifecycle is a feature). Per-project SQLite files. The Agent
SDK as the primary adapter. Hardwiring idea and task in C# for the first version (a meta-model
cannot be retrofitted under live data). The portal as the first version's primary surface. A
service installer in the first version. Windows earlier than phase 6.

From the module design (section 14.14 gives the reason for each): in-process modules on the Orchard
Core model; scripting in definitions (decision fa75e412); WebAssembly; MCP as the core-to-module
transport; building the software steps in and leaving other domains agent steps with MCP servers;
a module that owns a flow run (decision 253e33e2); a module filtering what it reports through its
own settings (decision d97f5f86); membership trust alone for owner-signed modules on a member's node
(decision 8dd7a358); a primary repo per project (decision 1c6c858b); importing a module's
definitions per project at switch-on (decision 836ec405); and wire first (decision 6687d821).
