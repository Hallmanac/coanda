# Getting started

Coanda is under construction. Phase 0 ships a binary, `coa`, that starts a daemon on your machine
and keeps its record in one SQLite file in your home directory.

```
coa project add try-coanda --repo git@github.com:you/try-coanda.git
coa parcel add --project try-coanda --type task --title "Try Coanda"
coa parcel list --project try-coanda
```

In a project with the software module switched on, which is the default, the second command does
more than record a task: creating a task starts the refine flow at once. The task type's only entry
stage is `refine`, and that stage binds the refine flow, so a refine flow run starts the moment the
task exists. Its first step makes a read-only checkout of the repo's primary branch, which fetches
that branch from the remote. Its next step is a refine agent session on Claude Code, which costs
money and runs as the paragraph below that begins "Agent steps run on Claude Code" describes; when
the refiner answers ready, a challenger session runs after it. The flow run then pauses at its
`decide` step and waits for a person. The task above has a title and no objective or criteria, so
expect the refiner to answer not-ready and the flow run to pause at `decide`. (In a project with
several repos, a task whose `repos` field names none pauses at the checkout step instead, before any
session runs.) `coa flow-run stop <run>` ends a refine flow run you do not want to go on, and the
repository's Rider run configurations, described in that same paragraph, pause every agent step at no
cost.

`coa attention list` lists the paused flow runs, and `coa flow-run list --parcel <task>` lists the
task's own. `coa flow-run show <run>` prints the steps the flow run entered with the refine step's
answer (and the challenge step's, when it ran), and `coa parcel show <task>` prints the task's fields
as they stand. While the flow run is paused, set the fields the refiner asked for with
`coa parcel set`, for example `coa parcel set <task> objective --text "<objective>"` and
`coa parcel set <task> criteria --item "<first>" --item "<second>"`, whose items replace the whole
list. Then answer the pause. `coa flow-run resume <run> --answer recheck` runs the refine step again on
the task's current fields, and the challenge step again when the refiner answers ready.
`coa flow-run resume <run> --answer finish` ends the flow run and leaves the task in refine with its
fields as they stand. Once the flow run has ended, `coa parcel move <task> build` starts the build
flow. That move is refused while the refine flow run is paused, and until the task's objective and
criteria are set.

The same pauses can be followed outside the terminal. `coa portal open` opens the portal, the node
owner's view of this node in the default browser: its projects, their flow runs and parcels, and what
needs a person, with a form that resumes a paused flow run with an answer. The portal's page is
built apart from the dotnet build, with the Node version that `portal/.nvmrc` names, by running
`npm ci` and then `npm run build` in `portal/`; the daemon serves the page only after the next `dotnet build` has copied that bundle beside
`coa`, and until then `coa portal open` is refused because the portal is not installed.
`coa window launch` prints the one shell line that starts the project's window; it does not start the
window itself, so run the line it prints. The window is the live session a person keeps open for a
project, and the project's paused flow runs are delivered to it.

A project records its name and the repos its work acts on, so a parcel can be created only in a
project that `coa project add` has registered. Registering it records one repo, at the remote
`--repo` names, stored as given, and named after the remote's last path segment, lowercased and
without `.git` (the remote above is the repo `try-coanda`); `coa project show` and `coa project list`
print each repo's name and remote. Registering the project makes the node's bare clone of the repo,
at `projects/<project>/repos/<repo>/` under the node home, without contacting the remote. Creating a task
then fetches the primary branch from the remote through the refine flow's checkout, as the passage
above describes, and the daemon's ledger export and import reach the remote on a schedule of their
own, as described below. The primary branch, the build and test commands, and the checks a merge waits for are not
the project's: they are settings of the software engineering module, which a project registered on
a node with the default configuration has switched on. `coa project add` needs none of them. When the
module's `primary-branch` setting names no branch for the repo, each step that acts on the repo uses
the branch the repo's remote reports as its default, read when the step runs, so a repo whose
default branch is the one its work lands on needs nothing set. Each build flow run then
works in a git worktree of that clone, at the flow run's work path under the node home, on a branch named
`coanda/<short parcel id>`, and its gates run the module's build and test commands there:
`dotnet build` and `dotnet test` unless they were set, and `coa project module show try-coanda software`
prints the two the gates will run.

A project whose work spans several repositories names each with its own `--repo`, as in
`coa project add site --repo git@github.com:you/web.git --repo git@github.com:you/api.git`, which
registers the repos `web` and `api` and makes a clone of each. Two remotes that would name the same
repo, such as one repository given twice or two repositories with one name on different hosts, are
refused, and so is a remote with a password or token in it; a refused registration registers nothing.
Every repo's remote receives the project's whole ledger, so register repos together only when
everyone who can read one of them may read all of it.

`--repo` is optional. Given no `--repo`, `coa project add try-coanda` registers the project with no
repos, switches on the same default modules, and makes no clone; `coa project show` and
`coa project list` say it has no repos. Coanda carries a project's record between nodes in its repos,
so a project with no repos keeps its record on this node alone, and its parcels cannot be claimed:
`coa parcel claim` refuses, saying the project has no repo to carry its ledger.

A module's settings can be given at registration, each with `--setting <module>/<name>=<value>`,
repeated for each one; the value is read as JSON when it is JSON and as text otherwise, the same way
`coa project module set` reads it:

```bash
coa project add try-coanda --repo git@github.com:you/try-coanda.git \
  --setting "software/build=dotnet build --configuration Release" \
  --setting 'software/primary-branch={"try-coanda":"trunk"}'
```

A setting the module does not declare, a setting of a module the registration does not switch on, or
a value the setting refuses registers nothing, and the command prints why; for a name the module does
not declare, it lists the names the module does. The line printed on success names each module the
project is switched on for and the `coa project module show` command that shows its settings.
`coa project module set` changes a setting later:

```bash
coa project module set try-coanda software test "dotnet test --no-build"
```

When the setting names no branch and the remote reports no default branch, or reports one whose name
holds anything but ASCII letters, digits, `.`, `_`, `-`, and `/`, the step pauses, and its lever
names the `coa project module set` command that sets `primary-branch`. When the remote cannot be
reached, the step pauses quoting git, and resuming the flow run performs it again.

A task records the repo it works in, in its `repos` field, which the software module sets to the
project's one repo the first time one of its steps acts on the task. Each of the two commands may
run for an hour; one still running then is ended, along with the processes it started that are
still its descendants, and the gates step fails as it would for a nonzero exit, so the work goes to
its fix lap. A process that detached from the command's process tree (an MSBuild worker node or the
VBCSCompiler server that `dotnet build` leaves behind, for instance) is not ended and may go on
running in the worktree. A project name that differs from a registered one only in letter case is
refused, because the node keeps each project's clone and work in a directory named after it. The daemon keeps its own files under `.coanda/` at the
worktree's root, so a commit that tracks `.coanda` in any letter case gets no worktree, and the
open-pr step pushes nothing when the branch's head, or any commit the push would send that origin's
remote-tracking refs in the clone do not already reach, tracks it, a check that guards against a forced
add of `.coanda` and is no boundary against anything that can write the clone's git directory. Either way the flow run pauses naming
the commit, how many paths it tracks there, and at most five of them. The worktree is
removed when the flow run ends or is stopped; the branch stays in the clone. Without `--project`, a command works in the project that
`COANDA_PROJECT` names, then in the one named after the current directory.

