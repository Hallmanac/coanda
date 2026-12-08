# Joining a second node: from a fresh Windows machine to a built pull request

This runbook takes a person from a fresh Windows machine to a pull request that the Windows machine
built, in a project that another machine (the owner's node, a Mac in phase 3's gate) already runs.
The Windows machine joins the owner's project, verifies the owner's history, claims a task by
arbitration, and builds it. Every step names the machine it runs on and what it should print. A step
marked **(person at Windows)** needs someone sitting at the Windows machine; nothing else in this
runbook can do it for them.

The commands below write `coa` for the build of `coa` this runbook asks for. On Windows that is
`src\Coanda.Cli\bin\Release\net11.0\coa.exe` in the checkout you build; on the Mac it is
`src/Coanda.Cli/bin/Release/net11.0/coa`. The project is written `coanda`; use your project's name.

## Before the run

Install and configure each of these first. A missing one shows up later as a paused flow run or a
refused command, and is slower to find there.

1. **The .NET SDK** (version 11) on the Windows machine and on the owner's node.
2. **A build of `coa` at the pull request's commit, on both machines.** `coa node vouch` and
   `coa join` exist only from that commit on, so the owner's node must run that build for the gate
   too. On each machine, from a clone of the repository:

   ```
   git fetch origin pull/<number>/head:join-gate
   git checkout join-gate
   dotnet build --configuration Release
   ```

   On the owner's node, stop the daemon its usual build runs before using this build (the CLI refuses
   to talk to a daemon of another version and says so): run `coa daemon stop` with the usual `coa`,
   then use this build's `coa` for every owner step below, which starts its own daemon on the same node
   home. "Afterwards", at the end, says how the owner's node returns to its usual build.
3. **Git, and its committer identity, on the Windows machine.** The build agent makes commits, and
   the rebase step does too, so git needs a name and an email for the account the daemon runs as:

   ```
   git config --global user.name "<your name>"
   git config --global user.email "<your email>"
   ```

4. **Git credentials for the exact form of the remote the project's registration records.** Read it
   on the owner's node:

   ```
   coa project show coanda
   ```

   The repo line prints the remote as it was registered, for example
   `ssh://git@github.com/Hallmanac/coanda.git`. The Windows machine joins with exactly that text and
   fetches and pushes with it, so it needs credentials for that form: an ssh key loaded in an agent,
   or one with no passphrase, for an ssh remote (the daemon runs ssh with `BatchMode=yes`, so nothing
   may prompt); a credential helper that already holds the credential for an https remote. Check it
   without the daemon: `git ls-remote <remote>` must print refs without asking for anything.
5. **A GitHub token for the software module on the Windows machine.** Git's push credentials do not
   cover GitHub's API, which opens the pull request. Either sign in the GitHub CLI
   (`gh auth login`, then `gh auth setup-git`), which the module reads with `gh auth token`, or select
   a credential profile for the module after the join (step 7 below). The profile is the module's,
   apart from git's credentials.
6. **The agent executor and its credential profile on the Windows machine.** Install Claude Code
   and sign in, and name the native `claude.exe` in the node configuration if it is not on the PATH.
   A project's credential profile is node-local, so the Windows machine names its own: declare the
   profile in `node.json` in the node home (`%USERPROFILE%\.coanda\node.json`), as
   [node configuration](node-configuration.md) describes, and name it for the project after the join
   (step 7 below).
7. **Leave the project out of what the Windows machine watches.** The owner's node already watches
   the project, so the Windows machine must not: two watching nodes each record the same outside
   event, and each one creates work from it. In the same `node.json`, set `watchedProjects` to a list
   that leaves the project out. For a machine that holds no other project, that is
   `"watchedProjects": []`; one that also holds projects it should watch lists those. Leaving the
   member out watches every project, this one included. [Node configuration](node-configuration.md)
   describes the setting, and the daemon reads it when it starts.

## The run

### 1. On the Windows machine: show this node **(person at Windows)**

```
coa node show
```

It starts the daemon on a fresh home and prints three lines, never wrapped, so each value copies whole:

```
Node id:     0192....-....-7...-....-............
Public key:  <44 characters of base64, ending in =>
Fingerprint: sha256:<64 hex digits>
```

Copy the node id and the public key to the owner's node by copy and paste (a file, a message to
yourself, a shared clipboard). Do not retype the key: one wrong character vouches for a key no
machine holds.

### 2. On the owner's node: show the owner's fingerprint

```
coa node show
```

