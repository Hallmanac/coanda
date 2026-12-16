# Node configuration

A node reads one configuration file, `node.json` in its node home (`~/.coanda/node.json`, or the
directory `COANDA_HOME` names). The daemon reads it once, when `coa daemon run` starts, which is
also what `coa daemon start` launches. A change takes effect at the next start; nothing reloads it
while the daemon runs.

The file is optional. Without it, the daemon runs every agent step on Claude Code, starting the
`claude` executable it finds on the PATH, holds no credential profiles, exports and pushes its
ledger, fetches and imports its peers' ledgers, switches each project registered on the node on
for the software module, and watches every project it holds.

```json
{
  "executor": "claude-code",
  "claudeExecutable": "/opt/claude/bin/claude",
  "profiles": {
    "claude-code": [
      { "name": "work", "configDirectory": "/Users/you/.claude-work" },
      { "name": "personal", "configDirectory": "accounts/personal" },
      { "name": "ci", "apiKeyHelper": "op read op://ci/anthropic/api-key" }
    ]
  }
}
```

## The executor

`executor` names the executor agent steps run through, by key, and it is required when the file
exists. There are two keys:

- `claude-code` runs each agent step as a headless Claude Code session: a `claude` process in print
  mode, started in the flow run's work directory under the node home. `claudeExecutable` is optional
  and names the executable to start. A bare name such as `claude` is looked up on the PATH of the
  daemon's environment when an agent step spawns; a path is used as given, and a relative one is
  resolved against the node home. Without it, the daemon starts `claude` from the PATH. On Windows,
  name the native `claude.exe`: a `.cmd` or `.bat` file is refused when an agent step spawns, because
  it would run through a command interpreter, and the flow run pauses naming the path.
- `scripted` runs a scripted executor with no entries, so every agent step pauses. It takes no
  `claudeExecutable`.

### How a Claude Code session runs

Each agent step's session gets the agent's persona as the text appended to Claude Code's system
prompt, the model and effort its model spec names, and exactly the tools its tool set maps to (read
to Read; search to Glob and Grep; edit to Edit and Write; shell to Bash; web to WebFetch and
WebSearch), all of them pre-approved. Any call that would need a permission answer is denied rather
than left waiting, whatever your own Claude Code settings say. The tools are pre-approved by
permission rules inside the settings document the daemon passes the session inline (its
`permissions.allow` list), not by a command-line flag, so a Claude Code that skips that document
approves none of them and refuses any call that needs approval. Claude Code 2.1.318 still runs the
calls it needs no approval for, which are reads that stay inside the work directory, and the tool
guard allows those too. No user, project, or local settings,
hooks, or MCP servers are loaded, and automatic memory is off, so a session never reads or writes
your own Claude Code configuration. The repository's `CLAUDE.md` and `AGENTS.md` are not loaded
either (seen with Claude Code 2.1.318), so a session reads the project's guidance only when its
persona tells it to, as every shipped agent's persona but `reviewer-assigned`'s does. That reviewer
reads a pull request someone else wrote, so its persona treats the repository's instruction files in
its work path as part of the change under review, never as guidance.

A session runs only when its Claude Code applied that settings document, because the document is
what carries the session's tool guard and its tool approvals. Claude Code skips the whole document,
hooks included, when it holds a value that version rejects, and then runs the session anyway: it
prints no warning in the stream mode the daemon uses and exits as though nothing were wrong. So the
document also registers a session-start hook, run as `coa settings-evidence`, that prints a fixed
marker on its standard error, which Claude Code quotes on the session's output stream before the
session's init event. While the daemon waits for a process of the session, the spawn's or a
resume's, it reads the transcript every 50 milliseconds. A process whose init event comes without
the marker, or that ends printing neither, has not applied the document: the daemon stops it at
once if it is still running, collects no answer from it, and the agent step pauses saying that the
session's settings document, and with it its tool guard, was not applied. The reason names the
Claude Code version the init event reports, or, when the process printed no init event, says so and
quotes the last line of its error output. A session the daemon reattaches after a restart is checked
the same way, from its transcript, before any answer is collected from it. The one exception is a
session that a daemon from before this check started: its settings document never registered the
hook, so the daemon that reattaches it after an upgrade does not look for the marker. A managed
settings policy that turns hooks off also stops the hook, so under such a policy every session is
stopped and paused this way even though Claude Code applied the document.

A session adds no attribution to the commits or pull requests it makes: no `Co-Authored-By`
trailer on a commit and no generated-with line in a pull request's description. The daemon's
settings for the session turn both off (Claude Code's `attribution` setting, with an empty
`commit` and `pr`), and your own Claude Code settings cannot turn them back on, because none of
them are loaded. Only a managed settings file can, since managed settings outrank the daemon's.

