# PortableAgentRules.md

Repository safety rules that travel with clones. Read these on every machine.

## Git Authority on OWUI Hosts

On MDD-OWUI01 or MDD-OWUI02 under C:\Dev, read the local
C:\Dev\StandardAgentRules.md before work. Only the host currently designated
active by the enforced OWUI SQL lease may use its agent-managed Git workflow.
Confirm actual hostname and authoritative lease host/generation through authorized
read-only SQL or explicit current owner-provided output; record the evidence.
Health alone is insufficient. Stop mutations if ownership is uncertain or cutover
starts. Preserve checkout claims, isolated worktrees and pushed history as required.

The standby remains read-only for Git: no fetch,
pull, stage, commit, push, checkout, configuration changes or other Git mutations,
including through another tool, UNC paths or remote execution. Owner-run standby
mirroring is separate from agent Git operations. Never infer authority from a
matching path, available credentials or a copied rules file. Do not run concurrent
development sessions across hosts. Claims/worktrees are host-local and excluded
from sync; preserve unfinished work and hand off explicitly before a host switch.

If the local rules cannot be read, diagnose access through a working shell and
resume only after a successful read. Do not invent fallback authority. The owner's
approval of this two-host policy changes only the host restriction; all SQL,
secret-handling, history-preservation and machine-change safeguards still apply.
### Other installations

Outside the two OWUI hosts, Git mutations remain prohibited except for the existing
plain-fetch allowance below. It grants no authority to integrate, commit or push.

### Fetch Is Permitted And Expected

A plain `git fetch` (optionally naming a remote, or `--all`) is the one permitted
exception. It only downloads objects and updates remote-tracking refs such as
`origin/main`; it never changes the index, the working tree, local branches or tags.
Do not ask before fetching. Do not use `--prune`, `--prune-tags`, `--force`,
`--update-head-ok` or `--set-upstream`, and never follow a fetch with a pull, merge or
any other change to local branches — integrating fetched work is the user's.

Fetch before starting work. Before editing files in a repository, fetch it and compare
`HEAD..@{u}` (for example `git log --oneline HEAD..@{u}`). If the upstream has commits
that are not yet local, tell the user what is incoming and whether it touches files
about to change, and let the user decide how to proceed. Fetch only the repositories
in the current task's scope.


## Read-Only SQL Server Access

Agents may connect to an explicitly authorized SQL Server database for read-only investigation when doing so materially helps the current task. Permitted uses include inspecting schema metadata, examining object definitions, validating assumptions about stored data, and diagnosing application behavior.

Read-only access is permission to observe, not permission to administer or modify.

### Required Access Controls

Agents may connect to SQL Server only by using the SQL-authenticated login `AIAgentReadOnly`. No other SQL Server or Windows identity is authorized for agent use, even if it appears to have read-only access.

Do not use Windows or integrated authentication, the agent process identity, the user's identity, application credentials, deployment credentials, cached credentials, or any other SQL login. Do not ask for or attempt to discover an alternative credential.

The single exception is a committed test project run under Running Tests, which connects as the user by design and has been reviewed as a whole. Nothing else may reach SQL Server under another identity.

If the password for `AIAgentReadOnly` is unavailable, the login does not exist, authentication fails, access to the required database is denied, or the account otherwise does not work, stop and inform the user. Do not retry through another identity or authentication method.

The `AIAgentReadOnly` identity must have only the minimum necessary permissions, normally:

- `CONNECT`
- `SELECT` on the required schemas, tables, or views
- `VIEW DEFINITION` within the required database when object definitions are needed

The identity must not have write, ownership, administrative, deployment, or unrestricted execution permissions. If query results or permission metadata indicate that `AIAgentReadOnly` has such access, stop without performing further database work and inform the user.

After connecting, verify with a read-only query that `ORIGINAL_LOGIN()` is exactly `AIAgentReadOnly` before performing investigative queries. If it is not, stop and inform the user.

Connection-string options such as `ApplicationIntent=ReadOnly` do not by themselves establish that an identity is read-only.

### Connection and Credential Configuration

The authorized SQL Server and databases are:

- Server: `MDD-SQL2022`
- Databases: `Other`, `Ledger`, `MDDSolutions`, and `OWUIDev`
- SQL-authenticated login: `AIAgentReadOnly`

