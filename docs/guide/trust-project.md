# Trust a project

> Draft. The trust gate is *(planned)*, from the 2026-12-27 decision to add one before the first public release.

A repository you clone can carry its own agent setup: a `CLAUDE.md`, skills, hooks, settings. Hooks run commands and
instructions steer agents, so a stranger's repository could take over an agent that opens it. Thalmesh therefore
loads none of that until you trust the repository.

## What happens with an untrusted repository

Agents can still read and edit its files. Its own settings, skills, hooks and instructions are not loaded, and the
first agent to open it tells you so once:

```
this repository has its own agent config (CLAUDE.md, .claude/settings.json); not loaded until you trust it
```

## Trust it

Look at what it would load first:

```sh
thalmesh trust show ~/projects/my-app
```

Then:

```sh
thalmesh trust ~/projects/my-app
```

Trust is pinned to what you saw. When those files change (a pull, a new branch), Thalmesh asks again and shows the
change, so a later commit cannot slip a new hook in.

## Take it back

```sh
thalmesh trust --revoke ~/projects/my-app
thalmesh trust --list
```

Your own repositories can be trusted in one go: `thalmesh trust --owner you` trusts every repository whose remote
belongs to the GitHub account or organisation you name, still pinned per repository.