Before each spawn the daemon writes `.coanda/parcel.md` (the parcel record) and `.coanda/prompt.md`
(the context the step carries) at the root of the work directory, and the session's persona as
`.coanda/persona.md`. It writes them fresh at every spawn, writes the persona again before the
retry resumes the session, and never reads any of them back.

When a step declares a session source, the daemon also copies the kept prompt and transcript that
source gives into `.coanda/sessions/` in the work directory, as `source-<n>.prompt` and
`source-<n>.jsonl` for the source at position `n`, and only when a file's uncompressed content matches
the hash its answer recorded. That folder holds those copies and nothing else: before every spawn the
daemon removes it, without following any link at or inside it, and writes it fresh and owner-only.
A resume does not rewrite it.

When a session's agent names skills, the daemon also writes each skill's whole folder, as the
module that ships it holds it, into `.coanda/skills/<skill>/` in the work directory, beside the
session's other files. That folder, the session's skills root, holds the session's skills and
nothing else: the daemon removes whatever is in it and writes it fresh before every process of the
session (the spawn, the retry's resume, and a resume after a daemon restart, which reads the skills
back from the session's record), removing any link the session left there rather than writing or
deleting through it. The persona file then ends with a `# Skills` section that names each skill and
the path of its `SKILL.md` relative to the work directory, and tells the session to read a skill's
`SKILL.md` before it does work that skill covers. That is the only way a session gets its skills:
Claude Code is passed no plugin directory, and the `Skill` tool is never in its tool list, so a
session can invoke neither its own skills nor the ones Claude Code ships as skills (confirmed
against Claude Code 2.1.329, where the tool is absent unless the tool list names it). A process
whose skills cannot all be written is not started, and the flow run pauses naming the skill, with
performing the step again as the lever. A skills root an earlier agent step of the same flow run
left behind stays in place for a later step whose agent names no skill; nothing loads it, and that
step's persona does not name it. Each session's
stream output is kept as a transcript in `transcripts/<project>/<flow run id>/` under the node home,
outside the work directory, and beside it the session keeps its prompt: everything its processes
were given on standard input, the first prompt and then the retry message when there was one, in
the order they were sent. Once the session has been stopped, both files are kept only
gzip-compressed (`<session>.jsonl.gz` and `<session>.prompt.gz`), readable by you alone. The
event that records an agent step's answer carries the SHA-256 hash of each file's uncompressed
bytes (`sha256:` and 64 lowercase hexadecimal characters), so either file can be checked against
it. An agent step that gives no valid answer after its one retry pauses with the compressed
transcript's path as its lever, and its pause carries the same two hashes.

Each session runs under a spend cap: what is left of the flow run's budget, or of its chain's budget
when that is smaller. Claude Code checks the cap between turns, so one turn can go past it. A
session that ends with an error (its spend cap reached, or no login) is not retried; the flow run pauses
quoting the error, and what the session spent is still recorded on the flow run.

Stopping the daemon does not end a Claude Code session it is running. Each session's process is
started apart from the daemon: it reads its prompt from a file, writes its output straight into
the transcript, and is in a process group of its own (on Windows, it has a hidden console of its
own), so neither the daemon's exit nor an interrupt you type in the daemon's terminal reaches it.
The daemon keeps a record of each running session in `sessions/` under the node home. When the
daemon starts again, a flow run whose agent step was running reattaches its session: the daemon collects
the session's answer, retrying it once if it is invalid, and records it with what the whole session
spent, without launching the agent again. A session the daemon stopped during its retry is not
retried a second time, and the turn before the retry counts toward what it spent. The agent step's
wall-clock limit still runs from when its session was launched. A session that finished while the
daemon was down is collected the same way, even when the limit has passed since: it ran no longer
than it did, so its answer is recorded. Only a retry it would need is refused once the limit has
passed, and the flow run then pauses on the limit.
When the session cannot be found again (its process exited without an answer, its record could not
be read, or the daemon stopped before it recorded the session), the flow run pauses saying that the
session was lost and its usage was not observed, and resuming the flow run performs the step again with
a new session. A session lost during its retry is the exception to that last part: its record kept
what the turn before the retry spent, and the pause records that usage. When reattaching a session
fails outright, or its launch did not record the agent and model to record its answer with, the
daemon stops the session before the flow run pauses, so it does not go on running unobserved. A session
whose record could not be read cannot be stopped this way, because nothing says which process is
its own. At start, the
daemon also stops every recorded session that no running flow run is waiting on, and a session a
flow run was waiting on when you paused or stopped that flow run before the daemon reattached it.

The daemon removes from a session's environment the variables an enclosing Claude Code session sets
for itself, so a daemon started from inside Claude Code runs its sessions as independent ones. It
also removes `CLAUDE_CODE_SAFE_MODE` and `CLAUDE_CODE_SIMPLE`, which would make Claude Code skip the
session's tool guard.

### How a session talks back

A session reaches the daemon that spawned it through `coa`, as a principal of its own. Every process
of a session, the retry's included, starts with these variables set:

| Variable | Holds |
| --- | --- |
| `COANDA_SESSION_TOKEN` | A session token issued for this flow run and this launch of the agent step |
| `COANDA_HOME` | The node home of the daemon that spawned the session |
| `COANDA_SESSION_HOME` | The same node home, naming the one daemon the session token belongs to |
| `COANDA_PROJECT` | The flow run's project, which `coa` uses when no `--project` is given |

The directory that holds the `coa` executable running the daemon goes first on the session's
`PATH`, so the session runs `coa` by name. When `COANDA_SESSION_TOKEN` is set and `coa` is reaching
the node home `COANDA_SESSION_HOME` names, it presents that token instead of the daemon token, and it
never starts a daemon: if none answers, it says that the daemon which started the session is not
running. Pointed at any other node home (a session that sets `COANDA_HOME` to a scratch home, or
a test suite that starts its own daemon on a throwaway one), `coa` never sends the session token and
works as it does outside a session, so the token only ever reaches the daemon that issued it.

The token makes the call an Agent-role principal bound to its flow run and its launch. A session reads,
moves parcels, sets fields, and drafts project definitions only in the project its session is bound
to: the same call naming any other project is refused, and listing projects answers only that one. The
daemon's own Agent-role principals carry no session and act in every project. The flow run
recording entries (a step, a launch, the session a launch returned, an answer, the usage a session
reported, a result, a pause, an end) are open to it only on its own flow run, and only while its launch
is the one the flow run expects. It can never start or follow a flow run directly. A parcel move it makes
can still start one, as any parcel move can: moving a parcel into a stage its type binds to a
flow starts that flow's flow run under the binding's principal, not the session's. The
token resolves until the launch's answer is recorded, its flow run pauses, stops, or ends, or the
agent step launches again; after that it is refused like any token the daemon did not issue, even
once the flow run is resumed. The daemon keeps only the SHA-256 hash of each token, in its store, bound
to the token's project, flow run, and launch; the daemon never writes the token itself to disk.

Because the binding is in the store, a token survives a daemon restart. When a restarted daemon
reattaches a session, the token the session's running process was started with resolves again,
under the same rule as before the restart, so that process's `coa` calls reach the new daemon as
the same principal. The restarted daemon also issues the session a new token for the same launch,
and a process the reattached Claude Code session starts after the restart, such as its retry,
carries that new token rather than the one its first process was given. Every token for a launch is
removed from the store when its agent step ends, unless a daemon stop ended it, and the daemon's next
start removes any token whose launch its flow run no longer expects.

The token governs what a session's calls may record. It does not confine the session's process,
which runs as your user and can read whatever you can; the tool guard below keeps the session's own
tool calls out of the node home and your Claude Code configuration.

### What a session's tools cannot reach

Every Claude Code session carries a tool guard: a pre-tool-use hook, run as `coa tool-guard`, that
Claude Code calls before every Read, Edit, Write, Glob, Grep, and Bash call. It refuses the call when
a path the call names is one of these directories, is inside one, or contains one:

- the node home, so its token file, database, log, clones, and other flow runs' work directories;
- the config directory of every credential profile in `node.json`;
- the default Claude Code config directory: the `CLAUDE_CONFIG_DIR` the daemon inherited, or
  `~/.claude` when it inherited none, whatever profile the session runs under;
- when the daemon inherited no `CLAUDE_CONFIG_DIR`, Claude Code's global config file `~/.claude.json`
  and its backup `~/.claude.json.backup`, which sit beside `~/.claude` rather than inside it and hold
  your account details, your user-scope MCP servers, and any API key stored there. With the variable
  set, that file lives inside the config directory and is covered by it;
- on macOS and Linux, the directories Claude Code binds sessions' inboxes in, described under
  messages between Claude Code sessions below.

Two directories inside those stay open: the session's own work directory, and the directory Claude
Code keeps for the session's own conversation (`projects/<encoded work directory>/<session id>` in
the config directory the session runs under, beside its transcript). The guard reads the file path of
a Read, Edit, or Write, the path of a Glob or Grep, and the pattern of a Glob as Claude Code itself
opens them, in every session, confined or not. Claude Code 2.1.329, the version this was confirmed
against, trims the white space around such a path, expands only a leading `~` or `~/` to your home
directory, takes `$NAME`, `${NAME}`, and `~NAME` as written rather than as a variable or a user's
home, and collapses `.` and `..` by name before it follows any link. So `$PWD/../..` climbs out of
the work directory as written, and so does `link/../..` for a link pointing deeper inside it. The
guard also judges each such path with `~` and the session's variables expanded, and refuses the call
when either reading reaches a protected place. Expanding variables is otherwise only how the guard
reads a Bash command: it reads every word of one that looks like a path after expanding `~` and the
session's variables as its shell would (`$PWD` is the directory the shell is in at that point, and a
variable the session does not define is empty). A relative word in a command is judged against each
directory a `cd` or `pushd` earlier in the command may have moved the shell to, and against the
directory the call runs in as well, unless the word's command is joined to the `cd` by `&&`; the
destination of a `cd` is judged too, and a bare `cd` goes to your home directory, which holds the
node home. A `cd`, or zsh's `chdir`, is recognised behind shell keywords such as `then` or `{` and
behind `builtin`, `command`, and `eval`; its options are read as the shell reads them, with
backslashes removed, so `cd -\P` is a bare `cd`. After a `popd`, or a `pushd` that
rotates the directory stack, a relative word is judged against every directory the shell has been in
during the command. Every word is judged both as written and with its backslashes removed, as the
shell reads it outside quotes. The guard refuses a call that depends on `$OLDPWD`, `cd -`, or `~-`,
since it cannot know the shell's previous directory; on a `~NAME` lookup, since it cannot know
another user's home or a zsh named directory; on zsh's two-argument `cd OLD NEW`, which replaces
part of the current directory's name; on a `cd +1` or `cd -1`, which zsh reads as a place on the
directory stack and bash as a directory's name; on a `cd -e` or another option only bash knows, which
zsh reads as a directory; and on a `cd` into a process substitution. A word such as `-x`, `+x`, or
any word after `--` is a `cd`'s directory, as zsh reads it. A redirection's words and a comment's are
not read as a `cd`'s directory, so `cd src 2>/dev/null` and `cd src # enter it` move the shell to
`src`. In a command holding a quote, a backslash, or `${`, the guard cannot tell them from
arguments, and the same is true anywhere of a number of more than one digit or a `{NAME}` written
right before a redirection, which bash reads as a descriptor; the guard reads such a `cd` both ways
and refuses it when the two readings move the shell to different places. A word or a Glob pattern
with braces is judged as each word its brace expansion gives, since a choice may climb, hold several
components, or be an absolute path; one that expands to more than 256 words is refused. A path with a
wildcard is judged by the highest directory it may reach: the part before its first wildcard, climbed
once for each `..` after it (and each `.*` or `.?`, which some shells match to `..`) beyond the
levels its other components descend, where `**` counts as descending none. A Bash word, a file
tool's path, and a Glob's or Grep's path is also judged as written, with every component and every
link in it resolved, since Claude Code opens a file tool's path as the name it is and a shell opens a
quoted wildcard, or a pattern that matches nothing, the same way; the call is refused when either
reading refuses, so a link named `notes[1].md` is judged where it leads. On Windows it also reads a Git Bash drive path such as
`/c/Users/me` as `C:\Users\me`. It resolves symbolic links before it compares, and on macOS and
Windows it ignores case. A file tool's path is resolved both ways in every session, confined or not:
with `.` and `..` collapsed by name before any link is followed, as Claude Code opens it, and, on
macOS and Linux, with each link followed before a later `..`, as a shell hands a path to a program.
A refused call reaches the session as an error saying why.