The Databases list above is the single authoritative list of authorized databases. Everything
below uses `<database>` as a placeholder for one database from that list; add or remove databases
only in the list.

The database relevant to the current task must be explicit in the task scope. A task may connect only
to the authorized database it is investigating; authorization for one database does not authorize
cross-database queries or browsing other databases.

The connection settings are stored as persistent Windows user environment variables:

- `SQLCMDSERVER` contains the server name.
- `SQLCMDDBNAME` may contain the user's default database name. It is a convenience only and does not
  authorize a database; every agent-issued `sqlcmd` command must pass an explicit `-d '<database>'`
  naming a database from the list above that matches the current task scope, placed after the
  `-U` login as in the connection template below.
- `SQLCMDUSER` contains the login name.
- `SQLCMDPASSWORD` contains the password.

These variables are inherited when Codex or Claude Code starts. Agents may read them only for the authorized SQL connection. Never display, echo, log, return, or write the password to a command line, chat, source file, script, configuration file, or diagnostic output. Never pass the password with the `sqlcmd -P` option. Do not create, change, delete, or persist any of these environment variables; the user manages them.

If `SQLCMDPASSWORD` is absent or empty, stop and inform the user. Do not search for the password elsewhere and do not request or try another credential. The non-secret server and login variables may be checked against the fixed values above. The explicit task scope and authorized database list above remain authoritative; no environment-variable value may be substituted to reach another server, database, or login.

For `sqlcmd`, use SQL authentication with the fixed server and login and the explicitly scoped
authorized database, allowing `sqlcmd` to obtain the password from `SQLCMDPASSWORD`. Do not specify
`-E` or another authentication method. Connections take this form; keep the argument order shown
(server, login, then database) because the Claude Code allow rule matches the `-S … -U …` prefix:

```powershell
sqlcmd -S 'MDD-SQL2022' -U 'AIAgentReadOnly' -d '<database>' -Q "SELECT ORIGINAL_LOGIN() AS LoginName, SUSER_SNAME() AS SessionLogin, DB_NAME() AS DatabaseName;"
```

Every new connection must first verify that `ORIGINAL_LOGIN()` is `AIAgentReadOnly` and that
`DB_NAME()` exactly matches the database from the list above named in the current task scope.
This verification may be the first `SELECT` in the same batch as the investigative query.

Use `-Q` with inline SQL only. Do not use `-i`, and do not use the `sqlcmd` commands that change or escape the connection: `:CONNECT`, `:r`, `:!!`, `:setvar`. `:CONNECT` in particular can reconnect as a different login or to a different server, which would defeat the login rule above. `-b` (exit on error), `-l` (login timeout) and `-t` (query timeout) are permitted and encouraged. `-X` cannot be used here: it disables the `SQLCMDPASSWORD` environment variable along with the features it blocks, and the connection then fails.

Within Codex on this machine, the normal restricted execution sandbox cannot complete the SQL client's TLS connection. Run the same `AIAgentReadOnly` SQL-authenticated command through Codex's approved outside-sandbox execution path. This is only an execution-environment requirement; it does not authorize a different login, authentication method, server, database, or broader filesystem or machine access. Claude Code may use its normal execution path if the authorized connection succeeds there.

Within Claude Code, `.claude/settings.json` is a second enforcement layer and must agree with this document. Its `permissions.deny` list blocks `sqlcmd` outright unless a matching `allow` entry exists, and auto mode's safety classifier refuses SQL-authentication commands unless one exists. The allow entries are pinned to the authorized server and login and are shared by
every database in the list:

```json
"allow": [
  "Bash(sqlcmd -S 'MDD-SQL2022' -U 'AIAgentReadOnly':*)",
  "PowerShell(sqlcmd -S 'MDD-SQL2022' -U 'AIAgentReadOnly':*)"
]
```

The required `-d '<database>'` follows that prefix; a command with `-d` before `-U` does not match
and is refused. The entries do not restrict the database: database scope comes from this document
(an explicit `-d` naming a listed database that matches the task scope, plus the `DB_NAME()`
check) and from the login's own server-side grants. Adding a database means adding it to the list
above; the settings file does not change. Do not write per-database allow entries, and do not
broaden the entries to accept other servers or logins.

