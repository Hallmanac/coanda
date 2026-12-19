# Coanda: agent and contributor guide

Canonical guidance for anyone, human or agent, working in this repository.

## Build, test, run

```bash
dotnet build
dotnet test
./src/Coanda.Cli/bin/Debug/net11.0/coa --help
```

CI builds and tests on ubuntu and windows for every push and pull request to main.

The portal's page is the `portal/` package, built with Node 26.14.0 apart from the dotnet build. The package's
`engines` member, its lockfile, `portal/.nvmrc`, and the CI job all name that version, and `npm run lint` fails when
any of them, or a Node version this file names, differs from the `engines` member:

```bash
cd portal
npm ci
npm run typecheck && npm run lint && npm test
npm run build
```

`npm run build` writes the bundle to `portal/dist/`. The next `dotnet build` copies it to `portal/` beside `coa`,
where `coa daemon run` serves it, but only when `portal/dist/index.html` exists; without it the copy does nothing, and
neither `dotnet build` nor `dotnet test` ever starts npm or node or reads `portal/dist`. A CI job on ubuntu alone runs
the package's install, registry signature check, type check, lint, tests, and build; the dotnet jobs install no Node.
The package's dependency list (its runtime dependencies are exactly `react` and `react-dom`, every version exact, every
lockfile entry from the public registry) changes only by a decision recorded for that change, as its own task; a
lockfile change in any other pull request is a review finding.

## Coding standards

- Seal every class and record unless something inherits from it.
- Events are `public sealed record`, past tense, one per file, positional style.
- Aggregates are `public sealed class` with private setters; state changes only through `Apply`.
- IDs are UUIDv7 via UUIDNext. Never `Guid.NewGuid()`.
- Timestamps are `DateTimeOffset`, carried explicitly on events.
- File-scoped namespaces; namespaces mirror folders.
- Explicit types when the right-hand side is a method call; `var` only when the type is apparent.
- `switch` expressions and pattern matching over `if`/`else if` chains.
- Every new async method takes a `CancellationToken` as its last parameter and passes it on.
- No null-forgiving `!` where a prior check guarantees non-null; no unused usings.
- Outbound HTTP from the daemon goes through `IHttpClientFactory` typed clients registered in the service collection, never a client created per call.
- Warnings are errors.
- Tests assert with xUnit's built-in `Assert` and add no assertion library.

## Writing

No em dashes. Full sentences. No AI attribution in commits, pull requests, or docs.

## Design

`docs/design/design.md` is the design every change must fit; `docs/design/prototype-plan.md` is the
phase plan with each phase's gate. A build session reads the sections its task names before writing
code, and `decisions.md` in its worktree carries the binding rules.

## Layout

- `src/Coanda.Core`: the meta-model (parcels, types, relations), definitions (types, flows,
  agents), the interpreter, the registry. No store dependency.
- `src/Coanda.Daemon`: the store (Fisher on SQLite), loops, adapters, transport, the loopback API,
  and the bare clone of each project's repo, which the core makes at registration and at start under
  `projects/<project>/repos/<repo>/` (`Projects/RepoClones.cs`). It references Core and the SDK and
  no module: it hosts the modules the executable composes and hands it (`Modules/ComposedModule.cs`).
  It reads each module's directory at start: its `module.json`, its `definitions` folder, and its
  `skills` folder when it has one, one folder per skill holding a `SKILL.md`
  (`Modules/ModuleArtifact.cs`, held by module in `Modules/ModuleSkills.cs`). An agent step whose agent
  names a skill gets that skill's folder written into `.coanda/skills/` in its work directory
  (`Executors/SessionFiles.cs`). A group's members run at the same time, and each member's session
  keeps its files (parcel record, prompt, persona, skills, and session-source copies) in a folder of
  its own, `.coanda/members/<visit>/<member>-<name>/`, rather than directly under `.coanda/`
  (`Executors/SessionFolder.cs`).
- `src/Coanda.Sdk`: the module SDK, referencing no other Coanda project: the module API's
  contract types, the interface an in-process module answers the module API's calls through, a
  client for the core's loopback API, the command runner and git wrapper, which the daemon uses
  too, and `RepoLayout`, the one rule placing a repo's clone under the node home.