It prints the owner's node id, public key, and fingerprint in the same three lines. The person
carries the `Fingerprint:` value to the Windows machine themselves (written down, or read off the
owner's screen). It must not come from the remote: it is what lets the Windows machine tell the
owner's history from anyone else's.

### 3. On the owner's node: vouch for the Windows machine

```
coa node vouch <windows-node-id> <windows-public-key> --project coanda
```

Paste the id and key copied in step 1. The first vouch in a project records the owner's root
first, so it prints:

```
Recorded this node as the owner root of project coanda, and trusts its own key as the project's root.
Recorded a vouch in project coanda for node <windows-node-id> with the key <windows-public-key>.
The vouch is pushed.
Vouch only for nodes you run yourself. Every node in the project accepts what a vouched node records, and this version of coa neither verifies the role of the node that signed what it imports nor asks you to accept a project's commands before this node runs them; either one would lift this rule.
```

The last line is the vouching rule, and every answer from `coa node vouch` ends with it: vouch only
for a node you run yourself, because every node in the project accepts what a vouched node records.
When the line after the vouch's own instead says it is recorded but not yet pushed, it names
the push's reason; fix it and run the same command again, which records nothing new and pushes again. In a
project registered with no repo, that line says instead that the project has no repo to push the vouch
to, and running the command again would push nothing. On a node
whose own key is not yet trusted by the records it holds, such as a node that joined before the
owner's vouch for it arrived, the answer carries one more line, just before the rule, saying so: a
node counts the vouch recorded there only once that node trusts the vouching node's key. The owner's
node trusts its own key from its first vouch, so it never prints that line here. A vouch
is refused, recording nothing, when the id or the key is the owner node's own, when the project
already pairs that id with another key or that key with another id, or when the key is not a key.

### 4. On the Windows machine: join **(person at Windows)**

```
coa join <remote> --root <fingerprint>
```

The remote is the text step 4 of "Before the run" read with `coa project show`, and the fingerprint
is the one the person carried from step 2. It prints:

```
Joined project coanda.
Node id:     <windows-node-id>
Public key:  <windows-public-key>
Origin <owner-node-id>: stored <n> lines, holds through line <n>
This node's key is trusted in the project: the owner's vouch for it has arrived.
```

The origin line is the import's verdict on the owner's history: every line stored, and no
`stopped:` reason after it. A join made before step 3 still succeeds and says the key is not yet
trusted; the owner's node then stores what the Windows machine records once the vouch is recorded.
A refused join names its case and leaves nothing behind, so fix the cause and run it again. The
cases are these:

- No root record on the remote has a key with that fingerprint.
- The root's chain does not verify through its root record and the registration.
- The remote's lines root more than one project at that key.
- The remote is not exactly the remote of one of the registration's repos.
- A project of that name, in any letter case, is already registered here under another id.
- This node already records a different owner id ("This node already records the owner id ...").
  The Windows machine has registered or joined a project as someone else. Give it a fresh home, as
  "When a vouch was a mistake" below describes, and start again from step 1.
- This node records no owner id yet, and the registration names one that begins or ends with
  whitespace ("The owner id '...' cannot be recorded: an owner id may not begin or end with
  whitespace."). The CLI's principal header cannot carry such an id intact, so this node does not take it.
- Something other than an unfinished join's clone is already where the clone goes.
- The fetch failed.

A join that is cut short after its checks pass (Ctrl-C, the daemon stopping, or an import that stops
before the owner's registration, which prints "The join of project coanda is not finished") leaves
its clone in place. Run the same `coa join` again: it verifies the remote again and picks up from
where the first one stopped.

### 5. On both machines: compare the parcels

```
coa parcel list --project coanda --all
```

Both machines list the same parcels.

### 6. On the owner's node: add the task the gate builds

```
coa parcel add --project coanda --type task --title "<a small, real change>"
coa parcel set <id> objective --project coanda --text "<what it should do>"
coa parcel set <id> criteria --project coanda --item "<how to tell it is done>"
```

Adding the task starts a refine flow run on the owner's node, since the task type binds the refine flow
at refine and the task is unclaimed and the owner's own. Leave that run alone, and leave the task at
refine. Do not move it to build here: the move belongs to the machine that holds the claim. The daemon
pushes the task and the run within 15 seconds.

### 7. On the Windows machine: name this node's profiles for the project **(person at Windows)**

```
coa project set-profile coanda <claude-code-profile>
coa project module select-profile coanda software <github-profile>
```

The first names the agent executor's credential profile from `node.json`. The second is needed only
when the module's GitHub token comes from a profile rather than `gh`. Then confirm the task arrived:
`coa parcel show <id> --project coanda` prints it at refine. The owner's node pushes it within 15
seconds and this node fetches every 15 seconds, so it can take half a minute; until then the command
says no parcel matches the id, and so does the claim below, which looks the parcel up before it
fetches. Run it again until it prints the task.

### 8. On the Windows machine: claim the task **(person at Windows)**

```
coa parcel claim <id> --project coanda
```

It pushes the claim, fetches the owner's ledger, and prints:

```
Recorded this node's claim on parcel <id>; this node holds it.
```

When it says the claim is not yet held, it names why (a push or a fetch that failed, usually); run
the same command again once that is fixed. Go on only once it reports held.

Once the owner's node imports the claim, it stops the refine flow run it started on the task, with a
reason naming this node as the winner, and pushes the stop. This node starts no refine flow run of its
own for the task's creation.

### 9. On the Windows machine: move the task to build **(person at Windows)**

```
coa parcel move <id> build --project coanda
```

Until the owner's node's stop of its refine flow run has reached this node, the move is refused, because
that run is still live in this node's record and only a live flow run moves its parcel. Check with
`coa flow-run list --parcel <id> --project coanda`: once the refine flow run shows as stopped, run the
move again. This node fetches every 15 seconds, so the stop arrives within about half a minute of the
owner's node importing the claim.

The move starts the build flow run on the Windows machine, which holds the parcel. Follow it with
`coa flow-run list --parcel <id> --project coanda` and `coa flow-run show <flow-run-id> --project coanda`.
It ends with the outcome `pr-opened`, and `coa parcel show <id> --project coanda` prints the pull
request in the task's `pull-request` field. A flow run that pauses names its reason and the lever
that resumes it; fix the cause and run `coa flow-run resume <flow-run-id> --project coanda`.

### 10. On the owner's node: confirm it started nothing more

```
coa flow-run list --parcel <id> --project coanda
```

It lists the refine flow run the owner's node started when the task was added, stopped since the
claim, and the Windows machine's build flow run, imported from its ledger. The owner's node started
nothing after the claim: it does not hold the parcel, so its trigger loop starts nothing on it.

## Afterwards

The owner's node returns to its usual build by stopping this build's daemon and letting the usual
`coa` start its own: run `coa daemon stop` with this runbook's build, then any command with the
usual `coa`. Once this pull request merges, the usual build is rebuilt from the primary branch and
carries the join and the vouch itself. Nothing in the node home needs undoing: the owner root and
the vouch are records of the project, and the root key record is the owner's own.

## When the two nodes run different builds

A node stops importing a peer's records at the first line in a shape its own build does not write.
That is a line whose event type is one this build does not have, or a line whose data is not what
this build writes, member for member. The import stores nothing from that line on, so the origin's
later lines wait behind it until this node runs a build that writes that shape. During a node's
first join, `coa join` shows it as a `stopped:` reason on that origin's line, naming the line as an
earlier or a later shape. Once a node holds the project, `coa join` changes nothing and reports no
import, so the stop shows only in the daemon's log (`coanda.log` in the node home, or the console of
a foreground `coa daemon run`), as a warning that the import of that origin stopped at a line,
repeated each round the import tries again.

So after any change that adds, removes, or renames an event type, or adds, removes, or alters an
event's members, both nodes are rebuilt together from the same commit: stop each node's daemon,
build that commit on both machines, and start both daemons on the new build.

Before either node is rebuilt, both run on the earlier build with no work moving (no flow run
started, advanced, or resumed, and nothing recorded by hand) until each has imported what the other
published on that build. The order matters because the new build may refuse a line in the earlier
shape, and a line once published cannot be rewritten: a line the peer has not imported before the
rebuild could stop its import of that origin with no way to put the line right.

## When a vouch was a mistake

No command in this phase revokes a node or removes a vouch, and what a mistaken vouch costs depends
on whose key it names.

A vouch for a key nobody holds (a mistyped node id or key) grants nothing anyone can use. It is
recovered by giving the Windows machine a fresh home: stop its daemon, move its node home aside
(`%USERPROFILE%\.coanda`, or the directory `COANDA_HOME` names), and start again from step 1, which
makes a new node id and key for the owner to vouch for. The mistaken vouch stays in the project's
record and names a key nobody holds.

A vouch for a real key on the wrong machine is different, and these steps do not recover it. That
machine still holds the key the owner vouched for, so it stays trusted in the project and anything it
publishes is imported by the owner's node like any other vouched node's records. Resetting the
intended Windows machine's home does nothing about it. Undoing that vouch takes a revocation, which
this phase does not have, so stop the gate run there: stop the wrong machine's daemon so it publishes
nothing more, and treat the project's record as carrying a trusted node it should not until
revocation exists.