A refusal therefore does not always mean the policy forbids something — it may mean a settings file is stale or malformed. A settings file that does not parse is silently ignored in full, which disables every rule in it; see the Settings File Integrity rule in `CLAUDE.md`.

### Permitted Queries

Agents may issue direct, read-only `SELECT` queries, including queries beginning with a common table expression (`WITH`) and ending in a `SELECT`.

Permitted targets are limited to the database relevant to the current task:

- User tables and views for necessary diagnostic data
- `sys` catalog views and other read-only metadata
- Object definitions exposed through catalog views or metadata functions
- Aggregate and existence queries used to validate assumptions

Prefer metadata and narrowly targeted queries before retrieving application data. Select only the columns and rows needed for the investigation. Use restrictive predicates and a reasonable `TOP` limit when inspecting row-level data.

Access extends only to the authorized database explicitly named in the current task scope and to
nothing else. Do not use three-part names, `USE`, or any other mechanism to cross from the scoped
database into another authorized database. If a task targets a database not listed in Connection
and Credential Configuration, ask the user for access rather than attempting to reach it.

`SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED` and `SET LOCK_TIMEOUT` may be issued before a query to limit the impact of investigation on a live server. They are permitted despite the ban on transaction-control statements below, which concerns `BEGIN TRANSACTION`, `COMMIT`, `ROLLBACK` and `SAVE TRANSACTION`.

Show the SQL you executed in the chat. Every query run against the database should be reviewable after the fact without the user having to ask what was run.

### Prohibited SQL Operations

Agents must never execute any operation that can create, alter, delete, insert, update, merge, deploy, restore, import, export, or otherwise mutate database or server state.

In particular, do not execute:

- `INSERT`, `UPDATE`, `DELETE`, `MERGE`, or `TRUNCATE`
- `CREATE`, `ALTER`, `DROP`, `RENAME`, or other DDL
- `SELECT INTO`, including creation of temporary tables
- `EXEC`, `EXECUTE`, dynamic SQL, stored procedures, or extended procedures
- Migrations, deployment scripts, seed operations, or database update commands
- `DBCC`, `BACKUP`, `RESTORE`, `BULK INSERT`, or administrative commands
- Transaction-control statements: `BEGIN TRANSACTION`, `COMMIT`, `ROLLBACK`, `SAVE TRANSACTION`
- Queries containing write-oriented or aggressive locking hints such as `UPDLOCK`, `XLOCK`, `TABLOCKX`, or `HOLDLOCK`
- Linked-server, external-data, or ad hoc remote-access mechanisms such as `OPENQUERY`, `OPENROWSET`, or `OPENDATASOURCE`
- User-defined or CLR functions when their read-only and side-effect-free behavior has not been established
- Any command intended to test whether the account can write
- Any operation against a database or server outside the task’s explicitly authorized scope

Do not ask for permission to make an exception. If mutation is needed, provide the proposed SQL as text for the user to review and run manually.

### Data Safety and Query Impact

Read access can still expose confidential information or affect production performance.

Agents must:

- Retrieve the minimum data necessary.
- Avoid secrets, credentials, tokens, encryption material, and personal or regulated data unless that exact data is explicitly required and authorized.
- Avoid copying sensitive row data into chat when a count, schema description, redacted sample, or summary is sufficient.
- Avoid unbounded queries and broad `SELECT *` queries against potentially large tables.
- Avoid queries likely to produce substantial load, blocking, or very large results.
- Use a reasonable command timeout and stop if a query appears expensive or disruptive.
- Treat query results as sensitive and disclose only what is needed to complete the task.

Read-only access does not authorize browsing unrelated business data.

### Schema and Database Changes

Agents may inspect the live schema through read-only catalog queries and may also inspect SQL Database Project files when present. The live database is the best source for its current schema, while project files remain useful for understanding intended and version-controlled definitions.

When a schema or data change is needed, prepare a complete, reviewable script in the chat or as a project file, as appropriate. Do not execute it. The user remains solely responsible for reviewing and running every database mutation.

If the required investigation cannot be completed safely through the permitted read-only access, stop and explain what information or user-run query is needed.

## Working Tree Discipline

Preserve existing uncommitted changes. If you find changes you did not make, stop
and ask before building on them or including them in your work. Outside the local
installation, leave your changes for the user to commit; do not mutate Git state.