So `coa daemon run` (and the daemon `coa` starts for you) needs a few things before a build flow run
reaches its worktree step (the git and remote-access ones below apply from the refine flow's checkout,
the first step a new task's flow run takes), and a few more, described in the next paragraph, before it can finish: a
github.com remote and a signed-in GitHub CLI on the daemon's PATH. Git 2.31 or later has to be on
the daemon's PATH, along with whatever the project's build and test commands run (the .NET SDK for
the defaults). The daemon also has to reach the remote without anyone answering a prompt, because it
runs every git command with `GIT_TERMINAL_PROMPT=0` and `GIT_SSH_COMMAND=ssh -o BatchMode=yes`. For
an ssh remote, that means a key without a passphrase or one loaded in an ssh agent the daemon can
reach. `GIT_SSH_COMMAND` also overrides any `core.sshCommand` or `GIT_SSH` you set, so a key named
only there is not used; name it in `~/.ssh/config` instead, which still applies. The daemon also gives
every git command its own settings through `GIT_CONFIG_COUNT`, so settings you give git that way in the
daemon's environment do not reach its git commands; put any you need, such as a proxy, in a git
configuration file instead. Those commands read commits with replacement objects and grafts turned off and
without the commit-graph, so they ignore the clone's replace refs, its `info/grafts` file, and any commit-graph
file in its object directory. For an https
remote, a credential helper that already holds the credential works. When git or access to the remote
is missing, a refine flow run pauses at its checkout step, and when any of these is missing, a build
flow run pauses at its worktree step; either pause quotes git's own error.

The daemon also pushes to each registered repo's remote on its own, from the moment it starts:
every 15 seconds it writes the events it recorded in the project as signed lines on
`refs/coanda/nodes/<node-id>` and pushes that one ref, never a branch. A remote it cannot push to
gets a warning in the log each round. To keep a remote untouched while you try coanda, set
`"ledgerExport": false` in the [node configuration](node-configuration.md) before the daemon
starts. On the same schedule the daemon fetches the other nodes' ledger refs from each remote, one
fetch per clone every round, and a remote it cannot fetch from gets a warning each round too. The
fetch never writes to the remote; to stop it, for example while working offline, set
`"ledgerImport": false` as well.

A build flow run ends once its pull request is open. Its open-pr step pushes the flow run's branch to the
remote with git's own credentials, opens a pull request from it against the primary branch (or
reuses the open one that already has that branch as its head), records it in the task's pull-request
field, and moves the task to review; the merge is a flow of its own. So the remote has to be a
github.com repository, written as `https://github.com/<owner>/<repo>`,
`git@github.com:<owner>/<repo>`, or `ssh://git@github.com/<owner>/<repo>` (with or without `.git`),
and the GitHub CLI has to be on the daemon's PATH and signed in, because the daemon calls GitHub's
API with the token `gh auth token --hostname github.com` prints. Running `gh auth login` and then
`gh auth setup-git` covers both the token and the push. A project whose work should act as another
GitHub account selects a credential profile for the software module on this node instead: a directory
of its own inside `modules-private/software/` in the node home, holding the account's token in a file
named `github-token`, selected with `coa project module select-profile <project> software <profile>`. The
open-pr, gated-merge, and pull-request-diff steps then read the token from that file and nothing else,
and pause naming the setting when it holds none. The software module's base-move and review-request
checks, which watch for a moved base and a requested review and are not steps, read the token through the
same profile; when it holds none they pause nothing and try again at their next check. The profile covers the GitHub API alone: clones, fetches, and pushes
still use this node's own git credentials, whatever profile is selected. The worktree step fetches the flow run's branch
from the remote before it checks it out, so a branch someone updated there since the node last
pushed it (a reviewer's "Update branch" or committed suggestion) is built on, and a branch deleted
there is pushed again. When the node's branch and the remote's each have commits the other lacks,
and the remote's is still the commit this node itself last pushed for the task, the branch was
rewritten in the node's clone, as a rebase of your own leaves it, so the worktree step checks it out
as it stands and the build's push replaces the remote's. The node keeps that record in its clone's
configuration, never in a flow run's result, because a push another node made can reach the store
too. When the remote's is any other commit, or the node has no record of pushing the task's branch
(its last push came before the record was kept, or was made elsewhere), the worktree step pauses and
names how to reconcile them by hand in the node's clone. A branch still
checked out in the worktree of a flow run that has ended or been stopped is taken over: the step waits
for that flow run to finish with it, removes its worktree, and checks the branch out for itself. The push is
guarded by a lease on what the node last fetched or pushed, so a branch someone else updates on the
remote while a flow run builds is never overwritten: the flow run pauses instead, and the way out is to stop
it and start a new flow run on the parcel, whose worktree step fetches the remote's commits. Every other
failure (changes left in the worktree, a remote in another form, no token, a push or a request
GitHub refuses) pauses the flow run at its open-pr step with the reason, and a resume performs the step
again.

When the build flow run ends, the merge flow follows it on the same task and pauses at once, before
it looks at the pull request: a merge waits for a person. Read the pull request first (`coa parcel show`
prints the task's `pull-request` field), then run `coa flow-run resume <id> --answer merge` to merge it.
A resume with no answer pauses it again, and any other answer is refused. If you do not want it merged,
run `coa flow-run stop <id>` instead: the task stays open in review and the pull request stays
unmerged. A stopped flow run cannot be resumed, and a merge flow run you start by hand merges nothing,
so merging that task through Coanda later takes moving it back to build, which runs the build flow
again and a merge follows it.

Once you answer `merge`, the merge flow inspects the pull request and merges it through GitHub's API, never through auto-merge, and only
when the pull request is open against the primary branch, its head is the commit last pushed for
the task (by the build, or by a later rebase lap, after which it is the rebased commit), that head
is not behind the primary branch, GitHub reports it mergeable, and no check reported on that head
has failed or is still running. The merge then closes the task as completed. While checks are still
running it waits a minute and looks again, for twenty-three minutes in all, less a minute for each
rebase it made, and then pauses. A resume after that pause looks once more and pauses again if a
check is still running, so resume it once the checks have finished.

A project starts with the software module's `required-checks` setting unset, and the merge then
waits on every check GitHub reports on the head, whether a check run or a commit status. Right
after a push nothing may be reported yet, so a head with no check run and no commit status on it is
held for five minutes after the open-pr or rebase step recorded it, in case CI is still coming, and
merged once those five minutes have passed with nothing reported. That is how a repository with no
CI at all still merges. The rule cannot tell CI that has not started from no CI: a head whose CI
first reports more than five minutes after it was recorded is merged without that CI's result. The
five minutes are measured from the time the recording node's clock gave the result, so if that
node's clock runs behind the clock of the node inspecting the merge, the wait is shorter by the
difference, and if it runs ahead, the wait is longer, at worst until the merge pauses at the end of
its twenty-three minutes.

Once any check is reported, the merge does not wait for a check that has not been reported by the
time every reported one has finished, such as a check GitHub creates only after another one finishes
(a job that depends on another, or a workflow another one triggers) or a check from a slower
integration. Naming checks in `required-checks` is how a project makes the merge wait for those: a
named check holds the merge until it has succeeded, reported or not. Name the checks by the names
GitHub shows for them; for coanda's own repository those are its two CI legs:

```bash
coa project module set coanda software required-checks '["build-test (ubuntu-latest)", "build-test (windows-latest)"]'
```

The checks given replace the setting's list, and `coa project module show coanda software` prints them.

When the head is behind the primary branch, the merge rebases it rather than land a tree CI never
ran, whatever its checks report. It checks the branch out in a worktree of its own, rebases the
commit last pushed for the task onto the primary branch as a fresh fetch brings it, and pushes the result
with a lease that expects that commit on the remote. Then it waits a minute and inspects the pull
request again, holding it to the rebased commit and waiting for the checks on it, as it did on the
commit before. No review runs again: a rebase that applies cleanly is not a code change anyone
judges. A merge rebases at most three times, and a head still behind after that pauses. The merge
compares the head with the primary branch again right before it merges, but GitHub's merge takes no
expected base, so a commit that lands on the primary branch in the moment between that comparison
and the merge is still merged onto.

A rebase that stops on a conflict is aborted, the branch and the remote are left as they were, and
the merge pauses naming the files that conflict. Resolving a conflict is a code change, so it goes
through build, whose gates and three reviews run on it. Stop the merge flow run. Add a worktree of
`coanda/<short id>` from the node's clone, which the pause names, at a path of your own outside the
daemon's work paths; the clone is bare, so this is where you work. There, fetch the primary branch
and rebase the branch onto it, resolving the conflicts, without pushing. Remove that worktree, and
move the task back to build. The build's worktree step checks out the branch you rebased, because
the remote still holds the commit this node last pushed, and the build gates, reviews, and pushes it,
and a merge follows again. The rebase also pauses, asking you to stop the flow run, when its worktree
has changes, when the branch holds a commit neither the build nor an earlier rebase pushed, or when
someone else updated the branch on the remote. A rebase makes commits, so git needs a committer
identity for the user the daemon runs as. When git cannot determine one in the flow run's worktree
(no `user.name` or `user.email` in the repository's, the user's, or the system's configuration, and
none it can work out from the host), the rebase pauses before it changes anything. Set one as that
user with `git config --global user.name "<name>"` and `git config --global user.email "<email>"`,
then resume the flow run, and the rebase is performed again.

The rebase flow does the same rebase on its own: it rebases a task's branch onto its repo's primary
branch and pushes it, and nothing else. Start it with `coa flow start rebase --parcel <id>` once the
parcel has no live flow run. A paused flow run counts as live, so to rebase a task whose merge has
paused, for example, stop the merge flow run first. A rebase flow run is a chain of its own, which
has recorded no push of its own yet, so it rebases from the head the parcel's flow runs last
recorded as pushed, whichever flow run recorded it, and pushes with a lease that expects that head
on the remote. It pauses rather than overwrites
when the branch or the remote holds a commit nobody recorded, as the merge's rebase does, and when no
flow run on the parcel has recorded a pushed head at all. It does not start a merge, and it leaves the
task open. A merge flow run you start by hand afterwards, once answered `merge` at its hold, pauses at
its gated merge, because its own chain recorded no head for the gated merge to hold the pull request to.

The rebase flow also starts on its own, when the primary branch moves ahead of a task's pull request.
Every five minutes, on the node that watches the project, the software module checks each open task
that names a pull request in its `pull-request` field. It reports the task when GitHub shows that pull request open against the
repo's primary branch, opened from the task's own branch (`coanda/<short id>`, the one the build
pushes) in the same repository, and behind the primary branch. Only a task's own pull request on the
task's own branch is reported, so a pull request that no task names, or one a task names only so it
can be reviewed, is never reported. The report is a `software/base-moved` event, recorded once for
each commit the primary branch moves to, and the module's shipped trigger starts the rebase flow on
the task the event names. A task that holds a live flow run, such as a merge flow run still waiting
on its checks, gets no rebase flow run from that event, and the event is not acted on later: once
that flow run ends or is stopped, the task gets a rebase flow run from the trigger only when the
primary branch moves again. You can still start the flow by hand at any time the task has no live
flow run.

The lifecycle needs no configuring. The software engineering lifecycle is installed by default.

Agent steps run on Claude Code. With no configuration at all, the daemon runs each agent step as a
headless session of the `claude` executable it finds on the PATH, under whatever login that
executable already has, so install Claude Code and sign in to it before a flow run reaches its first
agent step. What a node runs its agent steps with is configured once per node, in `node.json` in the
node home: the executor (`claude-code`, with an optional path to the `claude` executable), and the
credential profiles a project can name with `coa project set-profile`.
[Node configuration](node-configuration.md) describes the file. An agent step's session can run `coa` itself, as a
principal bound to its own flow run; [how a session talks back](node-configuration.md#how-a-session-talks-back)
names the variables it is given. The repository's Rider run
configurations use `.coanda-dev` as their node home, and its checked-in `node.json` names the
`scripted` executor, so an agent step run from them pauses at no cost instead of starting a Claude Code
session; change that file to `claude-code` to run real sessions there. The worktree, gates, and
open-pr steps are real even there: a build flow run fetches from the project's remote, runs its build and
test commands, and pushes and opens its pull request on GitHub, so the prerequisites above apply to
that home too. A flow run there pushes a real `coanda/<short id>` branch and opens a real pull request on
the project's remote, and once you answer `merge` at the hold of the merge that follows and the checks
the project names pass, that merge merges it.
The ledger export is on there too: within 15 seconds of a project's first event, the daemon writes
`refs/coanda/nodes/<node-id>` in the project's clones and pushes it to each repo's remote, and a push
that fails is logged as a warning every round. Register a scratch repository in that home rather than
one whose pull requests other people watch, or add `"ledgerExport": false` to that `node.json` to keep
the ledger ref off the remote. The ledger import is on there as well: at start and every 15 seconds
after, the daemon fetches the other nodes' ledger refs from each repo's remote, one fetch per clone
every round, and a fetch that fails is logged as a warning every round. Turning the export off leaves
the import on, so working offline, or against a remote you hold no credentials for, also takes
`"ledgerImport": false` in that `node.json`.

If you ran a build from before phase 3's gate, its record may hold shapes this build no longer reads,
and the daemon refuses to start on it, naming the commit whose build rebuilds it; the steps are in
[Rebuilding the record](rebuilding-the-record.md).

If you ran any build from before the stage and step names, its record does not carry over, and the
daemon refuses to start on it, naming the file. Move the home aside (for example
`mv ~/.coanda ~/.coanda.pre-stage`) and run the commands above again; a fresh home is created on
the first start. The commands changed with the names: `coa flow list` lists the flows,
`coa flow start <flow> --parcel <id>` starts a flow run, `coa flow-run list` and
`coa flow-run show` read flow runs, and `coa parcel add --stage <stage>` and
`coa parcel move <id> <stage>` name a stage. The API serves flows under `/flows` and flow runs under
`/flow-runs`, so a script written against the earlier names needs the new ones;
[the naming notes](design/naming.md#commands-and-the-api) map the old names to these, and
[the overview](overview.md#operating) has the full list of commands. Separately, and more recently,
`coa parcel add` needs `--type`: it no longer creates a task when the type is left out, and instead
refuses, creates nothing, and lists the types the project holds (the same ones `coa type list` prints).