- `src/Coanda.Modules.Software`: the software engineering module: the worktree, gates, review-diff,
  open-pr, gated-merge, and rebase steps, the checkout step (a read-only checkout of the primary branch,
  a detached worktree with no branch, for a flow run that only reads the code, as discovery does; for a
  parcel naming no repo in a project with several repos, one such checkout of each repo in a folder of the
  work path named exactly as the repo), the
  pull-request-diff step (a detached checkout of the head of the pull request a parcel names, refused
  when that head is in another repository, with the pull request's diff and commit log written beside it
  under `.coanda/` for a reviewer that cannot run git), the GitHub client, and the worktrees they act on, which it cuts from
  the core's clones at the work path each dispatch carries; it makes no clone. It removes every worktree
  of a flow run that any of the project's clones lists at the work path the core's flow run view shows or
  directly under it, and none anywhere else, when the module feed delivers that flow run's end or stop,
  and at its start repairs every linked worktree of every clone (the core runs no worktree command, even
  when it moves a clone) before it sweeps what is left the same way. It references the SDK and no other Coanda project, and the daemon hosts
  it in process until phase 6.
  Its `module.json` and its `definitions` folder (one JSON file per type, flow, and agent) are copied
  to `modules/software/` beside `coa`, from where the daemon imports the definitions in module scope at start.
- `src/Coanda.Modules.Record`: the record module, which has no code of its own: a `module.json` named
  `record` and a `definitions` folder holding the `decision` and `lesson` parcel types and the distill
  definitions: the `distillation` parcel type, which may derive lessons, the `distill` flow and the confined
  `distill` agent it runs, and the `distill-on-build-end` trigger, which creates a distillation and starts the
  `distill` flow on it at the end of a build flow run on a task, at most 4 distillations an hour in a project.
  All of it is copied to `modules/record/` beside `coa`. The executable composes it as the SDK's stock module
  (`StockModule`), and it stays off for a project until an owner switches it on. Its `README.md` says why a recorded decision or lesson sits in a stage
  that is not terminal, and what the distill flow costs a project it is on for. Its `scripts/import-hall9k.cs`
  is a file-based app a person runs with `dotnet run --file` to import a project's rendered hall9k decisions
  and lessons through `coa`; the project file keeps it out of the module's compilation and output, and
  `tests/Coanda.Tests/Modules/RecordModule/ImportScriptTests.cs` runs it.
- `src/Coanda.Modules.Evals`: the evals module, which has no code of its own: a `module.json` named `evals`
  and a `definitions` folder holding the `evaluation` parcel type, the confined `judge` agent, the `judge`
  flow, and the `judge-on-end` trigger, copied to `modules/evals/` beside `coa`. The executable composes it as
  the SDK's stock module, and it stays off for a project until an owner switches it on. The judge flow, started
  on an evaluation whose `flow-run` and `step` fields name a finished flow run of the same project and one of its
  agent steps, gives the judge that step's kept prompt and transcript through a session source and writes its
  score and rationale into the evaluation's fields with the core's set-field step. The `judge-on-end` trigger, at
  the end of a flow run of any flow named `build`, creates an evaluation naming that flow run and its `build` step
  and starts the judge flow on it, under an hourly cap of 1; its `README.md` states the cost ceiling that cap sets
  and how a project points the trigger elsewhere by publishing a trigger of the same name.
- `schemas/module/v1`: the module API's JSON schemas, with `index.json` naming each call's documents.
- `src/Coanda.Cli`: the `coa` executable, thin; also hosts the daemon under `coa daemon`, and is the
  only project that references a module: `ModuleComposition.cs` builds the software module, gives it
  its options, composes the record and evals modules as stock modules, and hands all three to the daemon
  with the modules a new project is switched on for.
  `tests/Coanda.Tests/ProjectReferenceTests.cs` holds every project to its allowed references.
- `tests/Coanda.Tests`: unit tests. No test creates a branch or touches GitHub.
- `portal/`: the portal's page, a React and TypeScript package with its own `package-lock.json` and an `.npmrc`
  that keeps install scripts off, saves exact versions, and names the public registry. `src/api/daemon.ts` is the
  only module that calls `fetch`, with one function per daemon route the page calls; `src/ui/` holds the fleet home
  the page lands on, a project's screen with its flow runs and each flow run's view (drawn from the list answer), a
  project's parcels screen laid out by its types' stages with each parcel's view (`ParcelsScreen.tsx`, placed by
  `board.ts`), and the needs-you screen, all of which draw every string from a daemon answer as plain text inside a labelled region
  (`Authored.tsx`) kept apart from the act buttons. `scripts/lint.mjs` is the package's own lint, read over the TypeScript compiler's
  syntax tree, with the supply-chain checks beside it; `scripts/check-dist.mjs` checks the built bundle after
  `vite build`. The three Red Hat font families and their licence are files under `public/fonts/`.