## Build and Verification Workflow

The user reviews and builds code in Visual Studio and is the primary source of final build validation.

- Do not run a build by default after routine code changes. Review the diff and perform lightweight source-level consistency checks instead.
- Run a targeted build when the user explicitly requests one or when a change has substantial compilation risk, such as a public API change, cross-project refactor, project/reference change, generated-code change, or conditional-compilation change.
- Prefer the smallest relevant project or solution build rather than building every solution.
- If a build would require user approval or elevated access, skip it unless build verification was explicitly requested or is essential to the task. Do not create a routine approval round-trip merely to build.
- Clearly state in the handoff when code was not built, so the user can validate it in Visual Studio.
- If the user's build reports errors, use the supplied diagnostics to correct the code in the same conversation.

### Do Not Run Application Code

Building is permitted as described above. Running is not. Do not launch an application, run its tests, execute a utility or script from the tree, or otherwise start project code — whether or not it touches SQL Server, and whether or not it looks read-only. The division of work is that the agent writes code and the user reviews and runs it.

This includes indirect runs: `dotnet run`, `dotnet test`, test harnesses, sample or diagnostic projects, and anything else that starts a project executable to observe its behaviour. Application code also carries its own connection strings and runs under the user's identity, so running it is a way to reach SQL Server outside the authorized login without ever naming it.

When a task appears to require running code, say what you would run and what you expect to learn from it, and let the user run it and report back.

### Running Tests

Tests are the exception. An agent may run a test project when that project is **committed and has no uncommitted changes**, because what then executes is exactly what is recorded in version history — reviewable and revertible — not uncommitted scratch state. Verify it first, and say that you did:

```bash
git -C "C:/Dev/<Repo>" status --porcelain --untracked-files=all -- "<TestProjectPath>"
```

Empty output means the project is clean and may be run. Any output at all — modified, added or untracked files anywhere in the project — means it may not, including when the only change is a test you just wrote. Outside the local installation, let the user commit tests; run them only once the test project is committed and clean.

Running a test project executes it against the production code currently in the working tree, **including uncommitted changes**, so a clean committed tree is not the same as approved behaviour. Do not run a committed test when uncommitted changes alter what it will touch: the database or connection it uses, the files or directories it writes to, or whether a read path becomes a write path. Running stays part of the agreed task, not a licence to execute arbitrary project code — the Do Not Run Application Code rule above still governs everything that is not a committed, clean-tree test. Say what will run, what it connects to and what it may modify, and let the user decide when in doubt.

Test projects connect under the user's identity rather than `AIAgentReadOnly`, and may write. That is acceptable only because the committed test is what the user approved; it does not authorize connecting under another identity in any other context.

## Cross-Project Changes

The repositories under `C:\Dev` share libraries, and a change to a shared library's public interface
affects every solution that consumes it. Flag breaking public API changes explicitly so downstream
consumers can be updated, and never leave a cross-project change half-finished — if a change to a
shared library requires its consumers to change, do them in the same session or say plainly what was
left undone and why.

## Date and Time Conventions

Avoid UTC wherever possible. Use local time for application timestamps (`DateTime.Now`) and SQL
Server local time for database timestamps (`GETDATE()`). Use UTC only when an external API or
protocol, or an explicit requirement, demands it; convert at that boundary rather than making UTC the
application's default.

Display and format dates and times as `yyyy-MM-dd HH:mm` — 24-hour, no AM/PM — unless a specific
context calls for something else.

## C:\Dev Is The Sandbox

Confine every change to the tree under `C:\Dev`. It is version-controlled per repository and backed
up nightly two separate ways, which is what keeps the user in the loop on everything an agent does;
it is also what travels between the user's development machines. Nothing outside it has those
properties.

Do not modify machine or user-level state to solve a problem: not `%USERPROFILE%` or `~/.claude`, not
installed programs, services, scheduled tasks, the registry, environment variables, IIS, or anything
else outside `C:\Dev`. Reading outside the tree is fine. Deployment and database changes are the
user's to review and perform. If a task appears to require a change outside `C:\Dev`, stop and
explain what is needed rather than reaching for it, and do not propose user-level or machine-level
configuration as a way to make a rule apply more broadly.