In a session whose agent names skills, the guard also refuses an Edit or Write whose path is at or
inside the session's skills root, `.coanda/skills/` in the work directory, whether or not anything
exists there yet, and in either reading of the path described above, so a session cannot rewrite or
add to the skills it is told to follow. It reads the skills as freely as any other file in the work
directory. A Bash command that names the skills root is not refused, since a session's shell may run
a skill's own scripts; whatever it leaves there is replaced before the session's next process.

The guard also refuses a command that may change where a later `cd` goes in a way it does not
follow:

- one that may set `CDPATH` (or zsh's `cdpath`), the directories a `cd` searches for a relative
  directory;
- one that may turn on the option `AUTO_CD`, `CDABLE_VARS`, or `PUSHD_TO_HOME`, named in any case
  and with any underscores, or through the letters `J`, `T`, and `D` zsh's `set` and `setopt` take
  for them;
- an assignment to a variable whose name the shell expands, such as `${v}PATH=x`, or a zsh
  `${(P)v::=x}`, either of which may set `CDPATH` without naming it.

Only the shell sets its own variables and options, so a word that merely mentions one of those names
is allowed when it is the plain name or argument of a program the shell starts, in a command with no
`$` or backtick in any of its words: `grep -rn CDPATH src` and a `git commit -m` whose message names it
both run. The same word is refused before a command's name, as an argument of a shell builtin such as
`export`, `setopt`, or `echo`, behind `eval`, right after a `(` (which may open an arithmetic
`(( CDPATH = 1 ))` or `$(( … ))` that assigns it), or anywhere on a line that defines a function or
an alias. When the daemon
itself runs with a non-empty `CDPATH`, every `cd` or `pushd` to a relative directory the shell would
look up in it is refused, which is any relative directory not starting with `./` or `../`: write
`cd ./src` rather than `cd src`, or unset `CDPATH` in the environment the daemon starts from.

The guard keeps an agent's ordinary tool calls away from those files. It is not a sandbox. A program
a command starts reads what it likes (`git` reads the clone, and `coa` reads `daemon.json` for the
daemon's port), and a command written to evade the guard can. The hook is passed inline on Claude
Code's command line with hooks explicitly left on, so your own settings files cannot switch it off,
and a guard that cannot run blocks the call rather than letting it through. A session whose Claude
Code skipped the document that carries the hook is stopped as soon as its stream shows it, as
described under how a Claude Code session runs. Managed settings that disable hooks outrank
everything else, so they switch off the guard and the session-start hook alike; the daemon then
sees no marker and stops every session rather than letting one run unguarded.

### Messages between Claude Code sessions

Claude Code gives every session that is not in bare mode an inbox that other local sessions can
post messages into. The daemon uses it in one direction only. Its executor can post a message into
the inbox of a live session it did not start, such as a window you opened, through a send-only
handle that names the socket path and token that session exports. It never reads from, continues,
or ends a session through such a handle, and never lists one. It writes the message and closes the
connection, and Claude Code tells a sender that is not itself a session nothing more, so the daemon
counts a message as sent once it is written whole and does not learn whether the session delivered,
held, or refused it. A send fails, and is not retried, when nothing listens at the socket, when the
inbox closes the connection before the whole message is written, or when the message is longer than
the 1,048,576 characters the inbox reads. On Windows, where the inbox is a named pipe, such a send is
refused.

Every session the daemon spawns refuses those messages: its settings document sets
`crossSessionInbound` to `refuse`, so a message another session posts into its inbox is dropped
without reaching it. A managed settings file outranks that value, as it does the rest of the document.

A spawned session's shell is also kept from posting into another session's inbox, as far as the tool
guard can keep it. Claude Code exports its own inbox's socket path and token to every Bash command,
and the directory that socket sits in holds every other session's socket, which takes no token on
macOS and Linux. So every process of a session starts with `CLAUDE_ENV_FILE` naming
`sessions/inbox-variables.sh` under the node home, a script Claude Code sources before each Bash
command and which unsets both variables, and the tool guard refuses a path in each directory Claude
Code binds inboxes in: `cc-socks` under `$XDG_RUNTIME_DIR` or `$CLAUDE_CODE_TMPDIR` when the daemon
inherited either, `/tmp/cc-socks`, `/tmp/cc-socks-` followed by your user id, and on Linux
`/run/user/` followed by your user id and `/cc-socks`, the directory a session started from a login
session binds in, even when the daemon itself was started without `XDG_RUNTIME_DIR`. A
`CLAUDE_CODE_TMPDIR` set only where another session was started, and not where the daemon was, is
not known to the daemon, so that session's inbox directory is not guarded. Since the guard
also refuses a path that contains one of them, a command naming `/tmp` itself, such as `ls /tmp`, is
refused too. As with the rest of the guard, a command that builds such a path while it runs still
reaches it; a confined session has no shell. All of this was confirmed against Claude Code 2.1.329.

### What a confined session may reach

An agent definition may declare itself confined (`"Confined": true`). A confined agent's session
gets a narrower version of everything above, at its spawn, at every retry, and at a resume after a
daemon restart, which reads the confinement back from the session's record:

- It is offered Read, Glob, Grep, Edit, and Write, and only those of them its tools name. It never
  gets Bash, WebFetch, or WebSearch, in its tool list or its pre-approvals, even if a stored
  definition names `shell` or `web`.
- Its tool guard is registered for every tool call, not only the six above, and refuses a call to
  any tool other than those five.
- Every path a Read, Edit, Write, Glob, or Grep call names, once links are resolved as above, must
  lie inside the session's work directory or inside its own conversation's directory. Anything
  else is refused, wherever it is, not only the node home and the config directories.
- Both readings of such a path described above, the one Claude Code opens and the one with its
  variables expanded, must lie inside one of those two directories.
- Its environment holds only the inherited variables on a short allowed list (the Claude Code
  adapter's `ConfinedEnvironmentVariables`): the path, the home directory, the user's name, the
  temporary directory, the locale, `CLAUDE_CONFIG_DIR`, the credential variables, the proxy
  variables and `NODE_EXTRA_CA_CERTS` that Claude Code's own calls to its API need behind a proxy,
  `DOTNET_ROOT` and its architecture-specific forms that `coa` needs to find its runtime, the
  Windows system variables a process needs, and `CLAUDE_CODE_GIT_BASH_PATH`. A token such as
  `GH_TOKEN` in the daemon's environment does not reach it, and neither does a variable that
  chooses another API provider or endpoint, such as `ANTHROPIC_BASE_URL`. The spawn still sets a
  profile's config directory and `CLAUDE_ENV_FILE` (described under messages between Claude Code
  sessions), and puts the directory holding `coa` first on the path. It sets no
  session token, node home, or project, since a confined session has no shell to run `coa` in.

A confined session whose agent names skills gets them under exactly this confinement: the same
five tools and the same path rule, since its skills root lies inside its work directory. It may read
every file of its skills and, as any session naming skills, may not Edit or Write inside its skills
root.

A Glob or Grep walk does not follow symbolic links in Claude Code 2.1.328, the version this was
confirmed against: a link inside the work directory to a directory outside it is not searched
through. A Read through such a link is judged where the link leads, and refused.

## The ledger export

While it runs, the daemon writes the events it recorded in each project as signed lines on
`refs/coanda/nodes/<node-id>` in every clone of the project's repos, and pushes that ref alone to
each repo's remote. It does this once at start and then every 15 seconds; a round with nothing new
contacts no remote. A push that fails, for want of credentials or because the remote is read-only,
is logged as a warning and tried again the next round.

`ledgerExport` turns this off when it is `false`; it is `true` when left out. With it off, the
daemon writes no line, writes no ref, and pushes nothing, so a node trying coanda against a real
remote can keep that remote untouched by anything but the branches its flow runs push. The events
are kept in the store all the same, and the first daemon started with the export on writes and
pushes every one of them.

```json
{
  "executor": "claude-code",
  "ledgerExport": false
}
```

## The ledger import

While it runs, the daemon also fetches every other node's ledger ref, `refs/coanda/nodes/*` but its
own, from each repo's remote into the project's clone of that repo, and stores each new line that
verifies and is signed by a key the project's identity records allow. It does this once at start and
then every 15 seconds, and unlike the export it contacts each remote every round, one fetch per clone,
whether or not anything is new. The fetch reads only those refs; it never fetches a branch or a tag
and never writes to the remote. A fetch that fails, for want of credentials or because the remote
cannot be reached, is logged as a warning and tried again the next round. An event stored from a
peer's line is that peer's work: the daemon starts no flow run on it and advances none it started.

`ledgerImport` turns this off when it is `false`; it is `true` when left out. With it off, the
daemon fetches nothing from the remote and stores no peer's line, so a node running offline, or
against a remote it holds no credentials for, logs no warning about it every round. A node with no
root key record for a project imports nothing from another node in that project either way, and
says so in one warning for that project the first round it finds another node's ref, not again while
the daemon runs.

```json
{
  "executor": "claude-code",
  "ledgerImport": false
}
```

## Credential profiles

`profiles` is optional. It holds named credential profiles per vendor, and the only vendor a profile
may be held under is `claude-code`. Each profile has a `name` and exactly one of these:

- `configDirectory`: a Claude Code config directory, the login state a spawn runs with, which the
  session receives as `CLAUDE_CONFIG_DIR`. A relative path is resolved against the node home, never
  against the directory you ran `coa` from, so `accounts/personal` above means
  `~/.coanda/accounts/personal`. A leading `~` is not expanded. Log in under the directory once,
  by running `claude` with `CLAUDE_CONFIG_DIR` set to it. A login made without that variable does
  not count: on macOS, a profile naming the default `~/.claude` explicitly reports that it is not
  logged in (seen with Claude Code 2.1.318).
- `apiKeyHelper`: a command that prints an API key, which the session receives as Claude Code's
  `apiKeyHelper` setting. The command must obtain the key from somewhere else, such as a password
  manager, and print it. It must never contain the key itself, because this file is not a secret
  store.

When a spawn runs under a profile, its environment holds none of the credential variables Claude
Code would prefer to the profile (`ANTHROPIC_API_KEY`, `ANTHROPIC_AUTH_TOKEN`,
`CLAUDE_CODE_OAUTH_TOKEN`, and the like), even if the daemon inherited them. A spawn with no profile
runs with the daemon's environment and whatever login the `claude` executable already has, except
that a confined session runs with only the variables on its allowed list (see what a confined
session may reach, above), which carries the credential variables it inherited.

Profile names are compared exactly, after surrounding spaces are trimmed, so `work` and `Work` are
two profiles, and two entries named `work` and ` work` under one vendor are a duplicate.

The file holds paths and commands only. Nothing at start reads a config directory or runs a helper
command, and neither is checked for existence.

## Default modules

```json
{
  "executor": "claude-code",
  "defaultModules": ["software"]
}
```

`defaultModules` is optional. It holds the names of the modules a project registered on this node is
switched on for, each one a module's name (lowercase letters and digits in runs joined by single
hyphens) and none named twice. A project registered through `coa project add`, or any other call to
`POST /projects`, is recorded as switched on for exactly the modules the list names and for no others.
An empty list, `"defaultModules": []`, is allowed, and a project registered on that node is switched
on for no module. When the list is left out, or the file is missing, a project is switched on for the
software module alone.

The daemon reads the list when it starts, so a change applies to the projects registered after the
next start. It also applies to a project registered before modules existed whose modules were never
recorded: the daemon switches that project on for the listed modules at start. A project whose modules
are already recorded keeps them, whatever the list says; `coa project module` changes them.

Every name in the list must be a module the starting daemon hosts. A name it does not host stops the
start, and the refusal lists the modules it does host. `coa daemon run` hosts the software, record,
and evals modules today, so a node starts with a list naming any of them, or with `[]`.
Leaving the list out means `["software"]`, so the record module, which ships the `decision`,
`lesson`, and `distillation` parcel types, the `distill` agent and flow, and the `distill-on-build-end`
trigger, which distills at most 4 `build` flow run ends on a task an hour in a project (a ceiling of
about 96 distill flow runs and about 192 US dollars a day, as `src/Coanda.Modules.Record/README.md`
explains), and the evals module, which ships the `evaluation` parcel type, the `judge`
agent and flow, and the `judge-on-end` trigger, which judges at most one `build` flow run end an hour
in a project (a ceiling of about 24 a day, as `src/Coanda.Modules.Evals/README.md` explains), are each
off for a new project unless the list names it or `coa project module` switches it on. Before
switching the evals module on, know that every rationale the judge writes is kept for good on the
project's ledger and on any remote that carries it, which may be public.

`coa project add` sends only the settings given with `--setting`, by the names each module declares.
A registration that carries a setting of a module it does not switch on is refused and registers
nothing, so on a node whose list leaves a module out, a registration names none of that module's
settings.

## Watched projects

```json
{
  "executor": "claude-code",
  "watchedProjects": ["coanda"]
}
```

`watchedProjects` is optional. It holds the names of the projects this node watches. An entry names a
project when, trimmed of surrounding whitespace, it equals the project's name without regard to letter
case. A name that no project on the node has is accepted, so a node can be configured before it
registers or joins the project the name is for. An empty list, `"watchedProjects": []`, is allowed,
and that node watches no project. When the list is left out, or the file is missing, the node watches
every project it holds.

For a project it watches, the daemon hands each module switched on for the project the watches the
project's triggers compile to for that module, and accepts the external events the module records in
it. For a project it does not watch, the daemon sends each of those modules an empty set of watches in
place of the compiled one, which clears any set it sent earlier, and refuses an external event a
module records in the project before anything is recorded, naming the project and this setting. The
setting changes only what a watch request carries, never which projects a module is sent requests
for. It does not touch an external event recorded by anyone other than a module, such as the owner
recording one by hand.

The daemon reads the list when it starts. Once the list is given, a project registered or joined later
is not watched until the list names it and the daemon restarts.

An outside event is meant to be recorded once in a project, but each watching node records what its
own modules see. Two nodes that both watch a project each record the same outside event, and each one
creates work from it. So of the nodes holding one project, exactly one should watch it. Nothing checks
that the nodes agree: each node reads only its own file.

## When the daemon refuses the file

The daemon does not start, and exits with code 2, when the file cannot be parsed as JSON, holds a
property this page does not name (property names are case-sensitive), names no executor, names an
executor other than `claude-code` or `scripted`, gives a `claudeExecutable` under `scripted`, or gives a
`ledgerExport` or `ledgerImport` that is not `true` or `false`. It does the same for a profile under a vendor other than
`claude-code`, a profile with a blank name, two profiles with the same name under one vendor, and a
profile that does not hold exactly one non-blank `configDirectory` or `apiKeyHelper`. It does the same
when `defaultModules` is given as null or as anything but a list, holds an entry that is null, not a
string, or not a valid module name, names one module twice, or names a module the starting daemon does
not host; that last refusal also lists the modules the daemon hosts. It does the same when
`watchedProjects` is given as null or as anything but a list of strings, holds an entry that is null
or blank, or holds two entries that are equal once trimmed and compared without regard to letter case.
Every one of these refusals comes
before the daemon records anything, so a refused start leaves the node's record as it found it.

The rule it prints names the file and the entry it refused. A foreground `coa daemon run` prints it
to the console. A detached start writes it to the node home's log, `coanda.log`, and `coa daemon
start`, like any command that starts the daemon on demand, checks the file first and prints the same
rule. Whether the daemon hosts each default module is the one check that command cannot make, because
only the starting daemon knows what it hosts; that refusal reaches it as a daemon that exited before it
was ready, described below.

A detached daemon runs apart from the command that started it: in a process group of its own,
without that command's console, and holding none of its standard handles, so the command returns
at once and closing the terminal leaves the daemon running. Whatever it prints outside its log,
such as a failure before the log is open, goes to `daemon.out` in the node home, which each start
appends to and keeps. When the daemon exits before it is ready, the command that started it fails
straight away and prints what the daemon wrote during that start, to its log and to `daemon.out`.

## Naming a project's profile

```
coa project set-profile try-coanda work
coa project show try-coanda
```

`coa project set-profile <project> <profile>` names the profile the project's agent steps spawn with on
this node; only the node's owner may run it. The project must be registered, and the profile must
be one the running daemon's configuration holds. A later call replaces the name, and `coa project
show` prints it, or says that none is set.

The setting belongs to this node and is never part of what the project replicates. An agent step's spawn
receives the profile with that name under the vendor of its agent's model spec. When the project
names no profile, the spawn receives none. When it names one the configuration no longer holds under
that vendor (because the file changed between starts), nothing is spawned and the flow run pauses with a
reason naming the profile and the vendor; name a held profile with `coa project set-profile` and
`coa flow-run resume` performs the step again.

## Running an agent on another model on this node

```
coa agent overlay set build --model claude-opus-5-5 --effort low --project try-coanda
coa agent list --project try-coanda
coa agent overlay clear build --project try-coanda
```

`coa agent overlay set <agent> --model <model> --effort <effort>` runs one published agent of a project on
another model and effort of the same vendor, on this node alone; only the node's owner may run it. It prints
the agent, its published model spec, the overlay's, and that the overlay applies to this node only. The agent's
definition and its content hash stay as published, and other nodes launch it with its published model spec.
The next launch of the agent in a flow run of the project on this node runs with the overlay, and `coa flow-run
show` prints that launch's model spec, marked where it differs from the published one. A later set replaces
the model and effort. The set is refused for a model or an effort that is empty, holds white space, begins
with a hyphen, or is otherwise not a plain token the Claude Code adapter passes, whatever the agent's vendor,
for the agent named `window`, and for an agent the project does not resolve. The agent's name matches in any
case, as it does wherever the project resolves an agent, and the overlay records the agent's own name.

`coa agent list` shows each overlay beside the agent's published model spec, and lists after the agents any
overlay whose agent the project no longer resolves, as not applied. `coa agent overlay clear <agent>` clears
an overlay, whether or not the agent still resolves, and the agent's next launch here runs with its
published model spec. A session already running keeps the model and effort it was launched with, across a
daemon restart too.

The overlay records the vendor of the agent it was set against. If a later version of the agent names
another vendor, its step pauses before it launches anything, with a reason naming both vendors; set the
overlay again or clear it, and `coa flow-run resume` performs the step again.

## A module's settings in a project

```
coa project module set try-coanda software primary-branch '{"try-coanda":"main"}'
coa project module select-profile try-coanda software work
coa project module show try-coanda software
```

A module switched on for a project has settings there in two scopes, which its settings schema
declares. Its replicated settings are what the project agrees on: `coa project module set` gives one
of them a value, read as JSON when it is JSON and as text otherwise, and the value must meet the
schema the module declares for that name. The value is recorded in the project's own record, so it
replicates with the project, and a later value for the name replaces the earlier one. The node's owner
may set them, and so may the module itself.

Its node-local setting is the credential profile it acts under on this node. The profiles this node
holds for a module are the entries directly inside `modules-private/<module>/` in the node home, each
named by the profile, holding whatever secret material the module keeps there. Coanda records only
the name of the profile `coa project module select-profile` selects, in this node's own record, and
never reads what the profile holds; the module does, when a step needs it. A software module profile
is a directory holding the GitHub token its steps call GitHub's API with, in a file named
`github-token`. Only the node's owner selects one, and the name must be an entry in
the module's area when the command runs. The daemon creates `modules-private/` owner-only and narrows
everything under it to owner-only at every start.

`coa project module show` prints each replicated setting with its value, its default marked as the
default, or unset; the selected profile, or the node's default identity when the module defaults to it,
or none; and whether the module is configured on this node. A module is on and unconfigured when a
setting it requires has no value and no default. A selected profile that is no longer in the module's
area counts as no value, and the module's default never stands in for it. While a module is on and
unconfigured, a flow run that reaches one of its steps pauses on that step without dispatching it,
naming each setting the module needs and the command that supplies it; once they have values, resume
the flow run to perform the step.

The daemon hosts the software module, whose settings and profiles are described above, and the record
and evals modules, neither of which declares any settings, so `coa project module show` lists none for
either and `coa project module set` refuses any name given for either. These commands refuse a module
that is not switched on for the project, and one this node holds no settings schema for.
